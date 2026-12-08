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
public sealed partial class ApiPilotController : ControllerBase
{
    private const int MaxJsonDocumentBytes = 2_000_000;
    private readonly ApiPilotStore store;
    private readonly ApiPilotRunner runner;
    private readonly ApiPilotAiService ai;
    private readonly ApiPilotDescriptionService descriptions;
    private readonly ILogger<ApiPilotController> logger;

    /// <summary>
    /// 构建 API 工作台控制器。
    /// </summary>
    public ApiPilotController(
        ApiPilotStore store,
        ApiPilotRunner runner,
        ApiPilotAiService ai,
        ApiPilotDescriptionService descriptions,
        ILogger<ApiPilotController> logger)
    {
        this.store = store;
        this.runner = runner;
        this.ai = ai;
        this.descriptions = descriptions;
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
            SourcePath = project.SourcePath,
            ApiCount = project.Workspace.Apis.Count,
            PlanCount = project.Workspace.Plans.Count,
            EnvironmentCount = project.Workspace.Environments.Count,
            RunCount = project.Workspace.Runs.Count,
            Active = project.Id == state.ActiveProjectId
        }).ToList(), cancellationToken);

    /// <summary>新建独立 API 项目并切换到该项目。</summary>
    [HttpPost("projects")]
    public async Task<IActionResult> CreateProject([FromBody] ApiPilotCreateProjectRequest request, CancellationToken cancellationToken)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length is < 1 or > 100) return BadRequest(new { error = "项目名称必须为 1 到 100 个字符。" });
        string? sourcePath;
        try { sourcePath = NormalizeProjectSourcePath(request.SourcePath); }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        { return BadRequest(new { error = exception.Message }); }
        var project = await store.WriteAsync(state =>
        {
            var existing = sourcePath is null ? null : ApiPilotScans.FindTarget(state.Projects, sourcePath);
            if (existing is not null) { state.ActiveProjectId = existing.Id; return existing; }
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

    /// <summary>编辑项目名称和源码绑定，保留已有工作区数据。</summary>
    [HttpPut("projects/{id}")]
    public async Task<IActionResult> UpdateProject(string id, [FromBody] ApiPilotCreateProjectRequest request, CancellationToken cancellationToken)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length is < 1 or > 100) return BadRequest(new { error = "项目名称必须为 1 到 100 个字符。" });
        string? sourcePath;
        try { sourcePath = NormalizeProjectSourcePath(request.SourcePath); }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        { return BadRequest(new { error = exception.Message }); }
        var updateStatus = await store.WriteAsync(state =>
        {
            var project = state.Projects.FirstOrDefault(p => p.Id == id);
            if (project is null) return 404;
            if (sourcePath is not null && state.Projects.Any(p => p.Id != id && ApiPilotScans.SameSource(p.SourcePath, sourcePath)))
                return 409;
            project.Name = name;
            project.SourcePath = sourcePath;
            project.UpdatedAt = DateTimeOffset.UtcNow;
            return 204;
        }, cancellationToken);
        return updateStatus == 204 ? NoContent() : updateStatus == 409 ? Conflict(new { error = "已有项目绑定此源码，请复用已有项目或先解除绑定。" }) : NotFound();
    }

    /// <summary>删除项目及其工作区；至少保留一个项目。</summary>
    [HttpDelete("projects/{id}")]
    public async Task<IActionResult> DeleteProject(string id, CancellationToken cancellationToken)
    {
        var result = await store.WriteAsync(state =>
        {
            var project = state.Projects.FirstOrDefault(p => p.Id == id);
            if (project is null) return 404;
            if (state.Projects.Count == 1) return 409;
            state.Projects.Remove(project);
            if (state.ActiveProjectId == id) state.ActiveProjectId = state.Projects[0].Id;
            return 204;
        }, cancellationToken);
        return result switch
        {
            204 => NoContent(),
            409 => Conflict(new { error = "至少需要保留一个项目，无法删除最后一个项目。" }),
            _ => NotFound()
        };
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
    [RequestSizeLimit(8_000_000)]
    public async Task<IActionResult> SavePlan(string id, [FromBody] ApiPilotPlan plan, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 100 || plan.Steps is null || plan.Steps.Any(s => s is null) || plan.Steps.Count > 100)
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
            if (existing?.NeedsReview == true) { plan.NeedsReview = true; plan.ReviewReasons = existing.ReviewReasons; }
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
    /// 读取 MCP 启用状态。
    /// </summary>
    [HttpGet("mcp/config")]
    public async Task<IActionResult> GetMcpConfiguration(CancellationToken cancellationToken)
    {
        var enabled = await store.ReadAsync(state => state.McpEnabled, cancellationToken);
        return Ok(new { enabled, endpoint = Url.Content("~/api/apipilot/mcp") });
    }

    /// <summary>
    /// 启用或关闭本机 MCP 工具端点。
    /// </summary>
    [HttpPut("mcp/config")]
    public async Task<IActionResult> UpdateMcpConfiguration([FromBody] ApiPilotMcpConfigurationRequest request, CancellationToken cancellationToken)
    {
        var enabled = await store.WriteAsync(state =>
        {
            state.McpEnabled = request.Enabled;
            return state.McpEnabled;
        }, cancellationToken);
        var baseUrl = GetLoopbackBaseUrl(request.BaseUrl);
        var config = enabled && baseUrl is not null
            ? CreateStdioConfiguration(baseUrl)
            : null;
        return Ok(new
        {
            enabled,
            configuration = config,
            message = enabled && config is null ? "请提供当前监听地址的 loopback HTTP(S) baseUrl，以生成 MCP 客户端配置。" : null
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

        if (!await store.ReadAsync(current => current.McpEnabled, cancellationToken))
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
            "apipilot_create_plans" => await CreatePlansAsync(arguments, cancellationToken),
            "apipilot_generate_plan" => await GeneratePlanToolAsync(arguments, cancellationToken),
            "apipilot_validate_plan" => await ValidatePlanToolAsync(RequiredString(arguments, "plan_id"), cancellationToken),
            "apipilot_execute_plan" => await ExecutePlanToolAsync(RequiredString(arguments, "plan_id"), cancellationToken),
            "apipilot_get_run_result" => await GetRunToolAsync(RequiredString(arguments, "run_id"), cancellationToken),
            "apipilot_scan_current_openapi" => await ScanCurrentApiForMcpAsync(arguments, cancellationToken),
            "apipilot_complete_descriptions" => arguments.TryGetProperty("use_configured_ai", out var configuredAi) && configuredAi.ValueKind == JsonValueKind.True
                ? await descriptions.CompleteAsync(arguments.TryGetProperty("api_id", out var apiId) ? apiId.GetString() : null, cancellationToken)
                : await descriptions.PrepareAsync(arguments.TryGetProperty("api_id", out var preparedApiId) ? preparedApiId.GetString() : null, cancellationToken),
            "apipilot_get_description_context" => await descriptions.GetContextAsync(RequiredString(arguments, "api_id"), cancellationToken,
                arguments.TryGetProperty("project_id", out var descriptionProject) ? descriptionProject.GetString() : null),
            "apipilot_save_descriptions" => await descriptions.SaveAsync(RequiredString(arguments, "project_id"), RequiredString(arguments, "api_id"), RequiredString(arguments, "revision"),
                arguments.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array ? JsonNode.Parse(items.GetRawText())!.AsArray() : throw new ArgumentException("items 必须是数组。"), cancellationToken),
            _ => await FeatureToolAsync(name ?? "", arguments, cancellationToken)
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

    private async Task<object> GeneratePlanToolAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        var request = new ApiPilotGenerateRequest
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
        var context = ApiPilotPlanContext.Read(request, snapshot.Project.SourcePath, selected, snapshot.Workspace.Schemas);
        return new {
            mode = "client_ai", completed = false, projectId = snapshot.Project.Id, revision = PlanRevision(snapshot.Workspace), selectedApiIds = selected.Select(a => a.Id).ToArray(),
            instruction = ApiPilotPlanContext.Instructions + "\n使用当前智能体生成后调用 apipilot_create_plans，传入 project_id、revision、environment_id、api_ids（selectedApiIds）、plans 和 coverage。plans 中每条计划独立命名并填写基于项目业务确定的 category，同类计划共用分类名；parameters 每项 name/description/value(null待补)。每步包含 id、kind(api/manual)、apiId、name、scenario、instructions、allowInvalidInput、input、extract、assertions；manual 的 apiId 留空，不得省略其业务逻辑。coverage 为整批覆盖检查，每项包含 apiId、category、scenario、evidence、reason。返回上下文不代表已保存。保存后逐条独立执行。",
            input = new { goal = string.IsNullOrWhiteSpace(request.Goal) ? ApiPilotPlanContext.DefaultGoal : request.Goal, context.Basis, context.TestCases, context.Sources, context.Summary,
                environment = new { environment.Id, environment.Name, environment.BaseUrl, variables = environment.Variables.Keys, headerNames = environment.Headers.Keys }, definitions }
        };
    }

    private static string PlanRevision(ApiPilotWorkspace workspace) => Convert.ToHexString(SHA256.HashData(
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
        var batch = new ApiPilotPlanBatch
        {
            ProjectId = projectId,
            Plans = arguments.GetProperty("plans").Deserialize<List<ApiPilotPlan>>(JsonOptions) ?? throw new ArgumentException("plans 不能为 null。"),
            Coverage = arguments.GetProperty("coverage").Deserialize<List<ApiPilotCoverage>>(JsonOptions) ?? throw new ArgumentException("coverage 不能为 null。")
        };
        return await store.WriteAsync(state =>
        {
            var workspace = state.Projects.FirstOrDefault(p => p.Id == projectId)?.Workspace
                ?? throw new InvalidOperationException("生成期间项目已被删除。");
            if (revision != PlanRevision(workspace)) throw new InvalidOperationException("生成期间接口或环境已变更，请重新生成。");
            if (!workspace.Environments.Any(e => e.Id == environmentId)) throw new ArgumentException("执行环境不存在。");
            if (apiIds.Any(id => !workspace.Apis.Any(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))) throw new ArgumentException("接口范围包含不存在的接口。");
            var selected = workspace.Apis.Where(a => apiIds.Contains(a.Id, StringComparer.OrdinalIgnoreCase)).ToList();
            ApiPilotPlanContext.PrepareBatch(batch, selected, environmentId, "生成依据：当前项目的源码或测例；按具体场景分别保存，详见覆盖依据及未覆盖原因。");
            ApiPilotPlanContext.SaveBatch(batch, workspace);
            return batch;
        }, cancellationToken);
    }

    private async Task<object> CreatePlanAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!arguments.TryGetProperty("plan", out var planElement)) throw new ArgumentException("缺少 plan 对象。");
        if (Encoding.UTF8.GetByteCount(planElement.GetRawText()) > MaxJsonDocumentBytes) throw new ArgumentException("计划对象过大。");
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
            var projectId = arguments.TryGetProperty("project_id", out var projectElement) ? projectElement.GetString() : null;
            var revision = arguments.TryGetProperty("revision", out var revisionElement) ? revisionElement.GetString() : null;
            if ((projectId is null) != (revision is null)) throw new ArgumentException("project_id 和 revision 必须同时提供。");
            var workspace = projectId is null ? state.Workspace : state.Projects.FirstOrDefault(p => p.Id == projectId)?.Workspace
                ?? throw new InvalidOperationException("生成期间项目已被删除。");
            if (revision is not null && revision != PlanRevision(workspace)) throw new InvalidOperationException("生成期间接口或环境已变更，请重新生成。");
            if (revision is not null)
            {
                if (plan.Coverage.Count == 0) throw new InvalidDataException("生成的测试集必须提供覆盖清单及未覆盖原因。");
                ApiPilotPlanContext.ValidateCoverage(plan, workspace.Apis.Where(api => plan.Coverage.Any(c => c.ApiId.Equals(api.Id, StringComparison.OrdinalIgnoreCase))).ToList());
            }
            if (workspace.Plans.Any(item => item.Id == plan.Id))
                throw new InvalidOperationException("此计划 ID 已存在，请省略 ID 以自动生成。");
            var errors = ApiPilotRunner.ValidateForStorage(plan, workspace);
            if (errors.Count > 0) return (Saved: false, Errors: errors);
            ApiPilotPlanSnapshot.Ensure(plan, workspace);
            workspace.Plans.Insert(0, plan);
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

    private async Task<object> ScanCurrentApiForMcpAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        var active = await store.ReadAsync(state => state.Projects.First(p => p.Id == state.ActiveProjectId), cancellationToken);
        var requested = arguments.TryGetProperty("source_path", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var sourcePath = string.IsNullOrWhiteSpace(requested) ? active.SourcePath : Path.GetFullPath(requested);
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new InvalidOperationException("当前项目未绑定源码目录。请提供 source_path 或先绑定源码项目；不会自动导入默认文档。");
        var scans = HttpContext.RequestServices.GetRequiredService<ApiPilotScans>();
        var preview = await scans.PrepareAsync(sourcePath, cancellationToken);
        if (arguments.TryGetProperty("preview_only", out var only) && only.ValueKind == JsonValueKind.True) return preview;
        var previewId = JsonSerializer.SerializeToElement(preview).GetProperty("previewId").GetString()!;
        return await scans.ApplyAsync(previewId, cancellationToken);
    }

    internal static List<string> FindWebProjects(string sourcePath)
    {
        var fullPath = Path.GetFullPath(sourcePath);
        var files = System.IO.File.Exists(fullPath) && fullPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            ? new[] { fullPath }
            : Directory.Exists(fullPath) ? Directory.EnumerateFiles(fullPath, "*.csproj", SearchOption.AllDirectories)
                .Where(path => !path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part.Equals("bin", StringComparison.OrdinalIgnoreCase) || part.Equals("obj", StringComparison.OrdinalIgnoreCase)))
                .ToArray() : throw new InvalidOperationException("源码目录或项目文件不存在：" + fullPath);
        var projects = files.Where(path =>
        {
            var root = System.Xml.Linq.XDocument.Load(path).Root;
            return root?.Attribute("Sdk")?.Value.Split(';').Any(sdk => sdk.Trim().StartsWith("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase)) == true
                || root?.Elements().Any(e => e.Name.LocalName == "Sdk" && ((string?)e.Attribute("Name"))?.StartsWith("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase) == true) == true;
        }).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
        if (projects.Count == 0) throw new InvalidOperationException("未找到 Microsoft.NET.Sdk.Web 项目：" + fullPath + "。可提供具体 Web 项目路径或导入 OpenAPI 文档。");
        return projects;
    }

    internal static async Task<JsonDocument> ScanSourceAsync(string sourcePath, string targetProject, CancellationToken cancellationToken)
    {
        var exporter = FindExporterProject(sourcePath);
        if (!System.IO.File.Exists(exporter)) throw new InvalidOperationException("找不到工作台项目扫描器：" + exporter);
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
            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = Path.GetDirectoryName(targetProject)!, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
            foreach (var argument in new[] { "run", "--project", exporter, "--", output, Path.GetDirectoryName(targetProject)!, targetProject }) start.ArgumentList.Add(argument);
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

    private static string? NormalizeProjectSourcePath(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return null;
        var requestedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath.Trim()));
        if (System.IO.File.Exists(requestedPath) && requestedPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            return requestedPath;
        var root = ResolveSourceRoot(requestedPath)
            ?? throw new ArgumentException($"无法从“{requestedPath}”定位源码项目。请提供 .csproj 文件、包含该文件的目录，或其下级目录。");
        return ApiPilotScans.SourceKey(root);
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

    private object CreateStdioConfiguration(string baseUrl)
    {
        var executable = Environment.ProcessPath ?? "dotnet";
        var assembly = System.Reflection.Assembly.GetEntryAssembly()?.Location ?? "";
        var args = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? new[] { assembly, "--mcp-stdio" }
            : new[] { "--mcp-stdio" };
        var stdio = new { command = executable, args, env = new { API_PILOT_MCP_URL = baseUrl + "/api/apipilot/mcp" } };
        var cursor = JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object> { ["apipilot-local"] = stdio } }, JsonOptions);
        var codex = $"[mcp_servers.apipilot-local]\ncommand = {JsonSerializer.Serialize(executable)}\nargs = {JsonSerializer.Serialize(args)}\n\n[mcp_servers.apipilot-local.env]\nAPI_PILOT_MCP_URL = {JsonSerializer.Serialize(baseUrl + "/api/apipilot/mcp")}\n";
        return new { cursor, claude = cursor, codex };
    }

    private static readonly Regex SafeId = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 48
    };

    private static bool SafeIdPattern(string value) => SafeId.IsMatch(value);

    private static object CoverageSchema() => new { type = "array", items = new { type = "object", properties = new { apiId = new { type = "string" }, category = new { type = "string", minLength = 1, maxLength = 60, description = "根据当前项目代码及风险确定的测试大分类，自由命名，不限固定目录" }, scenario = new { type = "string", description = "对应 steps.scenario，未覆盖时留空" }, evidence = new { type = "string" }, reason = new { type = "string" } }, required = new[] { "apiId", "category", "evidence" }, additionalProperties = false } };

    private static object PlanSchema(bool generated = false) => new { type = "object", properties = new { id = new { type = "string" }, name = new { type = "string" }, category = new { type = "string", minLength = 1, maxLength = 60, description = "根据当前项目代码及风险确定的测试大分类，自由命名，不限固定目录" }, description = new { type = "string" }, environmentId = new { type = "string" }, source = new { type = "string" },
            parameters = new { type = "array", items = new { type = "object", properties = new {
                name = new { type = "string", pattern = "^[A-Za-z_][A-Za-z0-9_]*$" }, description = new { type = "string" }, type = new { type = "string", @enum = new[] { "auto", "string", "integer", "number", "boolean", "object", "array", "file" } }, choices = new { type = "array", items = new { } }, value = new { description = "用户待填写的 JSON 值，null 表示待补；可以保存但不能执行" }
            }, required = new[] { "name", "description" }, additionalProperties = false } },
            coverage = CoverageSchema(),
            steps = new { type = "array", maxItems = 100, items = new { type = "object", properties = new {
            id = new { type = "string", description = "计划内唯一的步骤 ID" },
            apiId = new { type = "string", description = "接口库中的 API ID；manual 步骤留空" },
            kind = new { type = "string", @enum = new[] { "api", "manual", "download" }, description = "默认 api；download 为 GET 文件检查；manual 保留必要但尚不能自动化的业务环节，并阻止整条计划执行" },
            alwaysRun = new { type = "boolean", description = "清理步骤，本场景失败后仍尝试；用户取消后不执行" },
            poll = new { type = "object", properties = new { path = new { type = "string" }, equals = new { }, failureValues = new { type = "array", items = new { } }, intervalMs = new { type = "integer", minimum = 100, maximum = 60000 }, timeoutMs = new { type = "integer", minimum = 100, maximum = 300000 }, maxAttempts = new { type = "integer", minimum = 1, maximum = 300 } }, required = new[] { "path", "equals" }, additionalProperties = false },
            instructions = new { type = "string", description = "人工环节操作、输入输出、验收条件及源码依据" },
            name = new { type = "string" },
            scenario = new { type = "string", description = "独立场景编号、类别和名称，同场景步骤连续" },
            allowInvalidInput = new { type = "boolean", description = "显式缺参/非法类型负例；必须包含明确失败断言" },
            input = new { type = "object", properties = new {
                query = new { type = "object", additionalProperties = true }, path = new { type = "object", additionalProperties = true },
                headers = new { type = "object", additionalProperties = true }, cookies = new { type = "object", additionalProperties = true },
                body = new { description = "请求体，可为任意 JSON 值" }, auth = new { type = "object", additionalProperties = true }
            }, additionalProperties = false },
            extract = new { type = "array", items = new { type = "object", properties = new {
                name = new { type = "string" }, jsonPath = new { type = "string" }
            }, required = new[] { "name", "jsonPath" }, additionalProperties = false } },
            assertions = new { type = "array", items = new { type = "object", properties = new {
                kind = new { type = "string", @enum = new[] { "httpStatus", "jsonPath", "contains" } },
                path = new { type = "string" }, @operator = new { type = "string", @enum = new[] { "equals", "notEquals", "exists", "contains", "greaterThan" } },
                expected = new { description = "断言期望值，可为任意 JSON 值" }, message = new { type = "string" }
            }, required = new[] { "kind", "operator" }, additionalProperties = false } }
        }, required = generated ? new[] { "id", "apiId", "name", "scenario", "assertions" } : new[] { "id", "apiId", "name" }, additionalProperties = false } } }, required = generated ? new[] { "name", "category", "environmentId", "steps" } : new[] { "name", "environmentId", "steps" } };

    private static IReadOnlyList<object> GetMcpTools() =>
    new object[]
    {
        Tool("apipilot_scan_current_openapi", "扫描 source_path 指定的源码目录或 Web 项目；省略时使用当前项目绑定的目录。多个 Web 项目分别保存。", new { type = "object", properties = new { source_path = new { type = "string", description = "源码根目录或 Web csproj 的绝对路径；应传入当前聊天的项目目录" }, preview_only = new { type = "boolean", description = "true 仅生成变更预览，随后用 apipilot_apply_scan 应用" } }, additionalProperties = false }, Array.Empty<string>()),
        Tool("apipilot_complete_descriptions", "统一补充当前项目接口、请求和返回字段说明，包括 data 嵌套对象、列表、引用模型及响应分支。默认返回任务清单，使用当前智能体自身模型逐个读取上下文并保存，无需配置工作台 AI。返回清单不等于完成，必须继续调用 get_description_context 和 save_descriptions 直到遍历全部接口并汇总。", new { type = "object", properties = new {
            api_id = new { type = "string", description = "可选；省略时处理当前项目全部接口，指定时直接返回该接口上下文" },
            use_configured_ai = new { type = "boolean", description = "默认 false；仅在用户要求使用工作台配置的独立 AI 服务时设为 true" }
        }, additionalProperties = false }, Array.Empty<string>()),
        Tool("apipilot_get_description_context", "供智能体自行补充说明：读取单个接口缺失字段及相关源码，不调用 API Pilot 配置的 AI。对全项目依任务清单逐个读取、生成并保存；证据不足留空。", new { type = "object", properties = new { api_id = new { type = "string" }, project_id = new { type = "string", description = "任务清单中的项目 ID，传入可防止切换项目影响补充范围" } }, required = new[] { "api_id" }, additionalProperties = false }, new[] { "api_id" }),
        Tool("apipilot_save_descriptions", "保存智能体基于源码生成的缺失说明，仅接受上下文中的目标及至少 8 字符的源码原文证据。使用读取上下文返回的 projectId、apiId、revision；已存在说明不会覆盖，变更后须重新读取。", new { type = "object", properties = new { project_id = new { type = "string" }, api_id = new { type = "string" }, revision = new { type = "string" }, items = new { type = "array", maxItems = 200, items = new { type = "object", properties = new { id = new { type = "string" }, description = new { type = "string", maxLength = 500 }, evidence = new { type = "string" } }, required = new[] { "id", "description", "evidence" }, additionalProperties = false } } }, required = new[] { "project_id", "api_id", "revision", "items" }, additionalProperties = false }, new[] { "project_id", "api_id", "revision", "items" }),
        Tool("apipilot_list_apis", "搜索已扫描的接口，可按关键词和分组过滤。", new { type = "object", properties = new { keyword = new { type = "string" }, group = new { type = "string" }, limit = new { type = "integer", minimum = 1, maximum = 200 } }, additionalProperties = false }, Array.Empty<string>()),
        Tool("apipilot_get_api_detail", "读取接口参数、请求 schema、响应定义和用户备注。", new { type = "object", properties = new { api_id = new { type = "string" } }, required = new[] { "api_id" }, additionalProperties = false }, new[] { "api_id" }),
        Tool("apipilot_list_environments", "读取本地环境名称和可用变量名；不会返回变量值。", new { type = "object", properties = new { }, additionalProperties = false }, Array.Empty<string>()),
        Tool("apipilot_list_plans", "读取计划概要，不执行计划。", new { type = "object", properties = new { }, additionalProperties = false }, Array.Empty<string>()),
        Tool("apipilot_get_plan", "读取完整的计划步骤、变量提取和断言。", new { type = "object", properties = new { plan_id = new { type = "string" } }, required = new[] { "plan_id" }, additionalProperties = false }, new[] { "plan_id" }),
        Tool("apipilot_create_plan", "保存含独立场景的集成测试计划或旧顺序计划；创建后不会自动执行。", new { type = "object", properties = new { project_id = new { type = "string", description = "生成上下文返回的项目 ID，与 revision 同时提供" }, revision = new { type = "string", description = "生成上下文返回的版本标识" }, plan = PlanSchema() }, required = new[] { "plan" }, additionalProperties = false }, new[] { "plan" }),
        Tool("apipilot_create_plans", "将基于源码的场景分别保存为当前项目下多条独立计划。整批校验通过后一次保存，不自动执行。", new { type = "object", properties = new {
            project_id = new { type = "string" }, revision = new { type = "string" }, environment_id = new { type = "string" },
            api_ids = new { type = "array", minItems = 1, items = new { type = "string" }, description = "生成上下文返回的 selectedApiIds，完整保留用于检查覆盖范围" },
            plans = new { type = "array", minItems = 1, maxItems = 50, items = PlanSchema(generated: true) }, coverage = CoverageSchema()
        }, required = new[] { "project_id", "revision", "environment_id", "api_ids", "plans", "coverage" }, additionalProperties = false }, new[] { "project_id", "revision", "environment_id", "api_ids", "plans", "coverage" }),
        Tool("apipilot_generate_plan", "默认返回当前项目源码上下文，智能体按项目代码识别适用的测试大分类及具体场景，生成多条独立计划，调用 apipilot_create_plans 批量保存。返回上下文不代表完成。use_configured_ai=true 时工作台 AI 生成多条计划并保存；执行仍逐条显式触发。", new { type = "object", properties = new {
            environment_id = new { type = "string", description = "已保存的执行环境 ID" },
            use_configured_ai = new { type = "boolean", description = "默认 false；仅在明确要求工作台 AI 时设为 true" },
            goal = new { type = "string", description = "可选的测试目标" },
            prefer_source_code = new { type = "boolean", description = "默认 true：基于代码生成冒烟集成测试集；false：未提供测例时先自动发现项目测例" },
            api_ids = new { type = "array", items = new { type = "string" }, description = "可选接口范围；省略时使用全部已导入接口" },
            test_cases = new { type = "string", description = "可选测例文本，包含前置条件、步骤、输入和预期结果" },
            test_case_files = new { type = "array", items = new { type = "string" }, description = "可选本机测例文件路径，支持 UTF-8 文本/Markdown/JSON/CSV/TSV/Feature/HTTP/C#；相对路径基于绑定源码目录" }
        }, required = new[] { "environment_id" }, additionalProperties = false }, new[] { "environment_id" }),
        Tool("apipilot_validate_plan", "检查执行就绪状态，汇总待补场景参数、人工衔接环节、接口、环境、请求体及变量错误；计划可保存不代表可执行。", new { type = "object", properties = new { plan_id = new { type = "string" } }, required = new[] { "plan_id" }, additionalProperties = false }, new[] { "plan_id" }),
        Tool("apipilot_execute_plan", "按计划显式执行实际接口请求；只执行已经保存并校验的计划，用户/MCP 必须明确要求执行。", new { type = "object", properties = new { plan_id = new { type = "string" } }, required = new[] { "plan_id" }, additionalProperties = false }, new[] { "plan_id" }),
        Tool("apipilot_get_run_result", "查询脱敏的逐步执行结果和断言。", new { type = "object", properties = new { run_id = new { type = "string" } }, required = new[] { "run_id" }, additionalProperties = false }, new[] { "run_id" })
    }.Concat(FeatureTools()).ToArray();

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
    /// 将客户端 stdin/stdout 上的 JSON-RPC 消息转发到已启用的 loopback MCP endpoint。
    /// </summary>
    public static async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var endpoint = Environment.GetEnvironmentVariable("API_PILOT_MCP_URL");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !uri.IsLoopback)
        {
            await WriteErrorAsync(null, "API_PILOT_MCP_URL 必须是 loopback URL。");
            return;
        }

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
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
                    using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    using var rpc = JsonDocument.Parse(line);
                    var isDescriptionBatch = rpc.RootElement.TryGetProperty("method", out var rpcMethod) && rpcMethod.GetString() == "tools/call" &&
                        rpc.RootElement.TryGetProperty("params", out var rpcParameters) && rpcParameters.TryGetProperty("name", out var toolName) &&
                        toolName.GetString() == "apipilot_complete_descriptions";
                    // 全项目补充逐个调用 AI，每个 AI 请求已有超时；桥接层等待全部完成。
                    if (!isDescriptionBatch) requestTimeout.CancelAfter(TimeSpan.FromMinutes(2));
                    using var message = new HttpRequestMessage(HttpMethod.Post, uri);
                    message.Content = new StringContent(line, Encoding.UTF8, "application/json");
                    using var response = await client.SendAsync(message, requestTimeout.Token);
                    if (!response.IsSuccessStatusCode)
                    {
                        await WriteErrorAsync(id, $"本机 MCP 服务拒绝请求：HTTP {(int)response.StatusCode}。请检查 MCP 是否已启用。", output);
                        continue;
                    }
                    var body = await response.Content.ReadAsStringAsync(requestTimeout.Token);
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



