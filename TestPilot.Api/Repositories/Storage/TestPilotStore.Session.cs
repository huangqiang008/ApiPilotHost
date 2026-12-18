using TestPilot.Database;
using Microsoft.AspNetCore.DataProtection;
using SqlSugar;
using System.Text.Json;
using System.Text;
using System.Security.Cryptography;

namespace TestPilot.Api.Repositories.Storage;

public sealed partial class TestPilotStore
{
    private sealed partial class Session(TestPilotStore store, SqlSugarClient db, CancellationToken ct, bool historyOnly = false, List<string>? published = null)
    {
        private readonly WorkspaceRow? config = db.Queryable<WorkspaceRow>().First();
        private readonly Dictionary<string,ProjectRow> projects = db.Queryable<ProjectRow>().OrderBy(x => x.Pos)
            .ToList().ToDictionary(p => p.ProjectUid);
        private readonly Dictionary<long, Attachments> catalogs = new();
        private readonly List<string> retired = new();
        private readonly Dictionary<long, byte[]> design = new();
        private readonly Dictionary<long, byte[]> environments = new();
        private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
        private static DateTimeOffset? Utc(DateTime? value) => value.HasValue ? Utc(value.Value) : null;
        private static byte[] Digest<T>(T value) => SHA256.HashData(Bytes(value));
        private static byte[] ApiKey(string id) => SHA256.HashData(Encoding.UTF8.GetBytes(id.ToUpperInvariant()));
        private static string Brief(string? text, int limit = 512) => text == null ? "" :
            text.Length <= limit ? text : text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];
        private static byte[] Design(TestPilotWorkspace w) =>
            Digest(new { w.Schemas, w.LastScan, w.Apis, w.Plans, w.Generations, w.ApiCatalogInitialized });

        private Attachments Files(long id) => catalogs.TryGetValue(id, out var files)
            ? files : catalogs[id] = new Attachments(store, db, id, published);

        public List<TestPilotProjectSummary> Summaries()
        {
            var counts = new List<TestPilotProjectSummary>();
            foreach (var project in projects.Values)
            {
                long id = project.ProjectId;
                counts.Add(new()
                {
                    Id = project.ProjectUid, Name = project.Name, SourcePath = project.SourcePath,
                    DataDirectory = Path.Combine(store.Settings.ProjectDataRoot, "objects", id.ToString()),
                    ApiCount = db.Queryable<ApiRow>().Count(x => x.ProjectId == id),
                    PlanCount = db.Queryable<PlanRow>().Count(x => x.ProjectId == id),
                    EnvironmentCount = db.Queryable<EnvironmentRow>().Count(x => x.ProjectId == id),
                    RunCount = db.Queryable<RunRow>().Count(x => x.ProjectId == id),
                    Active = id == config?.DefaultProjectId
                });
            }
            if (counts.Count == 0) counts.Add(new() { Id = "local", Name = "默认项目", Active = true });
            return counts;
        }

        public TestPilotWorkspace Planning(string? projectId, string? planId)
        {
            var row = projects.Values.FirstOrDefault(p => projectId == null
                ? p.ProjectId == config?.DefaultProjectId : p.ProjectUid == projectId);
            if (row == null)
            {
                if (projects.Count == 0 && (projectId == null || projectId == "local")) return new();
                throw new KeyNotFoundException("项目不存在。");
            }
            return ReadProject(row, false, planId, planning: true);
        }

        public TestPilotState Load(bool details)
        {
            var state = new TestPilotState { McpEnabled = config?.McpEnabled ?? false };
            foreach (var row in projects.Values)
            {
                if (row.ProjectId == config?.DefaultProjectId) state.ActiveProjectId = row.ProjectUid;
                state.Projects.Add(new()
                {
                    Id = row.ProjectUid, Name = row.Name, SourcePath = row.SourcePath,
                    CreatedAt = Utc(row.CreatedAt), UpdatedAt = Utc(row.UpdatedAt),
                    Loader = () => ReadProject(row, details)
                });
            }
            if (state.Projects.Count == 0) state.Projects.Add(new() { Name = "默认项目" });
            else if (!projects.ContainsKey(state.ActiveProjectId)) state.ActiveProjectId = state.Projects[0].Id;
            return state;
        }

        private TestPilotWorkspace ReadProject(ProjectRow row, bool details, string? planId = null, bool planning = false)
        {
            ct.ThrowIfCancellationRequested();
            var id = row.ProjectId;
            var files = Files(id);
            if (historyOnly)
            {
                // 保存执行进度和结果只需要计划标识，不能展开附件或解密整套环境。
                var history = new TestPilotWorkspace { ProjectId = row.ProjectUid };
                history.Plans = db.Queryable<PlanRow>().Where(p => p.ProjectId == id)
                    .Select(p => p.PlanId).ToList().Select(key => new TestPilotPlan { Id = key }).ToList();
                ReadHistory(history, id, files, false);
                return history;
            }
            var w = new TestPilotWorkspace
            {
                ProjectId = row.ProjectUid, UpdatedAt = Utc(row.WorkspaceUpdatedAt), ApiCatalogInitialized = row.CatalogInitialized,
                Apis = db.Queryable<ApiRow>().Where(x => x.ProjectId == id).OrderBy(x => x.Pos).ToList()
                    .Select(a => files.Get<TestPilotOperation>(a.SpecFile, "api")).ToList(),
                Plans = db.Queryable<PlanRow>().Where(x => x.ProjectId == id)
                    .WhereIF(planId != null, x => x.PlanId == planId).OrderBy(x => x.Pos).ToList()
                    .Select(p => files.ReadPlan(p.PlanFile)).ToList(),
                Generations = db.Queryable<GenerationRow>().Where(x => x.ProjectId == id).OrderBy(x => x.Pos).ToList()
                    .Select(g => files.Get<TestPilotGeneration>(g.DetailFile, "generation")).ToList()
            };
            if (row.SchemasFile != null) w.Schemas = files.Get<JsonElement>(row.SchemasFile, "schemas");
            if (row.ScanFile != null) w.LastScan = files.Get<TestPilotScanChanges>(row.ScanFile, "scan");
            var roles = db.Queryable<RoleCredentialRow>().Where(x => x.ProjectId == id).OrderBy(x => x.Pos).ToList()
                .ToLookup(x => x.EnvironmentId);
            foreach (var env in db.Queryable<EnvironmentRow>().Where(x => x.ProjectId == id).OrderBy(x => x.Pos).ToList())
            {
                var protector = store.protector.CreateProtector($"environment/{id}/{env.EnvironmentId}");
                var secrets = Decode<EnvSecrets>(protector.Unprotect(env.ConfigCipher));
                w.Environments.Add(new()
                {
                    Id = env.EnvironmentId, Name = env.Name, BaseUrl = env.BaseUrl,
                    Headers = secrets.Headers, Variables = secrets.Variables,
                    RoleCredentials = roles[env.EnvironmentId].Select(r => new TestPilotRoleCredential
                    {
                        Role = r.RoleName, HeaderName = r.HeaderName, Prefix = r.Prefix,
                        Token = Encoding.UTF8.GetString(protector.CreateProtector(r.RoleKey).Unprotect(r.TokenCipher))
                    }).ToList()
                });
            }
            if (db.Ado.Transaction != null)
            {
                design[id] = Design(w);
                environments[id] = Digest(w.Environments);
            }
            TestPilotOpenApiImporter.CleanCatalog(w);
            if (!planning) ReadHistory(w, id, files, details);
            return w;
        }

        public void Save(TestPilotState state)
        {
            var kept = new HashSet<string>();
            var active = new WorkspaceRow { SingletonId = 1, McpEnabled = state.McpEnabled, SchemaVersion = TestPilotDatabase.SchemaVersion };
            foreach (var (p, index) in state.Projects.Select((p, index) => (p, index)))
            {
                ct.ThrowIfCancellationRequested();
                if (!kept.Add(p.Id)) throw new InvalidDataException("项目 ID 重复。");
                if (!projects.TryGetValue(p.Id, out var row))
                {
                    row = new ProjectRow { ProjectUid = p.Id, Name = p.Name, CreatedAt = p.CreatedAt.UtcDateTime,
                        UpdatedAt = p.UpdatedAt.UtcDateTime, WorkspaceUpdatedAt = p.Workspace.UpdatedAt.UtcDateTime };
                    row.ProjectId = db.Insertable(row).ExecuteReturnBigIdentity();
                }
                if (p.Id == state.ActiveProjectId) active.DefaultProjectId = row.ProjectId;
                if (!p.Loaded && row.Pos == index && row.Name == p.Name && row.SourcePath == p.SourcePath) continue;
                row.Pos = index;
                row.SourcePath = p.SourcePath;
                row.Name = p.Name;
                row.UpdatedAt = p.UpdatedAt.UtcDateTime;
                if (p.Loaded)
                {
                    var id = row.ProjectId;
                    var w = p.Workspace;
                    w.ProjectId = p.Id;
                    row.WorkspaceUpdatedAt = w.UpdatedAt.UtcDateTime;
                    var files = Files(id);
                    if (!historyOnly && (!environments.TryGetValue(id, out var env) || !Digest(w.Environments).SequenceEqual(env)))
                    {
                        SaveEnvironments(id, w);
                        row.EnvironmentRevision++;
                    }
                    if (!historyOnly && (!design.TryGetValue(id, out var hash) || !Design(w).SequenceEqual(hash)))
                        SaveDesign(row, w, files);
                    else
                    {
                        files.Keep(row.SchemasFile);
                        files.Keep(row.ScanFile);
                        foreach (var a in db.Queryable<ApiRow>().Where(x => x.ProjectId == id).ToList()) files.Keep(a.SpecFile);
                        foreach (var g in db.Queryable<GenerationRow>().Where(x => x.ProjectId == id).ToList()) files.Keep(g.DetailFile);
                    }
                    SaveHistory(w, id, files);
                    db.Updateable(row).ExecuteCommand();
                    files.Retire(retired);
                }
                else db.Updateable(row).ExecuteCommand();
            }
            if (active.DefaultProjectId == null) throw new InvalidDataException("当前项目不存在。");
            if (config == null) db.Insertable(active).ExecuteCommand();
            else db.Updateable(active).ExecuteCommand();
            foreach (var old in projects.Values.Where(x => !kept.Contains(x.ProjectUid))) DeleteProject(old);
        }

        private void DeleteProject(ProjectRow row)
        {
            var id = row.ProjectId;
            row.SchemasFile = row.ScanFile = null;
            db.Updateable(row).ExecuteCommand();
            db.Deleteable<LatestResultRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<BatchItemRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<BatchRunRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<ExecutionRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<RunRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<PlanApiRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<PlanRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<GenerationRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<RoleCredentialRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<EnvironmentRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<ApiRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            Files(id).Retire(retired);
            db.Deleteable(row).ExecuteCommand();
        }

        public void Cleanup() => RemoveFiles(retired);

        public static void RemoveFiles(IEnumerable<string> paths)
        {
            foreach (var file in paths)
            {
                try { File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 提交后不回滚业务结果 */ }
            }
        }

        private sealed record EnvSecrets(Dictionary<string,string> Headers, Dictionary<string,string> Variables);

        private void SaveEnvironments(long id, TestPilotWorkspace w)
        {
            var envs = new RowSet<EnvironmentRow,string>(db, db.Queryable<EnvironmentRow>().Where(x => x.ProjectId == id).ToList(), x => x.EnvironmentId);
            var roles = new RowSet<RoleCredentialRow,(string,string)>(db, db.Queryable<RoleCredentialRow>().Where(x => x.ProjectId == id).ToList(), x => (x.EnvironmentId,x.RoleKey));
            int pos = 0;
            foreach (var env in w.Environments)
            {
                var protector = store.protector.CreateProtector($"environment/{id}/{env.Id}");
                envs.Put(new() { ProjectId = id, EnvironmentId = env.Id, Name = env.Name, BaseUrl = env.BaseUrl, Pos = pos++,
                    ConfigCipher = protector.Protect(Bytes(new EnvSecrets(env.Headers,env.Variables))) });
                int roleIndex = 0;
                foreach (var role in env.RoleCredentials)
                {
                    var key = role.Role.ToUpperInvariant();
                    roles.Put(new() { ProjectId = id, EnvironmentId = env.Id, RoleKey = key, RoleName = role.Role,
                        Prefix = role.Prefix, HeaderName = role.HeaderName, Pos = roleIndex++,
                        TokenCipher = protector.CreateProtector(key).Protect(Encoding.UTF8.GetBytes(role.Token)) });
                }
            }
            roles.RemoveUnused();
            envs.RemoveUnused();
        }

        private void SaveDesign(ProjectRow row, TestPilotWorkspace w, Attachments files)
        {
            var id = row.ProjectId;
            row.DesignRevision++;
            row.CatalogInitialized = w.ApiCatalogInitialized;
            row.SchemasFile = files.Put("schemas", Bytes(w.Schemas), row.SchemasFile);
            row.ScanFile = w.LastScan == null ? null : files.Put("scan", Bytes(w.LastScan), row.ScanFile);
            var apis = new RowSet<ApiRow,string>(db, db.Queryable<ApiRow>().Where(x => x.ProjectId == id).ToList(), x => Key(x.ApiKey));
            var generations = new RowSet<GenerationRow,string>(db, db.Queryable<GenerationRow>().Where(x => x.ProjectId == id).ToList(), x => x.GenerationId);
            var plans = new RowSet<PlanRow,string>(db, db.Queryable<PlanRow>().Where(x => x.ProjectId == id).ToList(), x => x.PlanId);
            var links = new RowSet<PlanApiRow,(string,string)>(db, db.Queryable<PlanApiRow>().Where(x => x.ProjectId == id).ToList(), x => (x.PlanId,Key(x.ApiKey)));
            int pos = 0;
            foreach (var api in w.Apis)
            {
                var key = ApiKey(api.Id);
                var old = apis.Existing.GetValueOrDefault(Key(key));
                apis.Put(new() { ProjectId = id, ApiKey = key, ApiId = api.Id, Name = api.Name, Method = api.Method,
                    Path = api.Path, GroupName = api.Group, Pos = pos++, SyncedAt = api.SyncedAt == default ? null : api.SyncedAt.UtcDateTime,
                    SpecFile = files.Put("api", Bytes(api), old?.SpecFile) });
            }
            pos = 0;
            var counts = w.Plans.ToLookup(p => p.GenerationId);
            foreach (var g in w.Generations)
            {
                generations.Put(new() { ProjectId = id, GenerationId = g.Id, Title = Brief(g.Goal,255), Mode = g.Mode, Pos = pos++,
                    CreatedAt = g.CreatedAt.UtcDateTime, PlanCount = counts[g.Id].Count(), GapCount = g.Gaps.Count,
                    DetailFile = files.Put("generation", Bytes(g), generations.Existing.GetValueOrDefault(g.Id)?.DetailFile) });
            }
            pos = 0;
            foreach (var removed in plans.Existing.Keys.Except(w.Plans.Select(p => p.Id)))
                db.Deleteable<LatestResultRow>().Where(x => x.ProjectId == id && x.PlanId == removed).ExecuteCommand();
            foreach (var plan in w.Plans)
            {
                ct.ThrowIfCancellationRequested();
                var old = plans.Existing.GetValueOrDefault(plan.Id);
                var file = files.WritePlan(plan, old?.PlanFile);
                plans.Put(new() { ProjectId = id, PlanId = plan.Id, Name = plan.Name, Category = plan.Category, Pos = pos++,
                    EnvironmentId = plan.EnvironmentId, Source = plan.Source, GenerationId = plan.GenerationId,
                    NeedsReview = plan.NeedsReview, StepCount = plan.Steps.Count, PlanFile = file,
                    Version = old == null ? 1 : old.Version + (file.SequenceEqual(old.PlanFile) ? 0 : 1),
                    CreatedAt = plan.CreatedAt.UtcDateTime, UpdatedAt = plan.UpdatedAt.UtcDateTime });
                foreach (var apiId in plan.Steps.Where(s => s.Kind != "manual").Select(s => s.ApiId).Distinct(StringComparer.OrdinalIgnoreCase))
                    links.Put(new() { ProjectId = id, PlanId = plan.Id, ApiKey = ApiKey(apiId) });
            }
            // SqlSugar 的对象删除在部分驱动下会将 byte[] 主键转为字符串。
            foreach (var link in links.Existing.Values)
            {
                if (links.IsRetained(link)) continue;
                var planId = link.PlanId;
                var apiKey = link.ApiKey;
                db.Deleteable<PlanApiRow>().Where(x => x.ProjectId == id && x.PlanId == planId && x.ApiKey == apiKey).ExecuteCommand();
            }
            plans.RemoveUnused();
            generations.RemoveUnused();
            foreach (var api in apis.Existing.Values)
            {
                if (apis.IsRetained(api)) continue;
                var key = api.ApiKey;
                db.Deleteable<ApiRow>().Where(x => x.ProjectId == id && x.ApiKey == key).ExecuteCommand();
            }
        }
    }
}
