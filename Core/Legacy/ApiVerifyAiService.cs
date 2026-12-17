using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// 通过 OpenAI-compatible chat completions API 将自然语言目标编排为接口计划。
/// </summary>
/// <remarks>旧版服务端生成流程。当前 MCP 计划生成由客户端完成，维护现用入口请查看 ApiVerifyMcpDispatcher.cs。</remarks>
public sealed class ApiVerifyAiService
{
    private const int MaxApisInContext = 250;
    private const int MaxDefinitionsBytes = 128_000;
    private const int MaxGoalCharacters = 6000;
    private readonly IHttpClientFactory clients;
    private readonly ApiVerifyStore store;

    /// <summary>
    /// 创建 AI 执行计划生成器。
    /// </summary>
    public ApiVerifyAiService(IHttpClientFactory clients, ApiVerifyStore store)
    {
        this.clients = clients;
        this.store = store;
    }

    /// <summary>
    /// 根据选定接口、OpenAPI schema 和用户需求按测试场景生成多条独立的结构化计划。
    /// </summary>
    public async Task<ApiVerifyPlanBatch> GenerateAsync(ApiVerifyGenerateRequest request, CancellationToken cancellationToken)
    {
        var goal = (request.Goal ?? "").Trim();
        if (string.IsNullOrWhiteSpace(goal)) goal = ApiVerifyPlanContext.DefaultGoal;
        if (goal.Length > MaxGoalCharacters) throw new ArgumentException($"需求最多允许 {MaxGoalCharacters} 个字符。");

        var snapshot = await store.ReadAsync(state => new
        {
            Ai = state.Ai,
            Workspace = state.Workspace,
            Project = state.Projects.First(p => p.Id == state.ActiveProjectId)
        }, cancellationToken);

        if (string.IsNullOrWhiteSpace(snapshot.Ai.BaseUrl) || string.IsNullOrWhiteSpace(snapshot.Ai.Model))
            throw new InvalidOperationException("请先设置 AI 服务地址与模型。");
        if (string.IsNullOrWhiteSpace(snapshot.Ai.ApiKey))
            throw new InvalidOperationException("请先配置 AI API 密钥。");
        if (!Uri.TryCreate(snapshot.Ai.BaseUrl, UriKind.Absolute, out var baseUri) || baseUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("AI 服务基址必须使用 HTTPS。");

        if (request.ApiIds is null) throw new ArgumentException("apiIds 不能为 null。");
        var unknownIds = request.ApiIds.Where(id => !snapshot.Workspace.Apis.Any(api => api.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unknownIds.Count > 0) throw new ArgumentException("接口不存在：" + string.Join("、", unknownIds));
        var selected = request.ApiIds.Count == 0
            ? snapshot.Workspace.Apis.ToList()
            : snapshot.Workspace.Apis.Where(api => request.ApiIds.Contains(api.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        if (selected.Count == 0) throw new InvalidOperationException("接口库中没有可供 AI 使用的接口。");
        if (selected.Count > MaxApisInContext)
            throw new InvalidOperationException($"一次最多为 AI 提供 {MaxApisInContext} 个接口，请先选择相关接口。");

        var environment = snapshot.Workspace.Environments.FirstOrDefault(item => item.Id == request.EnvironmentId);
        if (environment is null) throw new InvalidOperationException("请先选择有效的执行环境。");
        var context = ApiVerifyPlanContext.Read(request, snapshot.Project.SourcePath, selected, snapshot.Workspace.Schemas);

        var definitionPayload = new
        {
            schemas = snapshot.Workspace.Schemas.ValueKind == JsonValueKind.Object
                ? snapshot.Workspace.Schemas
                : JsonSerializer.SerializeToElement(new Dictionary<string, object>()),
            apis = selected.Select(api => new
            {
                api.Id,
                api.Name,
                api.Group,
                api.Method,
                api.Path,
                api.Description,
                api.Notes,
                api.Parameters,
                api.RequestContentType,
                api.RequestSchema,
                api.Responses
            })
        };
        var definitions = JsonSerializer.Serialize(definitionPayload, JsonOptions);
        if (Encoding.UTF8.GetByteCount(definitions) > MaxDefinitionsBytes)
            throw new InvalidOperationException("所选接口定义过大，请减少接口数量后重试。");

        var systemPrompt = ApiVerifyPlanContext.Instructions;
        var userPrompt = JsonSerializer.Serialize(new
        {
            goal,
            context.Basis,
            context.TestCases,
            context.Sources,
            environment = new { environment.Name, environment.BaseUrl, variables = environment.Variables.Keys, headerNames = environment.Headers.Keys, roles = ApiVerifyRoleCredentials.Describe(environment) },
            outputSchema = new
            {
                plans = new[] { new {
                name = "具体业务场景，按代码确定",
                category = "按项目代码确定的测试大分类",
                description = "列出测例或源码场景的对应关系、未覆盖项目及执行前提",
                environmentId = environment.Id,
                source = "ai",
                parameters = new[] { new { name = "inputToFill", description = "实际需要用户填写的参数、类型及来源；不需要时 parameters 为空数组", value = (object?)null } },
                dataRows = new[] { new { id = "row_1", name = "有依据的代表数据", enabled = true, evidence = "源码文件、方法与规则；无数据变化时dataRows为空数组", values = new Dictionary<string, object?> { ["inputToFill"] = null }, allowInvalidInputSteps = Array.Empty<string>() } },
                steps = new[]
                {
                    new
                    {
                        id = "step_1",
                        apiId = "GET:/api/example",
                        name = "具体业务步骤",
                        kind = "api",
                        instructions = "manual 步骤填写必要业务逻辑、输入输出、验收和代码依据，api 步骤留空",
                        scenario = "S01 正常：业务闭环",
                        allowInvalidInput = false,
                        input = new { query = new { }, path = new { }, headers = new { }, cookies = new { }, body = new { }, auth = new { } },
                        extract = new[] { new { name = "resourceId", jsonPath = "$.data.id" } },
                        assertions = new[] { new { kind = "jsonPath", path = "$.status.code", @operator = "equals", expected = 1, message = "业务成功" } }
                    }
                }
                } },
                coverage = new[] { new { apiId = "给定 API ID", category = "与对应计划一致的测试大分类", scenario = "对应步骤的场景名称（未覆盖项留空）", evidence = "文件路径、方法和相关分支/测例原文", reason = "未覆盖原因，已覆盖时留空" } }
            },
            apis = definitions
        }, JsonOptions);

        var content = await CompleteJsonAsync(snapshot.Ai, systemPrompt, userPrompt, cancellationToken);

        // 模型返回的是候选计划。项目身份来自调用前的快照，步骤、接口范围和覆盖情况在保存前另行校验。
        var batch = JsonSerializer.Deserialize<ApiVerifyPlanBatch>(content, JsonOptions)
            ?? throw new InvalidDataException("AI 返回的 JSON 不符合多计划格式。");
        batch.ProjectId = snapshot.Project.Id;
        ApiVerifyPlanContext.PrepareBatch(batch, selected, environment.Id, Truncate(context.Summary, 1200));

        await store.WriteAsync(state =>
        {
            // 远端调用期间工作区可能已改变。重新定位原项目并核对接口和模型，再写入生成结果。
            var workspace = state.Projects.FirstOrDefault(p => p.Id == snapshot.Project.Id)?.Workspace
                ?? throw new InvalidOperationException("生成期间项目已被删除。");
            if (JsonSerializer.Serialize(workspace.Apis, JsonOptions) != JsonSerializer.Serialize(snapshot.Workspace.Apis, JsonOptions) ||
                workspace.Schemas.GetRawText() != snapshot.Workspace.Schemas.GetRawText())
                throw new InvalidOperationException("生成期间接口定义已变更，请重新生成。");
            ApiVerifyPlanContext.SaveBatch(batch, workspace);
            return true;
        }, cancellationToken);
        return batch;
    }

    internal async Task<List<ApiVerifyDataRow>> GenerateDataRowsAsync(JsonElement context, CancellationToken ct)
    {
        var configuration = await store.ReadAsync(s => s.Ai, ct);
        var content = await CompleteJsonAsync(configuration, ApiVerifyController.DataInstructions, context.GetRawText(), ct);
        var node = JsonNode.Parse(content)?["dataRows"] ?? throw new InvalidDataException("AI没有返回dataRows数组。");
        return node.Deserialize<List<ApiVerifyDataRow>>(JsonOptions) ?? throw new InvalidDataException("AI数据行格式无效。");
    }

    private async Task<string> CompleteJsonAsync(ApiVerifyAiConfigurationRequest configuration, string systemPrompt, string userPrompt, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(configuration.ApiKey) || string.IsNullOrWhiteSpace(configuration.Model)) throw new InvalidOperationException("请先配置AI模型与密钥，或通过MCP使用当前智能体生成。");
        var baseUrl = NormalizeBaseUrl(configuration.BaseUrl);
        using var client = clients.CreateClient("ApiVerifyAI");
        client.Timeout = Timeout.InfiniteTimeSpan;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        using var message = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/chat/completions");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", configuration.ApiKey);
        message.Content = new StringContent(JsonSerializer.Serialize(new {
            model = configuration.Model, temperature = 0.1, response_format = new { type = "json_object" },
            messages = new[] { new { role = "system", content = systemPrompt }, new { role = "user", content = userPrompt } }
        }, JsonOptions), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        var text = await response.Content.ReadAsStringAsync(timeout.Token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"AI服务返回HTTP {(int)response.StatusCode}，请检查模型、地址和密钥。");
        if (Encoding.UTF8.GetByteCount(text) > 1_000_000) throw new InvalidOperationException("AI返回内容超过1MB，已拒绝解析。");
        return JsonNode.Parse(text)?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() is { Length: > 0 } content
            ? content : throw new InvalidDataException("AI没有返回JSON内容。");
    }

    /// <summary>
    /// 更新已保存的 OpenAI-compatible AI 配置。
    /// </summary>
    public async Task<ApiVerifyAiConfigurationStatus> SaveConfigurationAsync(
        ApiVerifyAiConfigurationRequest request,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeBaseUrl(request.BaseUrl);
        if (string.IsNullOrWhiteSpace(request.Model) || request.Model.Length > 160)
            throw new ArgumentException("模型名称必须为 1–160 个字符。");
        if (request.ApiKey?.Length > 4096)
            throw new ArgumentException("API 密钥过长。");

        var status = await store.WriteAsync(state =>
        {
            state.Ai.BaseUrl = normalized;
            state.Ai.Model = request.Model.Trim();
            if (request.ClearApiKey) state.Ai.ApiKey = null;
            else if (!string.IsNullOrWhiteSpace(request.ApiKey)) state.Ai.ApiKey = request.ApiKey.Trim();
            return new ApiVerifyAiConfigurationStatus
            {
                BaseUrl = state.Ai.BaseUrl,
                Model = state.Ai.Model,
                HasApiKey = !string.IsNullOrWhiteSpace(state.Ai.ApiKey)
            };
        }, cancellationToken);
        return status;
    }

    /// <summary>
    /// 返回不含密钥的 AI 配置状态。
    /// </summary>
    public Task<ApiVerifyAiConfigurationStatus> GetConfigurationAsync(CancellationToken cancellationToken) =>
        store.ReadAsync(state => new ApiVerifyAiConfigurationStatus
        {
            BaseUrl = state.Ai.BaseUrl,
            Model = state.Ai.Model,
            HasApiKey = !string.IsNullOrWhiteSpace(state.Ai.ApiKey)
        }, cancellationToken);

    private static string NormalizeBaseUrl(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("AI 服务基址不能为空。");
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("AI 服务基址必须为无账号信息、查询和片段的 HTTPS URL。");
        return uri.AbsoluteUri.TrimEnd('/');
    }

    private static string Truncate(string value, int limit) => value.Length <= limit ? value : value[..(limit - 1)] + "…";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 48
    };
}
