using TestPilot.Database;
using System.Text.Json;

namespace TestPilot.Api.Repositories.Storage;

public sealed partial class TestPilotStore
{
    private sealed partial class Session
    {
        public sealed record GroupSummary(RunScope? Scope, List<TestPilotDataRowResult> DataRows, List<CreatedResource>? Resources = null, Diagnosis? Diagnosis = null);
        private readonly HashSet<(long, string)> unavailable = new();
        private T? ReadScope<T>(ExecutionScopeRow? row) where T : class
        {
            if (row == null) return null;
            try { return Files(row.ProjectId).ReadScope<T>(row.ScopeFile, row.ScopeId); }
            catch (Exception ex) when (scope == WriteScope.Startup && ex is IOException or JsonException or InvalidDataException or KeyNotFoundException)
            {
                unavailable.Add((row.ProjectId, row.ScopeId));
                return null;
            }
        }

        private GroupSummary? ReadGroups(ExecutionScopeRow? row) => ReadScope<GroupSummary>(row);

        public CoverageDetails? FindCoverage(string batchId, string projectId)
        {
            var project = FindProject(projectId);
            if (project == null) return null;
            var id = project.ProjectId;
            var record = db.Queryable<ExecutionScopeRow>().Where(x => x.ProjectId == id && x.ScopeId == batchId).First();
            if (record?.CoverageFile == null || record.ExpiresAt <= DateTime.UtcNow) return null;
            try { return Files(id, true).Get<CoverageDetails>(record.CoverageFile, "coverage"); }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or KeyNotFoundException)
            { throw new BusinessException(FailureKind.Invalid, "覆盖率附件损坏或缺失，无法读取。"); }
        }

        public TestPilotExecution? FindExecution(string executionId, string projectId)
        {
            var project = FindProject(projectId);
            if (project == null) return null;
            var w = new TestPilotWorkspace { ProjectId = project.ProjectUid };
            ReadHistory(w, project.ProjectId, Files(project.ProjectId), false);
            var task = w.Executions.FirstOrDefault(e => e.Id == executionId);
            if (task?.Run != null) task.Run = FindRun(task.Run.Id, w.ProjectId);
            return task;
        }

        public TestPilotRun? FindRun(string runId, string projectId)
        {
            var project = projects.GetValueOrDefault(projectId);
            if (project == null) return null;
            var id = project.ProjectId;
            var row = db.Queryable<RunRow>().Where(r => r.ProjectId == id && r.RunId == runId).First();
            return row == null ? null : Report(row, Files(id, onDemand: true), true,
                ReadGroups(db.Queryable<ExecutionScopeRow>().Where(r => r.ProjectId == id && r.ScopeId == runId).First()));
        }

        private static TestPilotRun Report(RunRow row, Attachments files, bool details, GroupSummary? summary)
        {
            var state = row.DetailState;
            if (row.ExpiresAt <= DateTime.UtcNow) state = "expired";
            if (details && row.DetailFile != null && state is "ready" or "partial")
            {
                try
                {
                    var report = files.Get<TestPilotRun>(row.DetailFile, "report");
                    report.Resources = summary?.Resources ?? report.Resources;
                    report.Diagnosis = summary?.Diagnosis;
                    return report;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or KeyNotFoundException)
                { state = "missing"; }
            }
            return new()
            {
                Scope = summary?.Scope, DataRows = summary?.DataRows ?? [], Resources = summary?.Resources ?? [], Diagnosis = summary?.Diagnosis,
                SummaryOnly = true, DetailState = state, Id = row.RunId, PlanId = row.PlanId, PlanName = row.PlanName,
                PlanCategory = row.PlanCategory, EnvironmentId = row.EnvironmentId, EnvironmentName = row.EnvironmentName,
                StartedAt = new DateTimeOffset(row.StartTicks, TimeSpan.Zero), FinishedAt = Utc(row.FinishedAt) ?? default,
                ElapsedMs = row.ElapsedMs, Status = row.Status, Passed = row.Status == "passed", TotalSteps = row.TotalSteps
            };
        }

        private void ReadHistory(TestPilotWorkspace w, long id, Attachments files, bool details)
        {
            var scopes = db.Queryable<ExecutionScopeRow>().Where(r => r.ProjectId == id).ToList().ToDictionary(r => r.ScopeId);
            w.Runs = db.Queryable<RunRow>().Where(r => r.ProjectId == id).OrderByDescending(r => r.StartTicks)
                .ToList().Select(r => Report(r, files, details, ReadGroups(scopes.GetValueOrDefault(r.RunId)))).ToList();
            var runs = w.Runs.ToDictionary(r => r.Id);
            w.LatestResults = db.Queryable<LatestResultRow>().Where(r => r.ProjectId == id).ToList()
                .Select(r => new TestPilotLatestResult { PlanId = r.PlanId, RunId = r.RunId, Status = r.Status,
                    StartedAt = new DateTimeOffset(r.StartTicks, TimeSpan.Zero), EnvironmentId = r.EnvironmentId,
                    EnvironmentName = r.EnvironmentName }).ToList();
            foreach (var result in w.LatestResults)
                if (ReadGroups(scopes.GetValueOrDefault("latest/" + result.PlanId)) is { } group)
                {
                    result.Scope = group.Scope;
                    result.DataRows = group.DataRows;
                }
            var items = db.Queryable<BatchItemRow>().Where(r => r.ProjectId == id).OrderBy(r => r.Seq).ToList().ToLookup(x => x.BatchId);
            w.SuiteRuns = db.Queryable<BatchRunRow>().Where(r => r.ProjectId == id).OrderByDescending(r => r.StartedAt)
                .ToList().Select(b => new TestPilotSuiteRun
                {
                    ProjectId = w.ProjectId, Id = b.BatchId, SuiteId = b.BatchId, Name = b.Name, Status = b.Status,
                    StartedAt = Utc(b.StartedAt), FinishedAt = Utc(b.FinishedAt),
                    Items = items[b.BatchId].Select(i => new TestPilotSuiteItem { PlanId = i.PlanId, Name = i.Name,
                        Status = i.Status, RunId = i.RunId, Errors = scope == WriteScope.Startup || i.ErrorsFile == null
                            ? [] : files.Get<List<string>>(i.ErrorsFile, "errors") }).ToList()
                }).ToList();
            foreach (var batch in w.SuiteRuns)
                foreach (var (item, seq) in batch.Items.Select((item, seq) => (item, seq)))
                    if (ReadGroups(scopes.GetValueOrDefault($"{batch.Id}/{seq}")) is { } group)
                    {
                        item.Scope = group.Scope;
                        item.DataRows = group.DataRows;
                    }
            foreach (var batch in w.SuiteRuns)
                if (scopes.TryGetValue(batch.Id, out var meta))
                {
                    batch.Coverage = ReadScope<BatchCoverage>(meta) ?? new();
                    if (meta.ExpiresAt <= DateTime.UtcNow) batch.Coverage.DetailState = "expired";
                }
            var batches = w.SuiteRuns.ToDictionary(b => b.Id);
            w.Executions = db.Queryable<ExecutionRow>().Where(r => r.ProjectId == id).OrderByDescending(r => r.StartedAt)
                .ToList().Select(e => new TestPilotExecution
                {
                    Checkpoint = scopes.TryGetValue("active/" + e.ExecutionId, out var pending)
                        ? ReadScope<TestPilotRun>(pending) : null,
                    Scope = ReadGroups(scopes.GetValueOrDefault(e.ExecutionId))?.Scope,
                    Id = e.ExecutionId, ProjectId = w.ProjectId, Kind = e.Kind, Name = e.Name, TargetId = e.TargetId ?? "",
                    Status = e.Status, StartedAt = Utc(e.StartedAt), FinishedAt = Utc(e.FinishedAt), Error = e.ErrorBrief,
                    Run = e.RunId == null ? null : runs.GetValueOrDefault(e.RunId),
                    SuiteRun = e.BatchId == null ? null : batches.GetValueOrDefault(e.BatchId)
                }).ToList();
        }

        // 高频检查点独占一个范围文件，禁止为它加载并重写所有历史和接口。
        public void WriteCheckpoint(string projectId, string executionId, TestPilotRun checkpoint)
        {
            var id = FindProject(projectId)?.ProjectId ?? throw new KeyNotFoundException("项目不存在。");
            if (!db.Queryable<ExecutionRow>().Any(e => e.ProjectId == id && e.ExecutionId == executionId && e.Status == "running"))
                throw new InvalidOperationException("任务已结束，不能覆盖检查点。");
            var key = "active/" + executionId;
            var prior = db.Queryable<ExecutionScopeRow>().First(r => r.ProjectId == id && r.ScopeId == key);
            var files = Files(id, true);
            if (prior != null) _ = files.ReadScope<TestPilotRun>(prior.ScopeFile, key);
            var file = files.WriteScope(key, checkpoint, prior?.ScopeFile);
            if (file == prior?.ScopeFile) return;
            var row = new ExecutionScopeRow { ProjectId = id, ScopeId = key, ScopeFile = file };
            if (prior == null) db.Insertable(row).ExecuteCommand();
            else
            {
                if (db.Updateable(row).ExecuteCommand() != 1) throw new InvalidDataException("检查点已变化。");
                files.RetireCheckpoint(prior.ScopeFile, retired);
            }
        }

        private void SaveHistory(TestPilotWorkspace w, long id, Attachments files)
        {
            var scopes = new RowSet<ExecutionScopeRow,string>(db, db.Queryable<ExecutionScopeRow>()
                .Where(x => x.ProjectId == id).ToList(), x => x.ScopeId);
            foreach (var row in scopes.Existing.Values.Where(r => unavailable.Contains((id, r.ScopeId))))
            {
                scopes.Put(row);
                files.Keep(row.ScopeFile);
                files.Keep(row.CoverageFile);
            }
            string SaveScope<T>(string key, T value) =>
                files.WriteScope(key, value, scopes.Existing.GetValueOrDefault(key)?.ScopeFile);
            void SaveGroups(string key, RunScope? scope, List<TestPilotDataRowResult> rows, TestPilotRun? report = null)
            {
                if (unavailable.Contains((id, key))) return;
                if (scope == null && rows.Count == 0 && report?.Diagnosis == null && report?.Resources.Count is not > 0) return;
                scopes.Put(new() { ProjectId = id, ScopeId = key,
                    ScopeFile = SaveScope(key, new GroupSummary(scope, rows, report?.Resources, report?.Diagnosis)) });
            }
            var plans = db.Queryable<PlanRow>().Where(r => r.ProjectId == id).ToList().ToDictionary(p => p.PlanId);
            foreach (var p in plans.Values) files.Keep(p.PlanFile);
            var executions = new RowSet<ExecutionRow,string>(db, db.Queryable<ExecutionRow>().Where(x => x.ProjectId == id).ToList(), x => x.ExecutionId);
            var batches = new RowSet<BatchRunRow,string>(db, db.Queryable<BatchRunRow>().Where(x => x.ProjectId == id).ToList(), x => x.BatchId);
            var items = new RowSet<BatchItemRow,(string,int)>(db, db.Queryable<BatchItemRow>().Where(x => x.ProjectId == id).ToList(), x => (x.BatchId,x.Seq));
            var sources = new Dictionary<string,(string Execution,long Version)>();
            var batchTasks = new Dictionary<string,string>();
            foreach (var e in w.Executions)
            {
                var old = executions.Existing.GetValueOrDefault(e.Id);
                var plan = e.Kind == "plan" ? plans.GetValueOrDefault(e.TargetId) : null;
                long? version = e.Kind == "plan" ? old?.PlanVersion ?? plan?.Version ?? 1 : null;
                var file = e.Status == "running" ? old?.PinnedFile ?? plan?.PlanFile : null;
                files.Keep(file);
                if (e.SuiteRun != null) batchTasks[e.SuiteRun.Id] = e.Id;
                if (e.Run != null && version != null) sources[e.Run.Id] = (e.Id, version.Value);
                if (e.Status == "running" && e.Checkpoint != null)
                    scopes.Put(new() { ProjectId = id, ScopeId = "active/" + e.Id, ScopeFile = SaveScope("active/" + e.Id, e.Checkpoint) });
                SaveGroups(e.Id, e.Scope, []);
                executions.Put(new() { ProjectId = id, ExecutionId = e.Id, Kind = e.Kind, Name = e.Name,
                    Status = e.Status, TargetId = e.Kind == "plan" ? e.TargetId : null, PlanVersion = version,
                    PinnedFile = file, RunId = e.Run?.Id, BatchId = e.SuiteRun?.Id ?? old?.BatchId,
                    ErrorBrief = e.Error == null ? null : Brief(e.Error), StartedAt = e.StartedAt.UtcDateTime,
                    FinishedAt = e.FinishedAt?.UtcDateTime });
            }
            var all = w.SuiteRuns.Concat(w.Executions.Where(e => e.Status == "running" && e.SuiteRun != null).Select(e => e.SuiteRun!));
            var now = DateTime.UtcNow;
            var budget = store.Settings.DetailBudget;
            foreach (var batch in all.DistinctBy(b => b.Id).OrderByDescending(b => b.StartedAt))
            {
                var source = batchTasks.GetValueOrDefault(batch.Id) ?? batches.Existing.GetValueOrDefault(batch.Id)?.ExecutionId ?? batch.Id;
                var previous = scopes.Existing.GetValueOrDefault(batch.Id);
                var coverage = batch.Coverage;
                var path = previous?.CoverageFile;
                var expiry = previous?.ExpiresAt;
                if (coverage.Details is { } details && path == null && expiry == null)
                {
                    path = files.PutJson("coverage", details);
                    expiry = now.AddDays(batch.Status == "passed" ? store.Settings.PassedDetailDays : store.Settings.FailedDetailDays);
                }
                if (path != null && !unavailable.Contains((id, batch.Id)))
                {
                    var size = files.Size(path);
                    if (expiry <= now || size > budget)
                    {
                        files.Release(path);
                        path = null;
                        coverage.DetailState = "expired";
                    }
                    else { files.Keep(path); budget -= size; }
                }
                if (!unavailable.Contains((id, batch.Id)))
                    scopes.Put(new() { ProjectId = id, ScopeId = batch.Id, CoverageFile = path, ExpiresAt = expiry,
                        ScopeFile = SaveScope(batch.Id, coverage) });
                batches.Put(new() { ProjectId = id, BatchId = batch.Id, ExecutionId = source, Name = batch.Name,
                    Status = batch.Status, StartedAt = batch.StartedAt.UtcDateTime, FinishedAt = batch.FinishedAt?.UtcDateTime });
                for (int seq = 0; seq < batch.Items.Count; seq++)
                {
                    var i = batch.Items[seq];
                    var old = items.Existing.GetValueOrDefault((batch.Id,seq));
                    var p = plans.GetValueOrDefault(i.PlanId);
                    var version = old?.PlanVersion ?? p?.Version ?? 1;
                    var file = batch.Status == "running" && i.Status is "running" or "queued" ? old?.PinnedFile ?? p?.PlanFile : null;
                    files.Keep(file);
                    // 恢复任务状态时未加载错误明细，保留原附件及其引用。
                    var errors = scope == WriteScope.Startup ? old?.ErrorsFile
                        : i.Errors.Count == 0 ? null : files.PutJson("errors", i.Errors, old?.ErrorsFile);
                    files.Keep(errors);
                    if (i.RunId != null) sources[i.RunId] = (source, version);
                    SaveGroups($"{batch.Id}/{seq}", i.Scope, i.DataRows);
                    items.Put(new() { ProjectId = id, BatchId = batch.Id, Seq = seq, PlanId = i.PlanId, PlanVersion = version,
                        PinnedFile = file, Status = i.Status, Name = i.Name, RunId = i.RunId,
                        ErrorsFile = errors });
                }
            }
            items.RemoveUnused();
            batches.RemoveUnused();
            executions.RemoveUnused();

            var latest = new RowSet<LatestResultRow,string>(db, db.Queryable<LatestResultRow>().Where(x => x.ProjectId == id).ToList(), x => x.PlanId);
            foreach (var r in w.LatestResults.Where(r => plans.ContainsKey(r.PlanId)))
            {
                SaveGroups("latest/" + r.PlanId, r.Scope, r.DataRows);
                latest.Put(new() { ProjectId = id, PlanId = r.PlanId, Status = r.Status, RunId = r.RunId,
                    StartedAt = r.StartedAt.UtcDateTime, StartTicks = r.StartedAt.UtcTicks,
                    EnvironmentId = r.EnvironmentId ?? "", EnvironmentName = r.EnvironmentName ?? "" });
            }
            latest.RemoveUnused();

            var reports = new RowSet<RunRow,string>(db, db.Queryable<RunRow>().Where(x => x.ProjectId == id).ToList(), x => x.RunId);
            foreach (var r in w.Runs.Where(r => r.StartedAt.UtcDateTime >= now.AddDays(-store.Settings.SummaryDays))
                         .OrderBy(r => r.Passed).ThenByDescending(r => r.StartedAt))
            {
                var prior = reports.Existing.GetValueOrDefault(r.Id);
                var row = prior == null ? CreateReport(r, id, files, plans.GetValueOrDefault(r.PlanId)?.Version ?? 1) : Clone(prior);
                if (r.PlanCategory != null) row.PlanCategory = r.PlanCategory;
                if (sources.TryGetValue(r.Id, out var source))
                {
                    row.ExecutionId = source.Execution;
                    row.PlanVersion = source.Version;
                }
                if (row.DetailFile != null)
                {
                    var size = files.Size(row.DetailFile);
                    if (row.ExpiresAt <= now || size > budget)
                    {
                        files.Release(row.DetailFile);
                        row.DetailFile = null;
                        row.DetailState = "expired";
                    }
                    else { files.Keep(row.DetailFile); budget -= size; }
                }
                SaveGroups(r.Id, r.Scope, r.Summary().DataRows, r);
                reports.Put(row);
            }
            reports.RemoveUnused();
            scopes.RemoveUnused();
        }

        private RunRow CreateReport(TestPilotRun r, long id, Attachments files, long version)
        {
            var row = new RunRow { ProjectId = id, PlanId = r.PlanId, PlanVersion = version, PlanName = r.PlanName,
                PlanCategory = r.PlanCategory ?? "", EnvironmentId = r.EnvironmentId ?? "", EnvironmentName = r.EnvironmentName ?? "",
                RunId = r.Id, Status = TestPilotResultOverview.FromRun(r).Status, ElapsedMs = r.ElapsedMs, TotalSteps = r.TotalSteps,
                StartedAt = r.StartedAt.UtcDateTime, StartTicks = r.StartedAt.UtcTicks, FinishedAt = r.FinishedAt == default ? null : r.FinishedAt.UtcDateTime,
                PassedSteps = r.Steps.Count(s => s.Passed && !s.Skipped), FailedSteps = r.Steps.Count(s => !s.Passed && !s.Skipped),
                SkippedSteps = r.Steps.Count(s => s.Skipped), ErrorBrief = Brief(r.Steps.FirstOrDefault(s => !s.Passed && !s.Skipped)?.Error),
                ExpiresAt = DateTime.UtcNow.AddDays(r.Passed ? store.Settings.PassedDetailDays : store.Settings.FailedDetailDays) };
            try
            {
                row.DetailFile = files.PutJson("report", r);
                row.DetailState = r.Status == "interrupted" ? "partial" : "ready";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                row.DetailState = "failed";
            }
            return row;
        }
    }
}
