using TestPilot.Database;
using SqlSugar;
using System.Text.Json;
using System.Security.Cryptography;

namespace TestPilot.Api.Repositories.Storage;

public sealed partial class TestPilotStore
{
    private sealed partial class Session(TestPilotStore store, SqlSugarClient db, CancellationToken ct, WriteScope scope = WriteScope.Full, List<string>? published = null)
    {
        private readonly WorkspaceRow? config = db.Queryable<WorkspaceRow>().First();
        private readonly Dictionary<string,ProjectRow> projects = db.Queryable<ProjectRow>()
            .OrderBy(x => x.Pos)
            .ToList().ToDictionary(p => p.ProjectUid);
        private readonly Dictionary<long, Attachments> catalogs = new();
        private readonly List<string> retired = new();
        private readonly Dictionary<long, byte[]> design = new();
        private readonly Dictionary<long, byte[]> environments = new();
        private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
        private static DateTimeOffset? Utc(DateTime? value) => value.HasValue ? Utc(value.Value) : null;
        private static byte[] Digest<T>(T value) => SHA256.HashData(Bytes(value));
        private static string Brief(string? text, int limit = 512)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int chars = 0, bytes = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                if (chars + rune.Utf16SequenceLength > limit || bytes + rune.Utf8SequenceLength > 1024) break;
                chars += rune.Utf16SequenceLength;
                bytes += rune.Utf8SequenceLength;
            }
            return text[..chars];
        }
        private static byte[] Design(TestPilotWorkspace w) =>
            Digest(new { w.Schemas, w.LastScan, w.Apis, w.Plans, w.Generations, w.Profiles, w.ApiCatalogInitialized });

        private Attachments Files(long id, bool onDemand = false) => catalogs.TryGetValue(id, out var files)
            ? files : catalogs[id] = new Attachments(store, db, id, published, onDemand);

        public List<TestPilotProjectSummary> Summaries()
        {
            // 一次取回各项目的索引计数，不展开接口 JSON，也不逐项目发起四次查询。
            var counts = db.Ado.SqlQuery<TestPilotProjectSummary>("""
                SELECT p.project_uid AS Id,
                    (SELECT COUNT(*) FROM av_api a WHERE a.project_id=p.project_id) AS ApiCount,
                    (SELECT COUNT(*) FROM av_plan t WHERE t.project_id=p.project_id) AS PlanCount,
                    (SELECT COUNT(*) FROM av_environment e WHERE e.project_id=p.project_id) AS EnvironmentCount,
                    (SELECT COUNT(*) FROM av_run r WHERE r.project_id=p.project_id) AS RunCount
                FROM av_project p ORDER BY p.pos
                """);
            foreach (var summary in counts)
            {
                var project = projects[summary.Id];
                summary.Name = project.Name;
                summary.Binding = project.SourcePath;
                summary.DataDirectory = Path.Combine(store.Settings.ProjectDataRoot, "objects", project.ProjectId.ToString());
                summary.Active = project.ProjectId == config?.DefaultProjectId;
            }
            if (counts.Count == 0) counts.Add(new() { Id = "local", Name = "默认项目", Active = true });
            return counts;
        }

        private ProjectRow? FindProject(string? projectId)
        {
            var row = projectId == null
                ? projects.Values.FirstOrDefault(p => p.ProjectId == config?.DefaultProjectId)
                : projects.GetValueOrDefault(projectId);
            if (row == null && (projects.Count != 0 || projectId != null && projectId != "local"))
                throw new KeyNotFoundException("项目不存在。");
            return row;
        }

        public bool CanImportInitialCatalog() =>
            FindProject(null) is { ProjectUid: "local", CatalogInitialized: false } row &&
            !db.Queryable<ApiRow>().Any(a => a.ProjectId == row.ProjectId);

        public TestPilotWorkspace Planning(string? projectId, string? planId) =>
            FindProject(projectId) is { } row ? ReadProject(row, false, planId, planning: true) : new();

        // 接口查询不加载计划、环境、报告或附件。
        public TestPilotProject Catalog(string projectId, string? apiId = null)
        {
            var row = FindProject(projectId);
            if (row == null) return new();
            var w = ReadCatalog(row, apiId);
            TestPilotOpenApiImporter.CleanCatalog(w);
            return new TestPilotProject { Id = row.ProjectUid, Name = row.Name, SourcePath = row.SourcePath, Workspace = w };
        }

        private TestPilotWorkspace ReadCatalog(ProjectRow row, string? apiId = null, bool compact = false)
        {
            ct.ThrowIfCancellationRequested();
            var id = row.ProjectId;
            var w = new TestPilotWorkspace
            {
                ProjectId = row.ProjectUid, UpdatedAt = Utc(row.WorkspaceUpdatedAt), ApiCatalogInitialized = row.CatalogInitialized,
                Apis = compact ? [] : ReadOperations(id, apiId)
            };
            if (apiId != null) return w;
            var files = Files(id);
            if (row.SchemasFile != null) w.Schemas = files.Get<JsonElement>(row.SchemasFile, "catalogmodels");
            if (row.ScanFile != null) w.LastScan = files.Get<TestPilotScanChanges>(row.ScanFile, "scan");
            return w;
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

        private TestPilotWorkspace ReadProject(ProjectRow row, bool details, string? planId = null, bool planning = false, bool compact = false)
        {
            ct.ThrowIfCancellationRequested();
            var id = row.ProjectId;
            var files = Files(id, compact || planning && planId != null);
            if (scope != WriteScope.Full)
            {
                // 启动恢复和执行进度只依赖计划标识，不能因计划目录尚未迁移而中断。
                var history = new TestPilotWorkspace { ProjectId = row.ProjectUid, UpdatedAt = Utc(row.WorkspaceUpdatedAt) };
                history.Plans = db.Queryable<PlanRow>().Where(p => p.ProjectId == id)
                    .Select(p => p.PlanId).ToList().Select(key => new TestPilotPlan { Id = key }).ToList();
                if (scope == WriteScope.Startup)
                {
                    ReadEnvironments(id, history);
                    environments[id] = Digest(history.Environments);
                }
                ReadHistory(history, id, files, false);
                return history;
            }
            var w = ReadCatalog(row, compact: compact);
            if (!compact) w.Plans = db.Queryable<PlanRow>().Where(x => x.ProjectId == id)
                .WhereIF(planId != null, x => x.PlanId == planId).OrderBy(x => x.Pos).ToList()
                .Select(p => files.ReadPlan(p.PlanFile)).ToList();
            var generationId = w.Plans.FirstOrDefault()?.GenerationId;
            if (planId == null || generationId != null)
                foreach (var g in db.Queryable<GenerationRow>().Where(x => x.ProjectId == id)
                    .WhereIF(planId != null, x => x.GenerationId == generationId).OrderBy(x => x.Pos).ToList())
                {
                    var generation = files.Get<TestPilotGeneration>(g.DetailFile, "generation");
                    if (compact) generation.PlanCount = g.PlanCount;
                    w.Generations.Add(generation);
                }
            if (!compact)
                foreach (var r in db.Queryable<ProfileRow>().Where(x => x.ProjectId == id).ToList())
                {
                    if (planId != null && !w.Plans.Any(p => p.Profile is { } binding &&
                        binding.Id == r.ProfileId && binding.EnvironmentId == r.EnvironmentId && binding.Version == r.Version)) continue;
                    var profile = files.Get<SharedProfile>(r.ProfileFile, "profile");
                    if (profile.EnvironmentId != r.EnvironmentId || profile.Id != r.ProfileId || profile.Version != r.Version)
                        throw new InvalidDataException($"共享配置引用不匹配 {r.ProfileFile}");
                    w.Profiles.Add(profile);
                }
            ReadEnvironments(id, w);
            if (db.Ado.Transaction != null)
            {
                design[id] = Design(w);
                environments[id] = Digest(w.Environments);
            }
            TestPilotOpenApiImporter.CleanCatalog(w);
            if (!planning) ReadHistory(w, id, files, details);
            return w;
        }

        // 在同一次读取中核对目标及登录接口，不加载计划、报告和附件。
        public (TestPilotOperation, TestPilotEnvironment, TestPilotOperation?) DebugTarget(ApiDebugRequest request)
        {
            var row = FindProject(request.ProjectId)
                ?? throw new BusinessException(FailureKind.Missing, "未找到调试项目。");
            var w = ReadCatalog(row, request.ApiId);
            TestPilotOpenApiImporter.CleanCatalog(w);
            var api = w.Apis.SingleOrDefault(a => a.Id == request.ApiId)
                ?? throw new BusinessException(FailureKind.Missing, "未找到该接口，请刷新目录。");
            ReadEnvironments(row.ProjectId, w);
            if (RevisionHash.Environment(w) != request.EnvironmentRevision)
                throw new BusinessException(FailureKind.Conflict, "环境配置已变化，请刷新并重新确认请求地址。");
            var environment = w.Environments.SingleOrDefault(e => e.Id == request.EnvironmentId)
                ?? throw new BusinessException(FailureKind.Missing, "未找到所选执行环境。");
            var loginApi = environment.Authentication?.Login is { } login && login.Account(request.AuthRole) != null
                ? login.ApiId == api.Id ? api : Catalog(row.ProjectUid, login.ApiId).Workspace.Apis.SingleOrDefault()
                : null;
            return (api, environment, loginApi);
        }

        private void ReadEnvironments(long id, TestPilotWorkspace w)
        {
            var auth = db.Queryable<EnvironmentAuthRow>().Where(x => x.ProjectId == id).ToList()
                .ToDictionary(x => x.EnvironmentId, x => JsonSerializer.Deserialize<EnvironmentAuth>(x.AuthJson, JsonOptions)
                    ?? throw new InvalidDataException("环境认证配置为空。"));
            var scripts = db.Queryable<SigningScriptRow>().Where(x => x.ProjectId == id).ToList()
                .ToDictionary(x => x.EnvironmentId, x => JsonSerializer.Deserialize<SigningScript>(x.ScriptJson, JsonOptions)
                    ?? throw new InvalidDataException("签名脚本配置为空。"));
            var signing = db.Queryable<RequestSigningRow>().Where(x => x.ProjectId == id).ToList()
                .ToDictionary(x => x.EnvironmentId, x => new RequestSigning(x.PathPrefix, x.Secret, scripts.GetValueOrDefault(x.EnvironmentId)));
            var roles = db.Queryable<RoleCredentialRow>().Where(x => x.ProjectId == id).OrderBy(x => x.Pos).ToList()
                .ToLookup(x => x.EnvironmentId);
            foreach (var env in db.Queryable<EnvironmentRow>().Where(x => x.ProjectId == id).OrderBy(x => x.Pos).ToList())
            {
                if (env.PrivateFile != null)
                {
                    w.Environments.Add(Files(id).ReadPrivate(env.PrivateFile, env.EnvironmentId));
                    continue;
                }
                w.Environments.Add(new()
                {
                    Id = env.EnvironmentId, Name = env.Name, BaseUrl = env.BaseUrl,
                    Signing = signing.GetValueOrDefault(env.EnvironmentId),
                    Authentication = auth.GetValueOrDefault(env.EnvironmentId),
                    Headers = JsonSerializer.Deserialize<Dictionary<string, string>>(env.HeadersJson, JsonOptions) ?? [],
                    Variables = JsonSerializer.Deserialize<Dictionary<string, string>>(env.VariablesJson, JsonOptions) ?? [],
                    RoleCredentials = roles[env.EnvironmentId].Select(r => new TestPilotRoleCredential
                    {
                        Role = r.RoleName, HeaderName = r.HeaderName, Prefix = r.Prefix,
                        Token = r.Token
                    }).ToList()
                });
            }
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
                    if (scope != WriteScope.History && (!environments.TryGetValue(id, out var env) || !Digest(w.Environments).SequenceEqual(env)))
                    {
                        SaveEnvironments(id, w);
                        row.EnvironmentRevision++;
                    }
                    foreach (var path in db.Queryable<EnvironmentRow>().Where(x => x.ProjectId == id).Select(x => x.PrivateFile).ToList())
                        files.Keep(path);
                    // 已有项目在启动时只读了计划 ID。只有首次创建的默认项目需要初始化设计。
                    var saveDesign = scope == WriteScope.Full || scope == WriteScope.Startup && !projects.ContainsKey(p.Id);
                    if (saveDesign && (!design.TryGetValue(id, out var hash) || !Design(w).SequenceEqual(hash)))
                        SaveDesign(row, w, files);
                    else
                    {
                        files.Keep(row.SchemasFile);
                        files.Keep(row.ScanFile);
                        foreach (var path in db.Queryable<ApiRow>().Where(x => x.ProjectId == id).Select(x => x.SpecFile).ToList()) files.Keep(path);
                        foreach (var g in db.Queryable<GenerationRow>().Where(x => x.ProjectId == id).ToList()) files.Keep(g.DetailFile);
                    }
                    foreach (var file in db.Queryable<ProfileRow>().Where(x => x.ProjectId == id).Select(x => x.ProfileFile).ToList()) files.Keep(file);
                    SaveHistory(w, id, files);
                    files.Retire(retired);
                }
                db.Updateable(row).ExecuteCommand();
            }
            if (active.DefaultProjectId == null) throw new InvalidDataException("当前项目不存在。");
            if (config == null) db.Insertable(active).ExecuteCommand();
            else db.Updateable(active).ExecuteCommand();
            foreach (var old in projects.Values.Where(x => !kept.Contains(x.ProjectUid))) DeleteProject(old);
        }

        private void DeleteProject(ProjectRow row)
        {
            var id = row.ProjectId;
            db.Deleteable<LatestResultRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<BatchItemRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<BatchRunRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<ExecutionRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<ExecutionScopeRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<RunRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<PlanApiRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<PlanRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<GenerationRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<RoleCredentialRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<SigningScriptRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<RequestSigningRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<EnvironmentAuthRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<ProfileRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<EnvironmentRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            db.Deleteable<ApiRow>().Where(x => x.ProjectId == id).ExecuteCommand();
            Files(id).Retire(retired);
            retired.Add(Path.Combine(store.Settings.ProjectDataRoot, $"descriptions-{id}.idx"));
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

        private static bool NeedsPrivateFile(TestPilotEnvironment env) =>
            JsonSerializer.SerializeToUtf8Bytes(new { env.Headers, env.Variables, env.RoleCredentials, env.Signing, env.Authentication }, FileJson).Length > 4096;

        public void UpgradeEnvironments(long id)
        {
            var workspace = new TestPilotWorkspace();
            ReadEnvironments(id, workspace);
            if (!workspace.Environments.Any(NeedsPrivateFile)) return;
            SaveEnvironments(id, workspace);
            var check = new TestPilotWorkspace();
            ReadEnvironments(id, check);
            if (!Digest(workspace.Environments).SequenceEqual(Digest(check.Environments)))
                throw new InvalidDataException($"项目 {id} 的环境配置迁移校验失败。");
        }

        private void SaveEnvironments(long id, TestPilotWorkspace w)
        {
            var auth = new RowSet<EnvironmentAuthRow,string>(db, db.Queryable<EnvironmentAuthRow>().Where(x => x.ProjectId == id).ToList(), x => x.EnvironmentId);
            var signatures = new RowSet<RequestSigningRow,string>(db, db.Queryable<RequestSigningRow>().Where(x => x.ProjectId == id).ToList(), x => x.EnvironmentId);
            var scripts = new RowSet<SigningScriptRow,string>(db, db.Queryable<SigningScriptRow>().Where(x => x.ProjectId == id).ToList(), x => x.EnvironmentId);
            var envs = new RowSet<EnvironmentRow,string>(db, db.Queryable<EnvironmentRow>().Where(x => x.ProjectId == id).ToList(), x => x.EnvironmentId);
            var roles = new RowSet<RoleCredentialRow,(string,string)>(db, db.Queryable<RoleCredentialRow>().Where(x => x.ProjectId == id).ToList(), x => (x.EnvironmentId,x.RoleKey));
            int pos = 0;
            foreach (var env in w.Environments)
            {
                if (NeedsPrivateFile(env))
                {
                    var file = Files(id).WritePrivate(env, envs.Existing.GetValueOrDefault(env.Id)?.PrivateFile);
                    envs.Put(new() { ProjectId = id, EnvironmentId = env.Id, Name = env.Name, BaseUrl = env.BaseUrl,
                        Pos = pos++, PrivateFile = file });
                    continue;
                }
                envs.Put(new() { ProjectId = id, EnvironmentId = env.Id, Name = env.Name, BaseUrl = env.BaseUrl, Pos = pos++,
                    HeadersJson = JsonSerializer.Serialize(env.Headers, FileJson),
                    VariablesJson = JsonSerializer.Serialize(env.Variables, FileJson) });
                if (env.Signing is { } signing)
                    signatures.Put(new() { ProjectId = id, EnvironmentId = env.Id, PathPrefix = signing.PathPrefix, Secret = signing.Secret });
                if (env.Signing?.Script is { } script)
                    scripts.Put(new() { ProjectId = id, EnvironmentId = env.Id, ScriptJson = JsonSerializer.Serialize(script, FileJson) });
                if (env.Authentication != null)
                    auth.Put(new() { ProjectId = id, EnvironmentId = env.Id, AuthJson = JsonSerializer.Serialize(env.Authentication, FileJson) });
                int roleIndex = 0;
                foreach (var role in env.RoleCredentials)
                {
                    var key = role.Role.ToUpperInvariant();
                    roles.Put(new() { ProjectId = id, EnvironmentId = env.Id, RoleKey = key, RoleName = role.Role,
                        Prefix = role.Prefix, HeaderName = role.HeaderName, Pos = roleIndex++,
                        Token = role.Token });
                }
            }
            roles.RemoveUnused();
            scripts.RemoveUnused();
            signatures.RemoveUnused();
            auth.RemoveUnused();
            envs.RemoveUnused();
        }

        private void SaveDesign(ProjectRow row, TestPilotWorkspace w, Attachments files)
        {
            var id = row.ProjectId;
            row.DesignRevision++;
            retired.Add(Path.Combine(store.Settings.ProjectDataRoot, $"descriptions-{id}.idx"));
            var savedProfiles = db.Queryable<ProfileRow>().Where(x => x.ProjectId == id).ToList()
                .ToDictionary(x => (x.EnvironmentId, x.ProfileId, x.Version));
            foreach (var profile in w.Profiles)
            {
                if (savedProfiles.ContainsKey((profile.EnvironmentId, profile.Id, profile.Version))) continue;
                db.Insertable(new ProfileRow
                {
                    ProjectId = id, EnvironmentId = profile.EnvironmentId, ProfileId = profile.Id, Version = profile.Version,
                    Name = profile.Name, CreatedAt = profile.CreatedAt.UtcDateTime, ProfileFile = files.PutJson("profile", profile)
                }).ExecuteCommand();
            }
            row.CatalogInitialized = w.ApiCatalogInitialized;
            row.SchemasFile = files.PutJson("catalogmodels", w.Schemas, row.SchemasFile);
            row.ScanFile = w.LastScan == null ? null : files.PutJson("scan", w.LastScan, row.ScanFile);
            var apis = new RowSet<ApiRow, string>(db, db.Queryable<ApiRow>().Where(x => x.ProjectId == id).ToList(),
                x => x.ApiId.ToUpperInvariant());
            var apiIds = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var generations = new RowSet<GenerationRow,string>(db, db.Queryable<GenerationRow>().Where(x => x.ProjectId == id).ToList(), x => x.GenerationId);
            var plans = new RowSet<PlanRow,string>(db, db.Queryable<PlanRow>().Where(x => x.ProjectId == id).ToList(), x => x.PlanId);
            var links = new RowSet<PlanApiRow,(string,long)>(db, db.Queryable<PlanApiRow>().Where(x => x.ProjectId == id).ToList(), x => (x.PlanId, x.ApiRowId));
            int pos = 0;
            foreach (var api in w.Apis)
            {
                if (apiIds.ContainsKey(api.Id)) throw new InvalidDataException($"项目内接口标识重复：{api.Id}");
                var existing = apis.Existing.GetValueOrDefault(api.Id.ToUpperInvariant());
                var entry = new ApiRow { Id = existing?.Id ?? 0, ProjectId = id, ApiId = api.Id, Name = Brief(api.Name, 255), Method = api.Method,
                    Path = api.Path, GroupName = Brief(DisplayGroup(api), 255), Pos = pos++, SyncedAt = api.SyncedAt == default ? null : api.SyncedAt.UtcDateTime,
                    SpecFile = files.PutJson("apispec", api, existing?.SpecFile) };
                if (existing == null) entry.Id = db.Insertable(entry).ExecuteReturnBigIdentity();
                else apis.Put(entry);
                apiIds.Add(api.Id, entry.Id);
            }
            pos = 0;
            var counts = w.Plans.ToLookup(p => p.GenerationId);
            foreach (var g in w.Generations)
            {
                generations.Put(new() { ProjectId = id, GenerationId = g.Id, Title = Brief(g.Goal,255), Mode = g.Mode, Pos = pos++,
                    CreatedAt = g.CreatedAt.UtcDateTime, PlanCount = counts[g.Id].Count(), GapCount = g.Gaps.Count,
                    DetailFile = files.PutJson("generation", g, generations.Existing.GetValueOrDefault(g.Id)?.DetailFile) });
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
                    Version = old == null ? 1 : old.Version + (file == old.PlanFile ? 0 : 1),
                    CreatedAt = plan.CreatedAt.UtcDateTime, UpdatedAt = plan.UpdatedAt.UtcDateTime });
                foreach (var apiId in plan.Steps.Where(s => s.Kind != "manual").Select(s => s.ApiId).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    // 已移除的接口只留在计划快照中。再次扫描到该接口时按新目录 ID 恢复关联。
                    if (apiIds.TryGetValue(apiId, out var apiRowId))
                        links.Put(new() { ProjectId = id, PlanId = plan.Id, ApiRowId = apiRowId });
                }
            }
            links.RemoveUnused();
            plans.RemoveUnused();
            generations.RemoveUnused();
            apis.RemoveUnused();
        }
    }
}
