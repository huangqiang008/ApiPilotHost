using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiPilot;

/// <summary>
/// 通过 OpenAI-compatible chat completions API 将自然语言目标编排为接口计划。
/// </summary>
public sealed class ApiPilotAiService
{
    private const int MaxApisInContext = 250;
    private const int MaxDefinitionsBytes = 128_000;
    private const int MaxGoalCharacters = 6000;
    private readonly IHttpClientFactory clients;
    private readonly ApiPilotStore store;

    /// <summary>
    /// 创建 AI 执行计划生成器。
    /// </summary>
    public ApiPilotAiService(IHttpClientFactory clients, ApiPilotStore store)
    {
        this.clients = clients;
        this.store = store;
    }

    /// <summary>
    /// 根据选定接口、OpenAPI schema 和用户需求生成严格结构化的顺序计划。
    /// </summary>
    public async Task<ApiPilotPlan> GenerateAsync(ApiPilotGenerateRequest request, CancellationToken cancellationToken)
    {
        var goal = (request.Goal ?? "").Trim();
        if (string.IsNullOrWhiteSpace(goal)) throw new ArgumentException("请先描述要自动执行的业务流程。");
        if (goal.Length > MaxGoalCharacters) throw new ArgumentException($"需求最多允许 {MaxGoalCharacters} 个字符。");

        var snapshot = await store.ReadAsync(state => new
        {
            Ai = state.Ai,
            Workspace = state.Workspace
        }, cancellationToken);

        if (string.IsNullOrWhiteSpace(snapshot.Ai.BaseUrl) || string.IsNullOrWhiteSpace(snapshot.Ai.Model))
            throw new InvalidOperationException("请先设置 AI 服务地址与模型。");
        if (string.IsNullOrWhiteSpace(snapshot.Ai.ApiKey))
            throw new InvalidOperationException("请先配置 AI API 密钥。");
        if (!Uri.TryCreate(snapshot.Ai.BaseUrl, UriKind.Absolute, out var baseUri) || baseUri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("AI 服务基址必须使用 HTTPS。");

        var selected = request.ApiIds.Count == 0
            ? snapshot.Workspace.Apis.ToList()
            : snapshot.Workspace.Apis.Where(api => request.ApiIds.Contains(api.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        if (selected.Count == 0) throw new InvalidOperationException("接口库中没有可供 AI 使用的接口。");
        if (selected.Count > MaxApisInContext)
            throw new InvalidOperationException($"一次最多为 AI 提供 {MaxApisInContext} 个接口，请先选择相关接口。");

        var environment = snapshot.Workspace.Environments.FirstOrDefault(item => item.Id == request.EnvironmentId);
        if (environment is null) throw new InvalidOperationException("请先选择有效的执行环境。");

        var planId = $"plan_{Guid.NewGuid():N}";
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

        var systemPrompt = "你是 API 业务测试计划编排器。只输出一个符合要求的 JSON 对象，不要 Markdown，也不要对原始接口发请求。\n" +
            "仅能引用给定的 API ID；不得编造 URL、接口、参数、响应字段或环境变量。\n" +
            "每个 step.apiId 必须是接口库里真实存在的 ID；step.input 只能含 query/path/headers/cookies/body/auth。\n" +
            "用 {{variableName}} 引用环境变量或前序步骤 extract 定义的变量。响应提取只能引用 $.data.foo 这样的 JSON 路径；断言用已知的接口 Result 契约或 schema 字段，证据不足的断言不要编造。\n" +
            "修改、删除、审批、推送、上传等有副作用的接口，应该留作候选步骤并在名称或 description 标明副作用；不得把真实业务执行作为‘验证连接’。\n" +
            "不要写入真实密码、API key 或猜测的凭据；使用现有变量占位符。顺序执行，失败后由运行器停止。";
        var userPrompt = JsonSerializer.Serialize(new
        {
            goal,
            environment = new { environment.Name, environment.BaseUrl, variables = environment.Variables.Keys },
            outputSchema = new
            {
                id = planId,
                name = "简明、可读的计划名称",
                description = "按需求编排，并标注无法由接口定义确定的前提",
                environmentId = environment.Id,
                source = "ai",
                steps = new[]
                {
                    new
                    {
                        id = "step_1",
                        apiId = "GET:/api/example",
                        name = "具体业务步骤",
                        input = new { query = new { }, path = new { }, headers = new { }, cookies = new { }, body = new { }, auth = new { } },
                        extract = new[] { new { name = "resourceId", jsonPath = "$.data.id" } },
                        assertions = new[] { new { kind = "jsonPath", path = "$.status.code", @operator = "equals", expected = 1, message = "业务成功" } }
                    }
                }
            },
            apis = definitions
        }, JsonOptions);

        using var client = clients.CreateClient("ApiPilotAI");
        client.Timeout = Timeout.InfiniteTimeSpan;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));

        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/chat/completions"));
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", snapshot.Ai.ApiKey);
        message.Content = new StringContent(JsonSerializer.Serialize(new
        {
            model = snapshot.Ai.Model,
            temperature = 0.1,
            response_format = new { type = "json_object" },
            messages = new[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt }
            }
        }, JsonOptions), Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        var responseText = await response.Content.ReadAsStringAsync(timeout.Token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"AI 服务返回 HTTP {(int)response.StatusCode}，请检查模型、服务地址和密钥。");
        if (Encoding.UTF8.GetByteCount(responseText) > 1_000_000)
            throw new InvalidOperationException("AI 返回内容超过 1 MB，已拒绝解析。");

        var aiResponse = JsonNode.Parse(responseText);
        var content = aiResponse?["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(content)) throw new InvalidDataException("AI 没有返回执行计划 JSON。");

        var plan = JsonSerializer.Deserialize<ApiPilotPlan>(content, JsonOptions)
            ?? throw new InvalidDataException("AI 返回的 JSON 不符合执行计划格式。");
        plan.Id = planId;
        plan.Name = Truncate((plan.Name ?? "").Trim(), 100);
        plan.Description = Truncate(plan.Description ?? "", 4000);
        plan.EnvironmentId = environment.Id;
        plan.Source = "ai";
        plan.CreatedAt = DateTimeOffset.UtcNow;
        plan.UpdatedAt = DateTimeOffset.UtcNow;
        foreach (var step in plan.Steps)
        {
            step.Id = $"step_{Guid.NewGuid():N}";
            step.Name = Truncate(step.Name ?? "", 200);
        }

        var validationErrors = await store.ReadAsync(state => ApiPilotRunner.ValidateForStorage(plan, state.Workspace), cancellationToken);
        if (validationErrors.Count > 0)
            throw new InvalidDataException("AI 生成的计划未通过校验：" + string.Join("；", validationErrors));

        await store.WriteAsync(state =>
        {
            ApiPilotPlanSnapshot.Ensure(plan, state.Workspace);
            state.Workspace.Plans.Insert(0, plan);
            return true;
        }, cancellationToken);
        return plan;
    }

    /// <summary>
    /// 更新已保存的 OpenAI-compatible AI 配置。
    /// </summary>
    public async Task<ApiPilotAiConfigurationStatus> SaveConfigurationAsync(
        ApiPilotAiConfigurationRequest request,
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
            return new ApiPilotAiConfigurationStatus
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
    public Task<ApiPilotAiConfigurationStatus> GetConfigurationAsync(CancellationToken cancellationToken) =>
        store.ReadAsync(state => new ApiPilotAiConfigurationStatus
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

    private static string Truncate(string value, int limit) => value.Length <= limit ? value : value[..limit] + "…";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 48
    };
}

