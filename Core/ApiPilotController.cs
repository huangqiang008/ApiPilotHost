using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiPilot;

/// <summary>
/// 仅限本机访问的 API 管理、AI 执行计划和本机 MCP 服务。
/// </summary>
[ApiController]
[Route("api/apipilot")]
[ApiPilotLocalOnly]
public sealed class ApiPilotController : ControllerBase
{
    private const int MaxJsonDocumentBytes = 2_000_000;
    private readonly ApiPilotStore store;
    private readonly ApiPilotRunner runner;
    private readonly ApiPilotAiService ai;
    private readonly ILogger<ApiPilotController> logger;

    /// <summary>
    /// 构建 API 工作台控制器。
    /// </summary>
    public ApiPilotController(
        ApiPilotStore store,
        ApiPilotRunner runner,
        ApiPilotAiService ai,
        ILogger<ApiPilotController> logger)
    {
        this.store = store;
        this.runner = runner;
        this.ai = ai;
        this.logger = logger;
    }

    /// <summary>
    /// 获取工作区中的接口、环境、执行计划和脱敏后的执行历史。
    /// </summary>
    [HttpGet("workspace")]
    public async Task<ActionResult<ApiPilotWorkspace>> GetWorkspace(CancellationToken cancellationToken)
    {
        var workspace = await store.ReadAsync(state => state.Workspace, cancellationToken);
        workspace.Runs = workspace.Runs.Take(50).ToList();
        return Ok(workspace);
    }

    /// <summary>列出本机项目及其接口数量。</summary>
    [HttpGet("projects")]
    public Task<List<ApiPilotProjectSummary>> GetProjects(CancellationToken cancellationToken) =>
        store.ReadAsync(state => state.Projects.Select(project => new ApiPilotProjectSummary
        {
            Id = project.Id,
            Name = project.Name,
            ApiCount = project.Workspace.Apis.Count,
            PlanCount = project.Workspace.Plans.Count,
            Active = project.Id == state.ActiveProjectId
        }).ToList(), cancellationToken);

    /// <summary>新建独立 API 项目并切换到该项目。</summary>
    [HttpPost("projects")]
    public async Task<IActionResult> CreateProject([FromBody] ApiPilotCreateProjectRequest request, CancellationToken cancellationToken)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length is < 1 or > 100) return BadRequest(new { error = "项目名称必须为 1 到 100 个字符。" });
        string? sourcePath = null;
        if (!string.IsNullOrWhiteSpace(request.SourcePath))
        {
            var requestedPath = Path.GetFullPath(request.SourcePath.Trim());
            sourcePath = ResolveSourceRoot(requestedPath);
            if (sourcePath is null)
                return BadRequest(new { error = $"无法从“{requestedPath}”定位源码项目。请提供包含 .csproj 文件的目录，或其下级目录。" });
        }
        var project = await store.WriteAsync(state =>
        {
            var id = "project_" + Guid.NewGuid().ToString("N");
            var created = new ApiPilotProject
            {
                Id = id,
                Name = name,
                SourcePath = sourcePath,
                Workspace = new ApiPilotWorkspace
                {
                    ProjectId = id,
                    ApiCatalogInitialized = true,
                    Environments = new List<ApiPilotEnvironment>
                    {
                        new() { Id = "local", Name = "本机开发", BaseUrl = "http://localhost:8001" }
                    }
                }
            };
            state.Projects.Add(created);
            state.ActiveProjectId = id;
            return created;
        }, cancellationToken);
        return Ok(new { project.Id, project.Name, project.Workspace });
    }

    /// <summary>切换当前项目，后续接口、计划和 MCP 操作均限定在该项目中。</summary>
    [HttpPut("projects/{id}/activate")]
    public async Task<IActionResult> ActivateProject(string id, CancellationToken cancellationToken)
    {
        var exists = await store.WriteAsync(state =>
        {
            if (!state.Projects.Any(project => project.Id == id)) return false;
            state.ActiveProjectId = id;
            return true;
        }, cancellationToken);
        return exists ? NoContent() : NotFound();
    }

    /// <summary>清空指定项目的接口目录及模型，保留已保存计划的接口快照。</summary>
    [HttpDelete("projects/{id}/apis")]
    public async Task<IActionResult> ClearProjectApis(string id, CancellationToken cancellationToken)
    {
        var result = await store.WriteAsync(state =>
        {
            var project = state.Projects.FirstOrDefault(candidate => candidate.Id == id);
            if (project is null) return (Found: false, Removed: 0);
            var workspace = project.Workspace;
            foreach (var plan in workspace.Plans) ApiPilotPlanSnapshot.Ensure(plan, workspace);
            var removed = workspace.Apis.Count;
            workspace.Apis.Clear();
            workspace.Schemas = JsonSerializer.SerializeToElement(new { });
            workspace.ApiCatalogInitialized = true;
            project.UpdatedAt = workspace.UpdatedAt = DateTimeOffset.UtcNow;
            return (Found: true, Removed: removed);
        }, cancellationToken);
        return result.Found ? Ok(new { removed = result.Removed }) : NotFound();
    }

    /// <summary>
    /// 从 OpenAPI 文件扫描并更新接口。
    /// </summary>
    [HttpPost("apis/scan")]
    [RequestSizeLimit(MaxJsonDocumentBytes)]
    public async Task<IActionResult> ScanCurrentApi(CancellationToken cancellationToken)
    {
        try
        {
            var source = HttpContext.RequestServices.GetRequiredService<IApiPilotOpenApiSource>();
            using var document = await source.LoadAsync(cancellationToken);
            var result = await store.WriteAsync(state => ApiPilotOpenApiImporter.Import(state.Workspace, document.RootElement), cancellationToken);
            return Ok(new { added = result.Added, updated = result.Updated, total = result.Added + result.Updated });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "ApiPilot OpenAPI scan failed");
            return Problem(title: "扫描 OpenAPI 失败", detail: exception.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// 导入用户提供的 OpenAPI 3 JSON，便于扫描分离部署或其他服务。
    /// </summary>
    [HttpPost("apis/import")]
    [RequestSizeLimit(MaxJsonDocumentBytes)]
    public async Task<IActionResult> ImportOpenApi([FromBody] JsonElement document, CancellationToken cancellationToken)
    {
        try
        {
            var result = await store.WriteAsync(state => ApiPilotOpenApiImporter.Import(state.Workspace, document), cancellationToken);
            return Ok(new { added = result.Added, updated = result.Updated, total = result.Added + result.Updated });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "ApiPilot OpenAPI import failed");
            return Problem(title: "导入 OpenAPI 失败", detail: exception.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// 更新用户维护的 API 描述与检索标签。
    /// </summary>
    [HttpPatch("apis/notes")]
    public async Task<IActionResult> UpdateApiNotes([FromQuery] string id, [FromBody] ApiPilotApiNotesRequest request, CancellationToken cancellationToken)
    {
        if (request.Notes?.Length > 4000 || request.Tags is null || request.Tags.Any(tag => tag is null || tag.Length > 64))
            return BadRequest(new { error = "API 备注最多 4000 字符，每个标签最多 64 字符。" });

        var changed = await store.WriteAsync(state =>
        {
            var api = state.Workspace.Apis.FirstOrDefault(candidate => candidate.Id == id);
            if (api is null) return false;
            api.Notes = request.Notes ?? "";
            api.Tags = request.Tags.Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList();
            return true;
        }, cancellationToken);
        return changed ? NoContent() : NotFound();
    }

    /// <summary>
    /// 使用所选环境直接调用一个已导入接口，不接受调用者提供 URL。
    /// </summary>
    [HttpPost("apis/try")]
    [RequestSizeLimit(300_000)]
    public async Task<IActionResult> TryApi([FromQuery] string id, [FromBody] ApiPilotTryRequest request, CancellationToken cancellationToken)
    {
        try { return Ok(await runner.TryApiAsync(id, request.EnvironmentId, request.Input, cancellationToken)); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException exception) { return BadRequest(new { error = exception.Message }); }
    }

    /// <summary>
    /// 创建或更新一个测试环境。
    /// </summary>
    [HttpPut("environments/{id}")]
    public async Task<IActionResult> UpsertEnvironment(string id, [FromBody] ApiPilotEnvironment request, CancellationToken cancellationToken)
    {
        if (!SafeIdPattern(id) || !Uri.TryCreate(request.BaseUrl, UriKind.Absolute, out var baseUrl) ||
            (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(baseUrl.UserInfo) ||
            !string.IsNullOrEmpty(baseUrl.Fragment))
            return BadRequest(new { error = "环境 ID 或 HTTP(S) 基础地址无效。" });
        if (request.Headers.Count > 80 || request.Variables.Count > 200 ||
            request.Headers.Any(pair => pair.Key.Length > 128 || pair.Value.Length > 8000) ||
            request.Variables.Any(pair => pair.Key.Length > 128 || pair.Value.Length > 8000))
            return BadRequest(new { error = "环境头或变量的数量、名称或值超出限制。" });

        request.Id = id;
        request.Name = (request.Name ?? "").Trim();
        request.BaseUrl = baseUrl.AbsoluteUri.TrimEnd('/');
        request.Headers = new Dictionary<string, string>(request.Headers, StringComparer.OrdinalIgnoreCase);
        request.Variables = new Dictionary<string, string>(request.Variables, StringComparer.OrdinalIgnoreCase);

        await store.WriteAsync(state =>
        {
            var index = state.Workspace.Environments.FindIndex(item => item.Id == id);
            if (index < 0) state.Workspace.Environments.Add(request);
            else state.Workspace.Environments[index] = request;
            return true;
        }, cancellationToken);
        return Ok(request);
    }

    /// <summary>
    /// 更新用户自写的执行计划。
    /// </summary>
    [HttpPut("plans/{id}")]
    [RequestSizeLimit(300_000)]
    public async Task<IActionResult> SavePlan(string id, [FromBody] ApiPilotPlan plan, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 100 || plan.Steps.Count > 100)
            return BadRequest(new { error = "计划 ID 或步骤数量无效。" });
        plan.Id = id;
        plan.Source = string.Equals(plan.Source, "ai", StringComparison.OrdinalIgnoreCase) ? "ai" : "manual";
        plan.Name = (plan.Name ?? "").Trim();
        plan.Description ??= "";
        if (plan.Name.Length > 120 || plan.Description.Length > 4000)
            return BadRequest(new { error = "计划名称或说明过长。" });

        var result = await store.WriteAsync(state =>
        {
            if (plan.Steps.Any(step => !string.IsNullOrWhiteSpace(step.PreScript) || !string.IsNullOrWhiteSpace(step.PostScript)))
                return (Saved: false, Errors: new List<string> { "此计划含 JavaScript 脚本。为避免任意代码在本机执行，请使用结构化 input、Extract 和 Assertions 编排；MCP 导入脚本不会运行。" });
            var existing = state.Workspace.Plans.FirstOrDefault(item => item.Id == id);
            if (existing is not null) ApiPilotPlanSnapshot.Inherit(plan, existing);
            if (existing is not null) plan.CreatedAt = existing.CreatedAt;
            plan.UpdatedAt = DateTimeOffset.UtcNow;
            plan.CreatedAt = existing?.CreatedAt ?? plan.UpdatedAt;
            var errors = ApiPilotRunner.ValidateForStorage(plan, state.Workspace);
            if (errors.Count > 0) return (Saved: false, Errors: errors);
            ApiPilotPlanSnapshot.Ensure(plan, state.Workspace);
            if (existing is null) state.Workspace.Plans.Insert(0, plan);
            else state.Workspace.Plans[state.Workspace.Plans.IndexOf(existing)] = plan;
            return (Saved: true, Errors: errors);
        }, cancellationToken);
        return result.Saved ? Ok(plan) : BadRequest(new { errors = result.Errors });
    }

    /// <summary>
    /// 删除一个用户明确选中的计划。
    /// </summary>
    [HttpDelete("plans/{id}")]
    public async Task<IActionResult> DeletePlan(string id, CancellationToken cancellationToken)
    {
        var removed = await store.WriteAsync(state => state.Workspace.Plans.RemoveAll(plan => plan.Id == id) > 0, cancellationToken);
        return removed ? NoContent() : NotFound();
    }

    /// <summary>
    /// 让 AI 依据已导入 API 编写业务执行计划，并在保存前进行结构校验。
    /// </summary>
    [HttpPost("ai/generate-plan")]
    public async Task<IActionResult> GeneratePlan([FromBody] ApiPilotGenerateRequest request, CancellationToken cancellationToken)
    {
        try { return Ok(await ai.GenerateAsync(request, cancellationToken)); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "ApiPilot AI plan generation failed");
            return Problem(title: "AI 生成计划失败", detail: exception.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>
    /// 验证一个计划。执行能力保持关闭，直到用户单独点击运行或 MCP 显式调用 execute_plan。
    /// </summary>
    [HttpPost("plans/{id}/validate")]
    public async Task<IActionResult> ValidatePlan(string id, CancellationToken cancellationToken)
    {
        var plan = await store.ReadAsync(state => state.Workspace.Plans.FirstOrDefault(candidate => candidate.Id == id), cancellationToken);
        if (plan is null) return NotFound();
        var errors = await runner.ValidateAsync(plan, cancellationToken);
        return Ok(new { valid = errors.Count == 0, errors });
    }

    /// <summary>
    /// 按保存的接口定义与环境实际执行用户选中的计划。
    /// </summary>
    [HttpPost("plans/{id}/execute")]
    public async Task<IActionResult> ExecutePlan(string id, CancellationToken cancellationToken)
    {
        try { return Ok(await runner.RunAsync(id, cancellationToken)); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException exception) { return BadRequest(new { error = exception.Message }); }
    }

    /// <summary>
    /// 查询最近的脱敏执行结果。
    /// </summary>
    [HttpGet("runs/{id}")]
    public async Task<IActionResult> GetRun(string id, CancellationToken cancellationToken)
    {
        var run = await store.ReadAsync(state => state.Workspace.Runs.FirstOrDefault(candidate => candidate.Id == id), cancellationToken);
        return run is null ? NotFound() : Ok(run);
    }

    /// <summary>
    /// 查询 AI 服务状态，但不回显 API 密钥。
    /// </summary>
    [HttpGet("ai/config")]
    public Task<ApiPilotAiConfigurationStatus> GetAiConfiguration(CancellationToken cancellationToken) =>
        ai.GetConfigurationAsync(cancellationToken);

    /// <summary>
    /// 保存由用户指定的 AI 服务及密钥。
    /// </summary>
    [HttpPut("ai/config")]
    public async Task<IActionResult> SaveAiConfiguration([FromBody] ApiPilotAiConfigurationRequest request, CancellationToken cancellationToken)
    {
        try { return Ok(await ai.SaveConfigurationAsync(request, cancellationToken)); }
        catch (ArgumentException exception) { return BadRequest(new { error = exception.Message }); }
    }

    /// <summary>
    /// 读取 MCP 启用状态但不回显认证 token。
    /// </summary>
    [HttpGet("mcp/config")]
    public async Task<IActionResult> GetMcpConfiguration(CancellationToken cancellationToken)
    {
        var value = await store.ReadAsync(state => new { state.McpEnabled, HasToken = state.McpToken.Length > 0 }, cancellationToken);
        return Ok(new { enabled = value.McpEnabled, hasToken = value.HasToken, endpoint = Url.Content("~/api/apipilot/mcp") });
    }

    /// <summary>
    /// 启用本机 MCP 工具端点或轮换访问 token。新 token 只在此次响应中明文返回。
    /// </summary>
    [HttpPut("mcp/config")]
    public async Task<IActionResult> UpdateMcpConfiguration([FromBody] ApiPilotMcpConfigurationRequest request, CancellationToken cancellationToken)
    {
        var candidate = await store.WriteAsync(state =>
        {
            var created = request.Enabled && (request.RotateToken || string.IsNullOrWhiteSpace(state.McpToken));
            if (created) state.McpToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            state.McpEnabled = request.Enabled;
            return new { state.McpEnabled, HasToken = state.McpToken.Length > 0, Token = created ? state.McpToken : null };
        }, cancellationToken);
        var baseUrl = GetLoopbackBaseUrl(request.BaseUrl);
        var config = candidate.McpEnabled && candidate.Token is not null && baseUrl is not null
            ? CreateStdioConfiguration(baseUrl, candidate.Token!)
            : null;
        return Ok(new
        {
            enabled = candidate.McpEnabled,
            hasToken = candidate.HasToken,
            tokenIssued = candidate.Token is not null,
            configuration = config,
            message = candidate.McpEnabled && config is null ? "请提供当前监听地址的 loopback HTTP(S) baseUrl，以生成 MCP 客户端配置。" : null
        });
    }

    /// <summary>
    /// 处理标准 MCP JSON-RPC initialize、tools/list 和 tools/call 消息。
    /// </summary>
    [HttpPost("mcp")]
    [RequestSizeLimit(MaxJsonDocumentBytes)]
    public async Task<IActionResult> Mcp([FromBody] JsonElement request, CancellationToken cancellationToken)
    {
        if (HttpContext.Connection.RemoteIpAddress is not { } remoteAddress || !IPAddress.IsLoopback(remoteAddress)) return Unauthorized();

        var state = await store.ReadAsync(current => new { current.McpEnabled, current.McpToken }, cancellationToken);
        var providedToken = Request.Headers.Authorization.ToString();
        if (!state.McpEnabled || !providedToken.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            !ConstantEquals(state.McpToken, providedToken[7..].Trim()))
            return Unauthorized();

        if (request.ValueKind != JsonValueKind.Object) return JsonRpcError(null, -32600, "JSON-RPC 请求必须是对象。");
        var id = request.TryGetProperty("id", out var idValue) ? idValue.Clone() : (JsonElement?)null;
        var method = request.TryGetProperty("method", out var methodValue) ? methodValue.GetString() : null;
        var parameters = request.TryGetProperty("params", out var paramsValue) && paramsValue.ValueKind == JsonValueKind.Object
            ? paramsValue
            : default;

        try
        {
            return method switch
            {
                "initialize" => JsonRpcOk(id, new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new { tools = new { listChanged = false } },
                    serverInfo = new { name = "apipilot-local", version = "1.0.0" },
                    instructions = "本机 API 工作台 MCP。访问受当前 OpenAPI API 库和用户批准的环境限制。先检查并编辑执行计划，再显式调用 apipilot_execute_plan 执行。"
                }),
                "notifications/initialized" => McpAccepted(),
                "ping" => JsonRpcOk(id, new { }),
                "tools/list" => JsonRpcOk(id, new { tools = GetMcpTools() }),
                "tools/call" => await CallToolAsync(id, parameters, cancellationToken),
                _ => JsonRpcError(id, -32601, $"未知 JSON-RPC method：{method}")
            };
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "ApiPilot MCP method {Method} failed", method);
            if (method == "tools/call")
                return JsonRpcOk(id, new { isError = true, content = new[] { new { type = "text", text = exception.Message } } });
            return JsonRpcError(id, -32603, "MCP 请求处理失败。");
        }
    }

    private async Task<IActionResult> CallToolAsync(JsonElement? id, JsonElement parameters, CancellationToken cancellationToken)
    {
        var name = parameters.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
        var arguments = parameters.TryGetProperty("arguments", out var argumentElement) && argumentElement.ValueKind == JsonValueKind.Object
            ? argumentElement
            : JsonSerializer.SerializeToElement(new { });
        object? result = name switch
        {
            "apipilot_list_apis" => await ListApisAsync(arguments, cancellationToken),
            "apipilot_get_api_detail" => await GetApiDetailAsync(RequiredString(arguments, "api_id"), cancellationToken),
            "apipilot_list_environments" => await store.ReadAsync(state => state.Workspace.Environments.Select(environment =>
                new { environment.Id, environment.Name, environment.BaseUrl, variableNames = environment.Variables.Keys }).ToList(), cancellationToken),
            "apipilot_list_plans" => await store.ReadAsync(state => state.Workspace.Plans.Select(plan =>
                new { plan.Id, plan.Name, plan.Description, plan.EnvironmentId, stepCount = plan.Steps.Count, plan.UpdatedAt }).ToList(), cancellationToken),
            "apipilot_get_plan" => await GetPlanAsync(RequiredString(arguments, "plan_id"), cancellationToken),
            "apipilot_create_plan" => await CreatePlanAsync(arguments, cancellationToken),
            "apipilot_validate_plan" => await ValidatePlanToolAsync(RequiredString(arguments, "plan_id"), cancellationToken),
            "apipilot_execute_plan" => await ExecutePlanToolAsync(RequiredString(arguments, "plan_id"), cancellationToken),
            "apipilot_get_run_result" => await GetRunToolAsync(RequiredString(arguments, "run_id"), cancellationToken),
            "apipilot_scan_current_openapi" => await ScanCurrentApiForMcpAsync(cancellationToken),
            _ => throw new ArgumentException($"未知 MCP 工具：{name}")
        };
        return JsonRpcOk(id, new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(result, JsonOptions) } }, structuredContent = result, isError = false });
    }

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

    private Task<ApiPilotOperation?> GetApiDetailAsync(string id, CancellationToken cancellationToken) =>
        store.ReadAsync(state => state.Workspace.Apis.FirstOrDefault(api => api.Id == id), cancellationToken);

    private Task<ApiPilotPlan?> GetPlanAsync(string id, CancellationToken cancellationToken) =>
        store.ReadAsync(state => state.Workspace.Plans.FirstOrDefault(plan => plan.Id == id), cancellationToken);

    private async Task<object> CreatePlanAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!arguments.TryGetProperty("plan", out var planElement)) throw new ArgumentException("缺少 plan 对象。");
        if (Encoding.UTF8.GetByteCount(planElement.GetRawText()) > 300_000) throw new ArgumentException("计划对象过大。");
        var plan = JsonSerializer.Deserialize<ApiPilotPlan>(planElement.GetRawText(), JsonOptions)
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
            if (state.Workspace.Plans.Any(item => item.Id == plan.Id))
                throw new InvalidOperationException("此计划 ID 已存在，请省略 ID 以自动生成。");
            var errors = ApiPilotRunner.ValidateForStorage(plan, state.Workspace);
            if (errors.Count > 0) return (Saved: false, Errors: errors);
            ApiPilotPlanSnapshot.Ensure(plan, state.Workspace);
            state.Workspace.Plans.Insert(0, plan);
            return (Saved: true, Errors: errors);
        }, cancellationToken);
        if (!outcome.Saved) throw new InvalidOperationException("执行计划校验失败：" + string.Join("；", outcome.Errors));
        return plan;
    }

    private async Task<object> ValidatePlanToolAsync(string planId, CancellationToken cancellationToken)
    {
        var plan = await GetPlanAsync(planId, cancellationToken) ?? throw new KeyNotFoundException("计划不存在。");
        var errors = await runner.ValidateAsync(plan, cancellationToken);
        return new { valid = errors.Count == 0, errors };
    }

    private Task<ApiPilotRun> ExecutePlanToolAsync(string planId, CancellationToken cancellationToken) => runner.RunAsync(planId, cancellationToken);

    private async Task<ApiPilotRun> GetRunToolAsync(string runId, CancellationToken cancellationToken) =>
        await store.ReadAsync(state => state.Workspace.Runs.FirstOrDefault(run => run.Id == runId), cancellationToken)
        ?? throw new KeyNotFoundException("执行记录不存在或已清理。");

    private async Task<object> ScanCurrentApiForMcpAsync(CancellationToken cancellationToken)
    {
        var project = await store.ReadAsync(state => state.Projects.First(p => p.Id == state.ActiveProjectId), cancellationToken);
        using var document = string.IsNullOrWhiteSpace(project.SourcePath)
            ? await HttpContext.RequestServices.GetRequiredService<IApiPilotOpenApiSource>().LoadAsync(cancellationToken)
            : await ScanSourceAsync(project.SourcePath, cancellationToken);
        var result = await store.WriteAsync(state =>
        {
            var target = state.Projects.FirstOrDefault(p => p.Id == project.Id) ?? throw new InvalidOperationException("项目已不存在。");
            return ApiPilotOpenApiImporter.Import(target.Workspace, document.RootElement);
        }, cancellationToken);
        return new { added = result.Added, updated = result.Updated };
    }

    private static async Task<JsonDocument> ScanSourceAsync(string sourcePath, CancellationToken cancellationToken)
    {
        var exporter = FindExporterProject(sourcePath);
        if (!System.IO.File.Exists(exporter)) throw new InvalidOperationException("找不到工作台项目扫描器：" + exporter);
        var targetProject = Directory.EnumerateFiles(sourcePath, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                           !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path.Contains("ApiPilot.Export", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .FirstOrDefault() ?? throw new InvalidOperationException("源码目录中未找到 .csproj 项目。");
        var build = new ProcessStartInfo("dotnet") { WorkingDirectory = Path.GetDirectoryName(targetProject)!, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var argument in new[] { "build", targetProject, "--no-restore", "-v:quiet" }) build.ArgumentList.Add(argument);
        using (var process = Process.Start(build) ?? throw new InvalidOperationException("无法启动源码项目构建。"))
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync(cancellationToken);
            var outputText = await stdout;
            var errorText = await stderr;
            if (process.ExitCode != 0) throw new InvalidOperationException("源码项目构建失败：" + outputText + " " + errorText);
        }
        var output = Path.Combine(Path.GetTempPath(), "apipilot-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = sourcePath, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
            foreach (var argument in new[] { "run", "--project", exporter, "--", output, sourcePath, targetProject }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动项目扫描器。");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(cancellationToken); }
            catch { if (!process.HasExited) process.Kill(true); throw; }
            var outputText = await stdout;
            var errorText = await stderr;
            if (process.ExitCode != 0) throw new InvalidOperationException("项目扫描失败：" + outputText + " " + errorText);
            await using var stream = System.IO.File.OpenRead(output);
            return await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 64 }, cancellationToken);
        }
        finally { if (System.IO.File.Exists(output)) System.IO.File.Delete(output); }
    }

    private static string? ResolveSourceRoot(string requestedPath)
    {
        if (!Directory.Exists(requestedPath)) return null;
        for (var directory = new DirectoryInfo(requestedPath); directory is not null; directory = directory.Parent)
        {
            if (Directory.EnumerateFiles(directory.FullName, "*.csproj", SearchOption.AllDirectories)
                .Any(path => !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                             !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) return directory.FullName;
        }
        return null;
    }

    private static string FindExporterProject(string sourcePath)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, sourcePath })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, "tools", "ApiPilot.Export", "ApiPilot.Export.csproj");
                if (System.IO.File.Exists(candidate)) return candidate;
            }
        }
        return Path.Combine(sourcePath, "tools", "ApiPilot.Export", "ApiPilot.Export.csproj");
    }

    private static string RequiredString(JsonElement arguments, string name)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"必须提供 {name}。");
        var result = value.GetString() ?? "";
        if (result.Length is < 1 or > 160) throw new ArgumentException($"{name} 长度无效。");
        return result;
    }

    private IActionResult JsonRpcOk(JsonElement? id, object result) =>
        new JsonResult(new { jsonrpc = "2.0", id = id is null ? null : JsonNode.Parse(id.Value.GetRawText()), result });

    private IActionResult JsonRpcError(JsonElement? id, int code, string message) =>
        new JsonResult(new { jsonrpc = "2.0", id = id is null ? null : JsonNode.Parse(id.Value.GetRawText()), error = new { code, message } });

    private IActionResult McpAccepted() => StatusCode(StatusCodes.Status202Accepted);

    private static bool ConstantEquals(string stored, string supplied)
    {
        var left = Encoding.UTF8.GetBytes(stored);
        var right = Encoding.UTF8.GetBytes(supplied);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static string? GetLoopbackBaseUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment)) return null;
        if (!uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
            (!IPAddress.TryParse(uri.Host, out var ipAddress) || !IPAddress.IsLoopback(ipAddress))) return null;
        return uri.AbsoluteUri.TrimEnd('/');
    }

    private object CreateStdioConfiguration(string baseUrl, string token)
    {
        var executable = Environment.ProcessPath ?? "dotnet";
        var assembly = System.Reflection.Assembly.GetEntryAssembly()?.Location ?? "";
        var args = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? new[] { assembly, "--mcp-stdio" }
            : new[] { "--mcp-stdio" };
        var stdio = new { command = executable, args, env = new { API_PILOT_MCP_URL = baseUrl, API_PILOT_MCP_TOKEN = token } };
        var cursor = JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object> { ["apipilot-local"] = stdio } }, JsonOptions);
        var codex = $"[mcp_servers.apipilot-local]\ncommand = {JsonSerializer.Serialize(executable)}\nargs = {JsonSerializer.Serialize(args)}\n\n[mcp_servers.apipilot-local.env]\nAPI_PILOT_MCP_URL = {JsonSerializer.Serialize(baseUrl + "/api/apipilot/mcp")}\nAPI_PILOT_MCP_TOKEN = {JsonSerializer.Serialize(token)}\n";
        var cursorWithEndpoint = JsonNode.Parse(cursor);
        if (cursorWithEndpoint is JsonObject root && root["mcpServers"]?["apipilot-local"] is JsonObject config)
        {
            config["env"] = new JsonObject
            {
                ["API_PILOT_MCP_URL"] = baseUrl + "/api/apipilot/mcp",
                ["API_PILOT_MCP_TOKEN"] = token
            };
            cursor = cursorWithEndpoint.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        return new { cursor, claude = cursor, codex };
    }

    private static readonly Regex SafeId = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 48
    };

    private static bool SafeIdPattern(string value) => SafeId.IsMatch(value);

    private static IReadOnlyList<object> GetMcpTools() =>
    new object[]
    {
        Tool("apipilot_scan_current_openapi", "通过 MCP 扫描当前项目控制器，将接口按控制器源码目录分组并增量更新接口库；未绑定源码时读取现有 OpenAPI。不会调用 AI。", new { type = "object", properties = new { }, additionalProperties = false }, Array.Empty<string>()),
        Tool("apipilot_list_apis", "搜索已扫描的接口，可按关键词和分组过滤。", new { type = "object", properties = new { keyword = new { type = "string" }, group = new { type = "string" }, limit = new { type = "integer", minimum = 1, maximum = 200 } }, additionalProperties = false }, Array.Empty<string>()),
        Tool("apipilot_get_api_detail", "读取接口参数、请求 schema、响应定义和用户备注。", new { type = "object", properties = new { api_id = new { type = "string" } }, required = new[] { "api_id" }, additionalProperties = false }, new[] { "api_id" }),
        Tool("apipilot_list_environments", "读取本地环境名称和可用变量名；不会返回变量值。", new { type = "object", properties = new { }, additionalProperties = false }, Array.Empty<string>()),
        Tool("apipilot_list_plans", "读取计划概要，不执行计划。", new { type = "object", properties = new { }, additionalProperties = false }, Array.Empty<string>()),
        Tool("apipilot_get_plan", "读取完整的计划步骤、变量提取和断言。", new { type = "object", properties = new { plan_id = new { type = "string" } }, required = new[] { "plan_id" }, additionalProperties = false }, new[] { "plan_id" }),
        Tool("apipilot_create_plan", "创建或保存一个已引用接口库 API ID、环境及前序变量的顺序执行计划；创建后不会自动执行。", new { type = "object", properties = new { plan = new { type = "object", properties = new { id = new { type = "string" }, name = new { type = "string" }, description = new { type = "string" }, environmentId = new { type = "string" }, source = new { type = "string" }, steps = new { type = "array", maxItems = 100, items = new { type = "object" } } }, required = new[] { "name", "environmentId", "steps" } } }, required = new[] { "plan" }, additionalProperties = false }, new[] { "plan" }),
        Tool("apipilot_validate_plan", "检查计划引用的接口、环境、必填参数、请求体 schema 和变量顺序。", new { type = "object", properties = new { plan_id = new { type = "string" } }, required = new[] { "plan_id" }, additionalProperties = false }, new[] { "plan_id" }),
        Tool("apipilot_execute_plan", "按计划显式执行实际接口请求；只执行已经保存并校验的计划，用户/MCP 必须明确要求执行。", new { type = "object", properties = new { plan_id = new { type = "string" } }, required = new[] { "plan_id" }, additionalProperties = false }, new[] { "plan_id" }),
        Tool("apipilot_get_run_result", "查询脱敏的逐步执行结果和断言。", new { type = "object", properties = new { run_id = new { type = "string" } }, required = new[] { "run_id" }, additionalProperties = false }, new[] { "run_id" })
    };

    private static object Tool(string name, string description, object inputSchema, string[] required) =>
        new { name, description, inputSchema };
}

/// <summary>
/// 限制 API 工作台 UI 与 MCP 端点只能由本机进程访问。
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ApiPilotLocalOnlyAttribute : Attribute, Microsoft.AspNetCore.Mvc.Filters.IAsyncActionFilter
{
    /// <inheritdoc />
    public async Task OnActionExecutionAsync(
        Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context,
        Microsoft.AspNetCore.Mvc.Filters.ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        if (http.Connection.RemoteIpAddress is not { } remoteAddress || !IPAddress.IsLoopback(remoteAddress))
        {
            context.Result = new ObjectResult(new { error = "API 工作台仅接受本机连接。" }) { StatusCode = StatusCodes.Status403Forbidden };
            return;
        }

        var origin = http.Request.Headers.Origin.ToString();
        if (!string.IsNullOrEmpty(origin))
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var parsedOrigin) ||
                (parsedOrigin.Scheme != Uri.UriSchemeHttp && parsedOrigin.Scheme != Uri.UriSchemeHttps) ||
                !parsedOrigin.Host.Equals(http.Request.Host.Host, StringComparison.OrdinalIgnoreCase) ||
                parsedOrigin.Port != http.Request.Host.Port ||
                !parsedOrigin.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
                (!IPAddress.TryParse(parsedOrigin.Host, out var ipAddress) || !IPAddress.IsLoopback(ipAddress)))
            {
                context.Result = new ObjectResult(new { error = "请求来源不符合本机 API 工作台访问策略。" }) { StatusCode = StatusCodes.Status403Forbidden };
                return;
            }
        }

        await next();
    }
}

/// <summary>
/// 环境配置的密钥不在普通 HTTP GET 响应中返回。
/// </summary>
public sealed class ApiPilotApiNotesRequest
{
    /// <summary>业务备注。</summary>
    public string Notes { get; set; } = "";
    /// <summary>标签。</summary>
    public List<string> Tags { get; set; } = new List<string>();
}

/// <summary>
/// MCP 本地 Server 的启用设置。
/// </summary>
public sealed class ApiPilotMcpConfigurationRequest
{
    /// <summary>是否启用。</summary>
    public bool Enabled { get; set; }
    /// <summary>是否签发新访问密钥并立即撤销旧密钥。</summary>
    public bool RotateToken { get; set; }
    /// <summary>客户端可达的 loopback HTTP base URL。</summary>
    public string? BaseUrl { get; set; }
}

/// <summary>
/// MCP Server 的独立 stdio 传输桥接；stdio 输出只包含 JSON-RPC 行。
/// </summary>
public static class ApiPilotMcpStdio
{
    private const int MaxLineBytes = 2_000_000;

    /// <summary>
    /// 将客户端 stdin/stdout 上的 JSON-RPC 消息转发到一个已启用并通过 token 认证的 loopback MCP endpoint。
    /// </summary>
    public static async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var endpoint = Environment.GetEnvironmentVariable("API_PILOT_MCP_URL");
        var token = Environment.GetEnvironmentVariable("API_PILOT_MCP_TOKEN");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !uri.IsLoopback || string.IsNullOrWhiteSpace(token))
        {
            await WriteErrorAsync(null, "API_PILOT_MCP_URL 必须是 loopback URL，并设置 API_PILOT_MCP_TOKEN。");
            return;
        }

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(2) };
        var input = Console.OpenStandardInput();
        var output = Console.OpenStandardOutput();
        var buffer = new List<byte>();
        var chunk = new byte[4096];

        while (!cancellationToken.IsCancellationRequested)
        {
            var count = await input.ReadAsync(chunk.AsMemory(), cancellationToken);
            if (count == 0) break;
            for (var index = 0; index < count; index++)
            {
                if (chunk[index] != (byte)'\n')
                {
                    buffer.Add(chunk[index]);
                    if (buffer.Count > MaxLineBytes)
                    {
                        buffer.Clear();
                        await WriteErrorAsync(null, "MCP JSON-RPC 消息过大。");
                    }
                    continue;
                }

                if (buffer.Count == 0) continue;
                if (buffer[^1] == (byte)'\r') buffer.RemoveAt(buffer.Count - 1);
                var line = Encoding.UTF8.GetString(buffer.ToArray());
                buffer.Clear();
                try
                {
                    var id = ExtractId(line);
                    using var message = new HttpRequestMessage(HttpMethod.Post, uri);
                    message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                    message.Content = new StringContent(line, Encoding.UTF8, "application/json");
                    using var response = await client.SendAsync(message, cancellationToken);
                    if (!response.IsSuccessStatusCode)
                    {
                        await WriteErrorAsync(id, $"本机 MCP 服务拒绝请求：HTTP {(int)response.StatusCode}。先在 API 工作台启用 MCP 并检查访问 token。", output);
                        continue;
                    }
                    var body = await response.Content.ReadAsStringAsync(cancellationToken);
                    if (!string.IsNullOrWhiteSpace(body)) await WriteLineAsync(output, body);
                }
                catch (Exception exception)
                {
                    await WriteErrorAsync(ExtractId(line), "MCP 本机连接失败：" + exception.Message, output);
                }
            }
        }
    }

    private static string? ExtractId(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            return document.RootElement.TryGetProperty("id", out var id) ? id.GetRawText() : null;
        }
        catch { return null; }
    }

    private static Task WriteErrorAsync(string? rawId, string message, Stream? output = null)
    {
        var id = rawId is null ? null : JsonNode.Parse(rawId);
        var content = new { jsonrpc = "2.0", id, error = new { code = -32000, message } };
        return WriteLineAsync(output ?? Console.OpenStandardOutput(), JsonSerializer.Serialize(content));
    }

    private static async Task WriteLineAsync(Stream output, string line)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await output.WriteAsync(bytes);
        await output.FlushAsync();
    }
}



