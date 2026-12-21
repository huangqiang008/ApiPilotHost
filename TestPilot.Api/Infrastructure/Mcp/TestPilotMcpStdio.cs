using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Infrastructure.Mcp;

/// <summary>
/// MCP Server 的独立 stdio 传输桥接；stdio 输出只包含 JSON-RPC 行。
/// </summary>
public static class TestPilotMcpStdio
{
    private const int MaxLineBytes = 2_000_000;

    /// <summary>
    /// 将客户端 stdin/stdout 上的 JSON-RPC 消息转发到本机或局域网 MCP 地址。
    /// </summary>
    public static async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var endpoint = Environment.GetEnvironmentVariable("TESTPILOT_MCP_URL") ??
            Environment.GetEnvironmentVariable("API_VERIFY_MCP_URL") ??
            Environment.GetEnvironmentVariable("API_PILOT_MCP_URL");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) || !McpEndpoint.IsAllowed(uri))
        {
            await WriteErrorAsync(null, "TESTPILOT_MCP_URL 必须使用回环地址或局域网 IP，且不能包含凭据、查询参数或片段。");
            return;
        }

        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var token = Environment.GetEnvironmentVariable("TESTPILOT_MCP_TOKEN");
        if (!uri.IsLoopback && !string.IsNullOrWhiteSpace(token))
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        var input = Console.OpenStandardInput();
        var output = Console.OpenStandardOutput();
        // 以换行符划分消息。一次读取可能包含多行，也可能在一个中文字符中间截断，因此收齐一行后才解码。
        var buffer = new List<byte>();
        var discard = false;
        var chunk = new byte[4096];

        while (!cancellationToken.IsCancellationRequested)
        {
            var count = await input.ReadAsync(chunk.AsMemory(), cancellationToken);
            if (count == 0) break;
            for (var index = 0; index < count; index++)
            {
                if (discard)
                {
                    if (chunk[index] == (byte)'\n') discard = false;
                    continue;
                }
                if (chunk[index] != (byte)'\n')
                {
                    buffer.Add(chunk[index]);
                    if (buffer.Count > MaxLineBytes)
                    {
                        buffer.Clear();
                        discard = true;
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
                        toolName.GetString() is "testpilot_complete_descriptions" or "apiverify_complete_descriptions";
                    if (rpcMethod.ValueKind == JsonValueKind.String && rpcMethod.GetString() == "tools/call")
                        line = await PrepareLocalScanAsync(rpc.RootElement, line, cancellationToken);
                    // 补说明可能需要构建并扫描源码，桥接层对该工具不设普通调用的两分钟时限。
                    if (!isDescriptionBatch) requestTimeout.CancelAfter(TimeSpan.FromMinutes(2));
                    using var message = new HttpRequestMessage(HttpMethod.Post, uri);
                    message.Content = new StringContent(line, Encoding.UTF8, "application/json");
                    using var response = await client.SendAsync(message, requestTimeout.Token);
                    if (!response.IsSuccessStatusCode)
                    {
                        await WriteErrorAsync(id, $"MCP 服务拒绝请求：HTTP {(int)response.StatusCode}。请检查启用状态和局域网连接密钥。", output);
                        continue;
                    }
                    var body = await response.Content.ReadAsStringAsync(requestTimeout.Token);
                    // 初始化通知可能只收到空响应。标准输出只写实际返回的 JSON-RPC 消息。
                    if (!string.IsNullOrWhiteSpace(body)) await WriteLineAsync(output, body);
                }
                catch (Exception exception)
                {
                    await WriteErrorAsync(ExtractId(line), "MCP 请求失败：" + exception.Message, output);
                }
            }
        }
    }

    // 只构建本地调用方显式指定的项目，绝不从远端响应或已保存的绑定获取构建路径。
    private static async Task<string> PrepareLocalScanAsync(JsonElement rpc, string line, CancellationToken ct)
    {
        if (!rpc.TryGetProperty("params", out var p) || !p.TryGetProperty("name", out var name) ||
            name.GetString() is not ("testpilot_scan_apis" or "apiverify_scan_apis") ||
            !p.TryGetProperty("arguments", out var args) || !args.TryGetProperty("action", out var action) ||
            action.GetString() != "preview" || args.TryGetProperty("openapi", out _) ||
            !args.TryGetProperty("source_mode", out var mode) || mode.GetString() != "client")
            return line;

        if (!args.TryGetProperty("source_path", out var path) || string.IsNullOrWhiteSpace(path.GetString()) ||
            !Path.IsPathFullyQualified(path.GetString()!))
            throw new ArgumentException("本地构建请显式传入可信的 source_path 绝对路径。");
        var source = path.GetString()!;
        var files = TestPilotProjectScanner.FindWebProjects(source);
        if (files.Count != 1)
            throw new ArgumentException("请逐个指定 Web 项目文件并分别预览：" + string.Join("、", files));
        using var doc = await TestPilotProjectScanner.ScanSourceAsync(source, files[0], ct);
        var request = JsonNode.Parse(line)!;
        request["params"]!["arguments"]!["openapi"] = JsonValue.Create(doc.RootElement);
        var enriched = request.ToJsonString(ContractJson.Options);
        if (Encoding.UTF8.GetByteCount(enriched) > MaxLineBytes)
            throw new ArgumentException("本地 OpenAPI 超过 MCP 的 2 MB 请求限制，请精简示例后提交完整契约。");
        return enriched;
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
