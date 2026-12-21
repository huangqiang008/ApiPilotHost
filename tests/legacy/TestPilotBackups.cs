using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api;

/// <summary>旧版项目备份格式。版本号用于导入兼容性检查，IncludesSecrets 记录导出时的选择。</summary>
public sealed class TestPilotBackup
{
    public int Version { get; set; } = 1;
    public bool IncludesSecrets { get; set; }
    public TestPilotProject Project { get; set; } = new();
}
/// <summary>旧版导入预览参数。new 创建新项目，merge 向预览时的当前项目补充缺失条目。</summary>
public sealed class TestPilotImportRequest
{
    public string Mode { get; set; } = "new";
    public TestPilotBackup Backup { get; set; } = new();
}

/// <summary>保留原项目备份和导入预览逻辑。当前网页的备份路由由 TestPilotLocalOnlyAttribute 统一返回 410。</summary>
public sealed class TestPilotBackups(TestPilotStore store)
{
    private sealed record Preview(DateTimeOffset Created, string Mode, string TargetId, string Revision, TestPilotProject Project);
    private readonly ConcurrentDictionary<string, Preview> previews = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static string Revision(TestPilotProject project) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(project, Json)));

    /// <summary>在读取副本上移除本机源码绑定和任务信息。未选择包含凭据时额外清理环境、参数、历史报告及步骤输入。</summary>
    internal async Task<TestPilotBackup> ExportAsync(string id, bool includeSecrets, CancellationToken ct)
    {
        var project = await store.ReadAsync(s => s.Projects.FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("项目不存在。"), ct);
        project.SourcePath = null;
        project.Workspace.Executions.Clear();
        if (!includeSecrets)
        {
            project.Workspace.Runs.Clear(); project.Workspace.SuiteRuns.Clear();
            foreach (var env in project.Workspace.Environments) { env.Authentication = null; env.Signing = null; env.Headers.Clear(); foreach (var key in env.Variables.Keys.ToList()) env.Variables[key] = ""; foreach (var role in env.RoleCredentials) role.Token = ""; }
            foreach (var plan in project.Workspace.Plans) foreach (var parameter in plan.Parameters) parameter.Value = null;
            foreach (var row in project.Workspace.Plans.SelectMany(p => p.DataRows))
                foreach (var key in row.Values.Select(p => p.Key).ToList()) row.Values[key] = null;
            // 按字段名递归清理结构化输入。自由文本可能包含业务数据，IncludesSecrets 只描述导出选项。
            void Scrub(JsonNode? value)
            {
                if (value is JsonArray array) foreach (var item in array) Scrub(item);
                if (value is not JsonObject obj) return;
                foreach (var key in obj.Select(p => p.Key).ToList())
                    if (key.Equals("auth", StringComparison.OrdinalIgnoreCase) || key.Equals("headers", StringComparison.OrdinalIgnoreCase) || key.Equals("cookies", StringComparison.OrdinalIgnoreCase)) obj[key] = new JsonObject();
                    else if (System.Text.RegularExpressions.Regex.IsMatch(key, "password|secret|token|authorization|api.?key|base64", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) obj[key] = null;
                    else Scrub(obj[key]);
            }
            foreach (var step in project.Workspace.Plans.SelectMany(p => p.Steps)) Scrub(step.Input);
        }
        return new TestPilotBackup { IncludesSecrets = includeSecrets, Project = project };
    }

    /// <summary>检查备份格式和计划引用，返回与当前项目的冲突清单。预览只在当前服务进程中暂存。</summary>
    internal async Task<object> PreviewAsync(TestPilotImportRequest request, CancellationToken ct)
    {
        if (request.Mode is not ("new" or "merge") || request.Backup?.Version != 1 || request.Backup.Project is null)
            throw new ArgumentException("仅支持版本1备份和 new/merge 模式。");
        var p = JsonSerializer.Deserialize<TestPilotProject>(JsonSerializer.Serialize(request.Backup.Project, Json), Json)!;
        var w = p.Workspace;
        if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 100 || w is null || w.Apis is null || w.Plans is null || w.Environments is null || w.Suites is null ||
            w.Apis.Any(a => a is null || string.IsNullOrWhiteSpace(a.Id) || string.IsNullOrWhiteSpace(a.Path)) ||
            w.Plans.Any(a => a is null || string.IsNullOrWhiteSpace(a.Id) || a.Steps is null || a.Parameters is null || a.Coverage is null || a.DataRows is null ||
                a.Parameters.Any(p => p is null || p.Choices is null) || a.Coverage.Any(c => c is null) ||
                a.Steps.Any(s => s is null || s.Input is null || s.Extract is null || s.Assertions is null || s.Extract.Any(e => e is null) || s.Assertions.Any(e => e is null))) ||
            w.Environments.Any(a => a is null || string.IsNullOrWhiteSpace(a.Id) || a.Headers is null || a.Variables is null || TestPilotRoleCredentials.CheckConfiguration(a).Count > 0) ||
            w.Suites.Any(s => s is null || s.PlanIds is null) || w.Apis.Count > 10000 || w.Plans.Count > 1000 ||
            w.Plans.Select(a => a.Id).Distinct().Count() != w.Plans.Count || w.Apis.Select(a => a.Id.ToLowerInvariant()).Distinct().Count() != w.Apis.Count ||
            w.Environments.Select(a => a.Id).Distinct().Count() != w.Environments.Count ||
            w.Suites.Select(s => s.Id).Distinct().Count() != w.Suites.Count || w.Schemas.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("备份结构无效、ID重复或超过数量限制。");
        w.Runs = new(); w.SuiteRuns = new(); w.Executions = new(); p.SourcePath = null;
        foreach (var plan in w.Plans)
        {
            if (plan.Steps.Any(s => s is null || !string.IsNullOrWhiteSpace(s.PreScript) || !string.IsNullOrWhiteSpace(s.PostScript))) throw new ArgumentException("备份步骤无效或包含不支持的脚本。");
            var errors = TestPilotRunner.ValidateForStorage(plan, w);
            if (errors.Count > 0) throw new ArgumentException(plan.Name + "：" + string.Join("；", errors));
        }
        if (w.Suites.Any(s => s.PlanIds.Any(id => !w.Plans.Any(plan => plan.Id == id)))) throw new ArgumentException("测试集引用不存在的计划。");
        var target = await store.ReadAsync(s => s.Projects.First(p => p.Id == s.ActiveProjectId), ct);
        foreach (var pair in previews.Where(p => p.Value.Created < DateTimeOffset.UtcNow.AddMinutes(-15))) previews.TryRemove(pair.Key, out _);
        if (previews.Count >= 16) throw new InvalidOperationException("待确认导入过多，请先应用或等待过期。");
        var id = Guid.NewGuid().ToString("N"); previews[id] = new Preview(DateTimeOffset.UtcNow, request.Mode, target.Id, Revision(target), p);
        return new { previewId = id, mode = request.Mode, name = p.Name, includesSecrets = request.Backup.IncludesSecrets,
            targetProjectId = target.Id, apiCount = w.Apis.Count, planCount = w.Plans.Count, suiteCount = w.Suites.Count,
            conflicts = request.Mode == "merge" ? new { apis = w.Apis.Where(a => target.Workspace.Apis.Any(t => t.Id == a.Id)).Select(a => a.Id),
                plans = w.Plans.Where(a => target.Workspace.Plans.Any(t => t.Id == a.Id)).Select(a => a.Id),
                environments = w.Environments.Where(a => target.Workspace.Environments.Any(t => t.Id == a.Id)).Select(a => a.Id) } : null,
            policy = "新建时生成新项目ID；合并时保留已有同ID接口、环境、计划和测试集。运行历史不导入，源码绑定需重新设置。" };
    }

    /// <summary>核对预览时的目标项目版本。新建模式重新分配项目 ID，合并模式保留同 ID 的现有条目。</summary>
    internal async Task<object> ApplyAsync(string id, CancellationToken ct)
    {
        if (!previews.TryGetValue(id, out var preview) || preview.Created < DateTimeOffset.UtcNow.AddMinutes(-15)) throw new InvalidOperationException("导入预览不存在或过期。");
        var result = await store.WriteAsync(state =>
        {
            var target = state.Projects.FirstOrDefault(p => p.Id == preview.TargetId) ?? throw new InvalidOperationException("目标项目已删除。");
            if (Revision(target) != preview.Revision) throw new InvalidOperationException("预览后目标项目已变化，请重新预览。");
            var incoming = JsonSerializer.Deserialize<TestPilotProject>(JsonSerializer.Serialize(preview.Project, Json), Json)!;
            if (preview.Mode == "new")
            {
                incoming.Id = "project_" + Guid.NewGuid().ToString("N"); incoming.Workspace.ProjectId = incoming.Id;
                incoming.CreatedAt = incoming.UpdatedAt = DateTimeOffset.UtcNow;
                state.Projects.Add(incoming); target = incoming;
            }
            else
            {
                var w = target.Workspace; var n = incoming.Workspace;
                w.Apis.AddRange(n.Apis.Where(a => !w.Apis.Any(t => t.Id == a.Id)));
                w.Environments.AddRange(n.Environments.Where(a => !w.Environments.Any(t => t.Id == a.Id)));
                w.Plans.AddRange(n.Plans.Where(a => !w.Plans.Any(t => t.Id == a.Id)));
                w.Suites.AddRange(n.Suites.Where(a => !w.Suites.Any(t => t.Id == a.Id)));
                var schemas = JsonNode.Parse(w.Schemas.GetRawText())!.AsObject();
                foreach (var property in n.Schemas.EnumerateObject()) if (!schemas.ContainsKey(property.Name)) schemas[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                w.Schemas = JsonSerializer.SerializeToElement(schemas);
                // 同名环境和模型可能来自目标项目。合并完成后重新校验，发现不兼容时整次写入失败。
                foreach (var plan in w.Plans) if (TestPilotRunner.ValidateForStorage(plan, w).Count > 0) throw new ArgumentException("合并后的计划不兼容：" + plan.Name);
            }
            target.Workspace.ApiCatalogInitialized = true; state.ActiveProjectId = target.Id;
            return new { projectId = target.Id, target.Name };
        }, ct);
        previews.TryRemove(id, out _); return result;
    }
}
