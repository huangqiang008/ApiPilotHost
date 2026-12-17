using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    /// <summary>
    /// 读取 MCP 启用状态。
    /// </summary>
    [HttpGet("mcp/config")]
    public async Task<IActionResult> GetMcpConfiguration(CancellationToken cancellationToken)
    {
        var enabled = await store.McpEnabledAsync(cancellationToken);
        return Ok(new { enabled, endpoint = Url.Content("~/api/apiverify/mcp"), canManage = ApiVerifyAccess.IsLoopback(HttpContext.Connection.RemoteIpAddress) });
    }

    /// <summary>
    /// 启用或关闭本机 MCP 工具端点。
    /// </summary>
    [HttpPut("mcp/config")]
    public async Task<IActionResult> UpdateMcpConfiguration([FromBody] ApiVerifyMcpConfigurationRequest request, CancellationToken cancellationToken)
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
        var stdio = new { command = executable, args, env = new { API_VERIFY_MCP_URL = baseUrl + "/api/apiverify/mcp" } };
        var cursor = JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object> { ["apiverify-local"] = stdio } }, JsonOptions);
        var codex = $"[mcp_servers.apiverify-local]\ncommand = {JsonSerializer.Serialize(executable)}\nargs = {JsonSerializer.Serialize(args)}\n\n[mcp_servers.apiverify-local.env]\nAPI_VERIFY_MCP_URL = {JsonSerializer.Serialize(baseUrl + "/api/apiverify/mcp")}\n";
        return new { cursor, claude = cursor, codex };
    }
}

/// <summary>
/// MCP 本地 Server 的启用设置。
/// </summary>
public sealed class ApiVerifyMcpConfigurationRequest
{
    /// <summary>是否启用。</summary>
    public bool Enabled { get; set; }
    /// <summary>客户端可达的 loopback HTTP base URL。</summary>
    public string? BaseUrl { get; set; }
}
