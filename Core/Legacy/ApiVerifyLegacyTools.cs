using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    // 以下保留部分旧工具的实现。当前可调用工具以 CompactTools 和 CompactToolAsync 的声明与分派为准。
    private async Task<object> ListApisAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        var keyword = arguments.TryGetProperty("keyword", out var element) ? element.GetString() : null;
        var group = arguments.TryGetProperty("group", out element) ? element.GetString() : null;
        var limit = arguments.TryGetProperty("limit", out element) && element.TryGetInt32(out var parsed) ? Math.Clamp(parsed, 1, 200) : 100;
        return await store.ReadAsync(state => state.Workspace.Apis
            .Where(api => string.IsNullOrWhiteSpace(group) || api.Group.Contains(group, StringComparison.OrdinalIgnoreCase))
            .Where(api => string.IsNullOrWhiteSpace(keyword) ||
                api.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                api.Path.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                api.Description.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                api.Notes.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .Take(limit)
            .Select(api => new { api.Id, api.Name, api.Group, api.Method, api.Path, api.Description, api.Notes, api.OperationId })
            .ToList(), cancellationToken);
    }

    private async Task<object> GeneratePlanToolAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        var request = new ApiVerifyGenerateRequest
        {
            EnvironmentId = RequiredString(arguments, "environment_id"),
            Goal = arguments.TryGetProperty("goal", out var goal) ? goal.GetString() ?? "" : "",
            TestCases = arguments.TryGetProperty("test_cases", out var cases) ? cases.GetString() ?? "" : "",
            PreferSourceCode = !arguments.TryGetProperty("prefer_source_code", out var preferSource) || preferSource.GetBoolean(),
            ApiIds = arguments.TryGetProperty("api_ids", out var ids) ? ids.Deserialize<List<string>>(JsonOptions) ?? throw new ArgumentException("api_ids 不能为 null。") : new(),
            TestCaseFiles = arguments.TryGetProperty("test_case_files", out var files) ? files.Deserialize<List<string>>(JsonOptions) ?? throw new ArgumentException("test_case_files 不能为 null。") : new()
        };
        if (arguments.TryGetProperty("use_configured_ai", out var configured) && configured.ValueKind == JsonValueKind.True)
            return await ai.GenerateAsync(request, cancellationToken);
        if (request.Goal.Length > 6000) throw new ArgumentException("需求最多允许 6000 个字符。");
        var snapshot = await store.ReadAsync(state => new { Project = state.Projects.First(p => p.Id == state.ActiveProjectId), Workspace = state.Workspace }, cancellationToken);
        var unknown = request.ApiIds.Where(id => !snapshot.Workspace.Apis.Any(api => api.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unknown.Count > 0) throw new ArgumentException("接口不存在：" + string.Join("、", unknown));
        var selected = request.ApiIds.Count == 0 ? snapshot.Workspace.Apis.ToList() : snapshot.Workspace.Apis.Where(api => request.ApiIds.Contains(api.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        if (selected.Count == 0) throw new InvalidOperationException("接口库中没有可供 AI 使用的接口。");
        if (selected.Count > 250) throw new InvalidOperationException("一次最多提供 250 个接口，请先选择相关接口。");
        var environment = snapshot.Workspace.Environments.FirstOrDefault(item => item.Id == request.EnvironmentId)
            ?? throw new InvalidOperationException("请先选择有效的执行环境。");
        var definitions = new { apis = selected, schemas = snapshot.Workspace.Schemas };
        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(definitions, JsonOptions)) > 128_000)
            throw new InvalidOperationException("所选接口定义过大，请减少接口数量后重试。");
        var context = ApiVerifyPlanContext.Read(request, snapshot.Project.SourcePath, selected, snapshot.Workspace.Schemas);
        return new {
            mode = "client_ai", completed = false, projectId = snapshot.Project.Id, revision = PlanRevision(snapshot.Workspace), selectedApiIds = selected.Select(a => a.Id).ToArray(),
            instruction = ApiVerifyPlanContext.Instructions + "\n使用当前智能体生成后调用 apiverify_create_plans，传入 project_id、revision、environment_id、api_ids（selectedApiIds）、plans 和 coverage。plans 中每条计划独立命名并填写基于项目业务确定的 category，同类计划共用分类名；parameters 每项 name/description/value(null待补)。每步包含 id、kind(api/manual)、apiId、name、scenario、instructions、allowInvalidInput、input、extract、assertions；manual 的 apiId 留空，不得省略其业务逻辑。coverage 为整批覆盖检查，每项包含 apiId、category、scenario、evidence、reason。返回上下文不代表已保存。保存后逐条独立执行。",
            input = new { goal = string.IsNullOrWhiteSpace(request.Goal) ? ApiVerifyPlanContext.DefaultGoal : request.Goal, context.Basis, context.TestCases, context.Sources, context.Summary,
                environment = new { environment.Id, environment.Name, environment.BaseUrl, variables = environment.Variables.Keys, headerNames = environment.Headers.Keys, roles = ApiVerifyRoleCredentials.Describe(environment) }, definitions }
        };
    }

    private static string PlanRevision(ApiVerifyWorkspace workspace) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { workspace.Apis, workspace.Schemas, workspace.Environments }, JsonOptions)));

    private async Task<object> CreatePlansAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        if (Encoding.UTF8.GetByteCount(arguments.GetRawText()) > 1_000_000) throw new ArgumentException("整批计划内容超过 1 MB。");
        var projectId = RequiredString(arguments, "project_id");
        var revision = RequiredString(arguments, "revision");
        var environmentId = RequiredString(arguments, "environment_id");
        var apiIds = arguments.GetProperty("api_ids").Deserialize<List<string>>(JsonOptions)
            ?? throw new ArgumentException("api_ids 不能为空。");
        if (apiIds.Count is < 1 or > 250) throw new ArgumentException("必须保留生成上下文中的接口范围，最多 250 个接口。");
        var batch = new ApiVerifyPlanBatch
        {
            ProjectId = projectId,
            Plans = arguments.GetProperty("plans").Deserialize<List<ApiVerifyPlan>>(JsonOptions) ?? throw new ArgumentException("plans 不能为 null。"),
            Coverage = arguments.GetProperty("coverage").Deserialize<List<ApiVerifyCoverage>>(JsonOptions) ?? throw new ArgumentException("coverage 不能为 null。")
        };
        return await store.WriteAsync(state =>
        {
            var workspace = state.Projects.FirstOrDefault(p => p.Id == projectId)?.Workspace
                ?? throw new InvalidOperationException("生成期间项目已被删除。");
            if (revision != PlanRevision(workspace)) throw new InvalidOperationException("生成期间接口或环境已变更，请重新生成。");
            if (!workspace.Environments.Any(e => e.Id == environmentId)) throw new ArgumentException("执行环境不存在。");
            if (apiIds.Any(id => !workspace.Apis.Any(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))) throw new ArgumentException("接口范围包含不存在的接口。");
            var selected = workspace.Apis.Where(a => apiIds.Contains(a.Id, StringComparer.OrdinalIgnoreCase)).ToList();
            ApiVerifyPlanContext.PrepareBatch(batch, selected, environmentId, "生成依据：当前项目的源码或测例；按具体场景分别保存，详见覆盖依据及未覆盖原因。");
            ApiVerifyPlanContext.SaveBatch(batch, workspace);
            return batch;
        }, cancellationToken);
    }

    private async Task<object> CreatePlanAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!arguments.TryGetProperty("plan", out var planElement)) throw new ArgumentException("缺少 plan 对象。");
        if (Encoding.UTF8.GetByteCount(planElement.GetRawText()) > MaxJsonDocumentBytes) throw new ArgumentException("计划对象过大。");
        var plan = JsonSerializer.Deserialize<ApiVerifyPlan>(planElement.GetRawText(), JsonOptions)
            ?? throw new ArgumentException("plan JSON 无效。");
        if (plan.Steps.Count > 100) throw new ArgumentException("计划步骤不能超过 100。");
        if (plan.Steps.Any(step => !string.IsNullOrWhiteSpace(step.PreScript) || !string.IsNullOrWhiteSpace(step.PostScript)))
            throw new ArgumentException("MCP 计划不接受 JavaScript 前后置脚本；请使用 input、extract 和 assertions 等结构化步骤。");
        if (string.IsNullOrWhiteSpace(plan.Id)) plan.Id = $"plan_{Guid.NewGuid():N}";
        if (string.IsNullOrWhiteSpace(plan.Source)) plan.Source = "mcp";
        plan.CreatedAt = DateTimeOffset.UtcNow;
        plan.UpdatedAt = plan.CreatedAt;

        var outcome = await store.WriteAsync(state =>
        {
            var projectId = arguments.TryGetProperty("project_id", out var projectElement) ? projectElement.GetString() : null;
            var revision = arguments.TryGetProperty("revision", out var revisionElement) ? revisionElement.GetString() : null;
            if ((projectId is null) != (revision is null)) throw new ArgumentException("project_id 和 revision 必须同时提供。");
            var workspace = projectId is null ? state.Workspace : state.Projects.FirstOrDefault(p => p.Id == projectId)?.Workspace
                ?? throw new InvalidOperationException("生成期间项目已被删除。");
            if (revision is not null && revision != PlanRevision(workspace)) throw new InvalidOperationException("生成期间接口或环境已变更，请重新生成。");
            if (revision is not null)
            {
                if (plan.Coverage.Count == 0) throw new InvalidDataException("生成的测试集必须提供覆盖清单及未覆盖原因。");
                ApiVerifyPlanContext.ValidateCoverage(plan, workspace.Apis.Where(api => plan.Coverage.Any(c => c.ApiId.Equals(api.Id, StringComparison.OrdinalIgnoreCase))).ToList());
            }
            if (workspace.Plans.Any(item => item.Id == plan.Id))
                throw new InvalidOperationException("此计划 ID 已存在，请省略 ID 以自动生成。");
            var errors = ApiVerifyRunner.ValidateForStorage(plan, workspace);
            if (errors.Count > 0) return (Saved: false, Errors: errors);
            ApiVerifyPlanSnapshot.Ensure(plan, workspace);
            workspace.Plans.Insert(0, plan);
            return (Saved: true, Errors: errors);
        }, cancellationToken);
        if (!outcome.Saved) throw new InvalidOperationException("执行计划校验失败：" + string.Join("；", outcome.Errors));
        return plan;
    }

    private Task<ApiVerifyRun> ExecutePlanToolAsync(string planId, CancellationToken cancellationToken) => runner.RunAsync(planId, cancellationToken);

    private async Task<object> ScanCurrentApiForMcpAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        var active = await store.ReadAsync(state => state.Projects.First(p => p.Id == state.ActiveProjectId), cancellationToken);
        var requested = arguments.TryGetProperty("source_path", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var sourcePath = string.IsNullOrWhiteSpace(requested) ? active.SourcePath : Path.GetFullPath(requested);
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new InvalidOperationException("当前项目未绑定源码目录。请提供 source_path 或先绑定源码项目；不会自动导入默认文档。");
        var scans = HttpContext.RequestServices.GetRequiredService<ApiVerifyScans>();
        var preview = await scans.PrepareAsync(sourcePath, cancellationToken);
        if (arguments.TryGetProperty("preview_only", out var only) && only.ValueKind == JsonValueKind.True) return preview;
        var previewId = JsonSerializer.SerializeToElement(preview).GetProperty("previewId").GetString()!;
        return await scans.ApplyAsync(previewId, cancellationToken);
    }
}
