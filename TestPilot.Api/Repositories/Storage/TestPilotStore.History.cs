using TestPilot.Database;
using System.Security.Cryptography;

namespace TestPilot.Api.Repositories.Storage;

public sealed partial class TestPilotStore
{
    private sealed partial class Session
    {
        public TestPilotExecution? FindExecution(string executionId)
        {
            var project = projects.Values.FirstOrDefault(p => p.ProjectId == config?.DefaultProjectId);
            if (project == null) return null;
            var w = new TestPilotWorkspace { ProjectId = project.ProjectUid };
            ReadHistory(w, project.ProjectId, Files(project.ProjectId), false);
            var task = w.Executions.FirstOrDefault(e => e.Id == executionId);
            if (task?.Run != null) task.Run = FindRun(task.Run.Id, w.ProjectId);
            return task;
        }

        public TestPilotRun? FindRun(string runId, string? projectId)
        {
            var project = projects.Values.FirstOrDefault(p => p.ProjectId == config?.DefaultProjectId);
            if (project == null || projectId != null && projectId != project.ProjectUid) return null;
            var id = project.ProjectId;
            var row = db.Queryable<RunRow>().Where(r => r.ProjectId == id && r.RunId == runId).First();
            return row == null ? null : Report(row, Files(id), true);
        }

        private static TestPilotRun Report(RunRow row, Attachments files, bool details)
        {
            var state = row.DetailState;
            if (row.ExpiresAt <= DateTime.UtcNow) state = "expired";
            if (details && row.DetailFile != null && state is "ready" or "partial")
            {
                try { return files.Get<TestPilotRun>(row.DetailFile, "report"); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or CryptographicException or KeyNotFoundException)
                { state = "missing"; }
            }
            return new()
            {
                SummaryOnly = true, DetailState = state, Id = row.RunId, PlanId = row.PlanId, PlanName = row.PlanName,
                PlanCategory = row.PlanCategory, EnvironmentId = row.EnvironmentId, EnvironmentName = row.EnvironmentName,
                StartedAt = new DateTimeOffset(row.StartTicks, TimeSpan.Zero), FinishedAt = Utc(row.FinishedAt) ?? default,
                ElapsedMs = row.ElapsedMs, Status = row.Status, Passed = row.Status == "passed", TotalSteps = row.TotalSteps
            };
        }

        private void ReadHistory(TestPilotWorkspace w, long id, Attachments files, bool details)
        {
            w.Runs = db.Queryable<RunRow>().Where(r => r.ProjectId == id).OrderByDescending(r => r.StartTicks)
                .ToList().Select(r => Report(r, files, details)).ToList();
            var runs = w.Runs.ToDictionary(r => r.Id);
            w.LatestResults = db.Queryable<LatestResultRow>().Where(r => r.ProjectId == id).ToList()
                .Select(r => new TestPilotLatestResult { PlanId = r.PlanId, RunId = r.RunId, Status = r.Status,
                    StartedAt = new DateTimeOffset(r.StartTicks, TimeSpan.Zero), EnvironmentId = r.EnvironmentId,
                    EnvironmentName = r.EnvironmentName }).ToList();
            var items = db.Queryable<BatchItemRow>().Where(r => r.ProjectId == id).OrderBy(r => r.Seq).ToList().ToLookup(x => x.BatchId);
            w.SuiteRuns = db.Queryable<BatchRunRow>().Where(r => r.ProjectId == id).OrderByDescending(r => r.StartedAt)
                .ToList().Select(b => new TestPilotSuiteRun
                {
                    ProjectId = w.ProjectId, Id = b.BatchId, SuiteId = b.BatchId, Name = b.Name, Status = b.Status,
                    StartedAt = Utc(b.StartedAt), FinishedAt = Utc(b.FinishedAt),
                    Items = items[b.BatchId].Select(i => new TestPilotSuiteItem { PlanId = i.PlanId, Name = i.Name,
                        Status = i.Status, RunId = i.RunId, Errors = i.ErrorsFile == null ? [] : files.Get<List<string>>(i.ErrorsFile, "errors") }).ToList()
                }).ToList();
            var batches = w.SuiteRuns.ToDictionary(b => b.Id);
            w.Executions = db.Queryable<ExecutionRow>().Where(r => r.ProjectId == id).OrderByDescending(r => r.StartedAt)
                .ToList().Select(e => new TestPilotExecution
                {
                    Id = e.ExecutionId, ProjectId = w.ProjectId, Kind = e.Kind, Name = e.Name, TargetId = e.TargetId ?? "",
                    Status = e.Status, StartedAt = Utc(e.StartedAt), FinishedAt = Utc(e.FinishedAt), Error = e.ErrorBrief,
                    Run = e.RunId == null ? null : runs.GetValueOrDefault(e.RunId),
                    SuiteRun = e.BatchId == null ? null : batches.GetValueOrDefault(e.BatchId)
                }).ToList();
        }

        private void SaveHistory(TestPilotWorkspace w, long id, Attachments files)
        {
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
                executions.Put(new() { ProjectId = id, ExecutionId = e.Id, Kind = e.Kind, Name = e.Name,
                    Status = e.Status, TargetId = e.Kind == "plan" ? e.TargetId : null, PlanVersion = version,
                    PinnedFile = file, RunId = e.Run?.Id, BatchId = e.SuiteRun?.Id ?? old?.BatchId,
                    ErrorBrief = e.Error == null ? null : Brief(e.Error), StartedAt = e.StartedAt.UtcDateTime,
                    FinishedAt = e.FinishedAt?.UtcDateTime });
            }
            var all = w.SuiteRuns.Concat(w.Executions.Where(e => e.Status == "running" && e.SuiteRun != null).Select(e => e.SuiteRun!));
            foreach (var batch in all.DistinctBy(b => b.Id))
            {
                var source = batchTasks.GetValueOrDefault(batch.Id) ?? batches.Existing.GetValueOrDefault(batch.Id)?.ExecutionId ?? batch.Id;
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
                    if (i.RunId != null) sources[i.RunId] = (source, version);
                    items.Put(new() { ProjectId = id, BatchId = batch.Id, Seq = seq, PlanId = i.PlanId, PlanVersion = version,
                        PinnedFile = file, Status = i.Status, Name = i.Name, RunId = i.RunId,
                        ErrorsFile = i.Errors.Count == 0 ? null : files.Put("errors",Bytes(i.Errors),old?.ErrorsFile) });
                }
            }
            items.RemoveUnused();
            batches.RemoveUnused();
            executions.RemoveUnused();

            var latest = new RowSet<LatestResultRow,string>(db, db.Queryable<LatestResultRow>().Where(x => x.ProjectId == id).ToList(), x => x.PlanId);
            foreach (var r in w.LatestResults.Where(r => plans.ContainsKey(r.PlanId)))
                latest.Put(new() { ProjectId = id, PlanId = r.PlanId, Status = r.Status, RunId = r.RunId,
                    StartedAt = r.StartedAt.UtcDateTime, StartTicks = r.StartedAt.UtcTicks,
                    EnvironmentId = r.EnvironmentId ?? "", EnvironmentName = r.EnvironmentName ?? "" });
            latest.RemoveUnused();

            var reports = new RowSet<RunRow,string>(db, db.Queryable<RunRow>().Where(x => x.ProjectId == id).ToList(), x => x.RunId);
            var now = DateTime.UtcNow;
            var budget = store.Settings.DetailBudget;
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
                reports.Put(row);
            }
            reports.RemoveUnused();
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
                row.DetailFile = files.Put("report", Bytes(r));
                row.DetailState = "ready";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                row.DetailState = "failed";
            }
            return row;
        }
    }
}
