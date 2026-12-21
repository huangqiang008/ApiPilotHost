using System.Text.Json;

namespace TestPilot.Api.Services.Mcp;

internal sealed class McpService(McpToolDispatcher dispatcher, ILogger<McpService> logger) : IMcpService
{
    // MCP initialize 版本协商规则见 https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle#version-negotiation
    // 默认值由 TestPilot 选择。客户端请求已支持的版本时原样返回。
    private const string DefaultProtocolVersion = "2025-11-25";
    private static readonly string[] SupportedProtocolVersions =
        ["2024-11-05", "2025-03-26", "2025-06-18", DefaultProtocolVersion];

    public async Task<JsonRpcResponse?> HandleAsync(JsonElement request, CancellationToken cancellationToken)
    {
        if (request.ValueKind != JsonValueKind.Object) return JsonRpcError(null, -32600, "JSON-RPC 请求必须是对象。");
        var id = request.TryGetProperty("id", out var idValue) ? idValue.Clone() : (JsonElement?)null;
        var method = request.TryGetProperty("method", out var methodValue) && methodValue.ValueKind == JsonValueKind.String ? methodValue.GetString() : null;
        var parameters = request.TryGetProperty("params", out var paramsValue) && paramsValue.ValueKind == JsonValueKind.Object
            ? paramsValue
            : default;

        try
        {
            return method switch
            {
                "initialize" => JsonRpcOk(id, new
                {
                    protocolVersion = ProtocolVersion(parameters),
                    capabilities = new { tools = new { listChanged = false } },
                    serverInfo = new { name = "testpilot", version = "1.0.0" },
                    instructions = "TestPilot API 集成测试工作台 MCP，不生成单元测试。先用 testpilot_list_projects 确认项目，后续操作传同一 project_id。只使用目标项目的 API 库和用户批准的环境。先检查并编辑执行计划，再显式调用 testpilot_execute_plan 执行。"
                }),
                "notifications/initialized" => null,
                "ping" => JsonRpcOk(id, new { }),
                "tools/list" => JsonRpcOk(id, new { tools = ToolCatalog.GetMcpTools() }),
                "tools/call" => await CallToolAsync(id, parameters, cancellationToken),
                _ => JsonRpcError(id, -32601, $"未知 JSON-RPC method：{method}")
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            if (exception is BusinessException or ArgumentException or KeyNotFoundException or InvalidOperationException or JsonException)
                logger.LogWarning(exception, "TestPilot MCP method {Method} failed", method);
            else
                logger.LogError(exception, "TestPilot MCP method {Method} failed", method);
            // 工具业务错误通过成功的 JSON-RPC 响应携带 isError。调用端应同时检查协议错误和工具执行结果。
            if (method == "tools/call")
                return JsonRpcOk(id, new { isError = true, content = new[] { new { type = "text", text = exception.Message } } });
            return JsonRpcError(id, -32603, "MCP 请求处理失败。");
        }
    }

    private static string ProtocolVersion(JsonElement parameters)
    {
        var version = parameters.ValueKind == JsonValueKind.Object &&
            parameters.TryGetProperty("protocolVersion", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
        return version != null && SupportedProtocolVersions.Contains(version, StringComparer.Ordinal)
            ? version : DefaultProtocolVersion;
    }

    /// <summary>从 tools/call 提取名称和参数，统一生成文本与结构化两种结果，兼容不同 MCP 客户端。</summary>
    private async Task<JsonRpcResponse> CallToolAsync(JsonElement? id, JsonElement parameters, CancellationToken cancellationToken)
    {
        var name = parameters.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
        var arguments = parameters.TryGetProperty("arguments", out var argumentElement) && argumentElement.ValueKind == JsonValueKind.Object
            ? argumentElement
            : JsonSerializer.SerializeToElement(new { });
        object? result = await dispatcher.DispatchAsync(name ?? "", arguments, cancellationToken);
        return JsonRpcOk(id, new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(result, ContractJson.Options) } }, structuredContent = result, isError = false });
    }

    private static JsonRpcResponse JsonRpcOk(JsonElement? id, object result) => new(id, result, null);
    private static JsonRpcResponse JsonRpcError(JsonElement? id, int code, string message) => new(id, null, new(code, message));
}
