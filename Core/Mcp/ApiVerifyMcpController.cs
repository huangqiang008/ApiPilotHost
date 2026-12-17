using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    /// <summary>
    /// 处理标准 MCP JSON-RPC initialize、tools/list 和 tools/call 消息。
    /// </summary>
    [HttpPost("mcp")]
    [RequestSizeLimit(MaxJsonDocumentBytes)]
    public async Task<IActionResult> Mcp([FromBody] JsonElement request, CancellationToken cancellationToken)
    {
        if (!ApiVerifyAccess.IsLoopback(HttpContext.Connection.RemoteIpAddress)) return Unauthorized();

        if (!await store.McpEnabledAsync(cancellationToken))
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
                    serverInfo = new { name = "apiverify-local", version = "1.0.0" },
                    instructions = "本机 API 集成测试工作台 MCP，不生成单元测试。访问受当前 OpenAPI API 库和用户批准的环境限制。先检查并编辑执行计划，再显式调用 apiverify_execute_plan 执行。"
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
            logger.LogWarning(exception, "ApiVerify MCP method {Method} failed", method);
            // 工具业务错误通过成功的 JSON-RPC 响应携带 isError。调用端应同时检查协议错误和工具执行结果。
            if (method == "tools/call")
                return JsonRpcOk(id, new { isError = true, content = new[] { new { type = "text", text = exception.Message } } });
            return JsonRpcError(id, -32603, "MCP 请求处理失败。");
        }
    }

    /// <summary>从 tools/call 提取名称和参数，统一生成文本与结构化两种结果，兼容不同 MCP 客户端。</summary>
    private async Task<IActionResult> CallToolAsync(JsonElement? id, JsonElement parameters, CancellationToken cancellationToken)
    {
        var name = parameters.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
        var arguments = parameters.TryGetProperty("arguments", out var argumentElement) && argumentElement.ValueKind == JsonValueKind.Object
            ? argumentElement
            : JsonSerializer.SerializeToElement(new { });
        object? result = await CompactToolAsync(name ?? "", arguments, cancellationToken);
        return JsonRpcOk(id, new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(result, JsonOptions) } }, structuredContent = result, isError = false });
    }

    private IActionResult JsonRpcOk(JsonElement? id, object result) =>
        new JsonResult(new { jsonrpc = "2.0", id = id is null ? null : JsonNode.Parse(id.Value.GetRawText()), result });

    private IActionResult JsonRpcError(JsonElement? id, int code, string message) =>
        new JsonResult(new { jsonrpc = "2.0", id = id is null ? null : JsonNode.Parse(id.Value.GetRawText()), error = new { code, message } });

    private IActionResult McpAccepted() => StatusCode(StatusCodes.Status202Accepted);
}
