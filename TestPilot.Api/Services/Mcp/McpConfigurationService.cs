using System.Text.Json;

namespace TestPilot.Api.Services.Mcp;

internal sealed class McpConfigurationService(IMcpRepository repository, TestPilotAccess access, McpLanToken token) : IMcpConfigurationService
{
    // 多网卡服务器优先返回浏览器实际访问的网卡，回环访问时沿用监听地址推断。
    public string GetEndpoint(ConnectionInfo connection)
    {
        if (access.PublishedUrl is { } url) return new Uri(url, "/api/testpilot/mcp").AbsoluteUri;
        var ip = connection.LocalIpAddress;
        if (ip?.IsIPv4MappedToIPv6 == true) ip = ip.MapToIPv4();
        return McpEndpoint.Resolve(ip is not null && TestPilotAccess.IsLanAddress(ip) ? ip : access.ListenAddress, access.Port);
    }

    public Task<bool> IsEnabledAsync(CancellationToken ct) => repository.IsEnabledAsync(ct);

    public async Task<McpConfigurationDto> UpdateAsync(TestPilotMcpConfigurationRequest request, ConnectionInfo connection, CancellationToken ct)
    {
        var enabled = await repository.SetEnabledAsync(request.Enabled, ct);
        if (!enabled)
        {
            token.Revoke();
            return new(false, null, null);
        }
        var endpoint = GetEndpoint(connection);
        var lan = access.LanEnabled && !new Uri(endpoint).IsLoopback
            ? CreateLanConfiguration(endpoint, token.GetOrCreate()) : null;
        var local = TestPilotAccess.IsLoopback(connection.RemoteIpAddress);
        return local ? new(true, CreateStdioConfiguration(endpoint), null, LanConfiguration: lan)
                     : new(true, lan, null, IsLan: true);
    }

    private static McpClientsDto CreateLanConfiguration(string endpoint, string secret)
    {
        var authorization = "Bearer " + secret;
        var codex = $"[mcp_servers.testpilot]\nurl = {JsonSerializer.Serialize(endpoint)}\nhttp_headers = {{ Authorization = {JsonSerializer.Serialize(authorization)} }}\n";
        var cursor = ClientJson(new { url = endpoint, headers = new { Authorization = authorization } });
        var claude = ClientJson(new { command = "TestPilot.Api", args = new[] { "--mcp-stdio" },
            env = new { TESTPILOT_MCP_URL = endpoint, TESTPILOT_MCP_TOKEN = secret } });
        return new(cursor, claude, codex);
    }

    // 保持环境变量和请求头的原始大小写，Linux 客户端区分环境变量大小写。
    private static string ClientJson(object server) => JsonSerializer.Serialize(new { mcpServers = new { testpilot = server } });

    private static McpClientsDto CreateStdioConfiguration(string endpoint)
    {
        var executable = Environment.ProcessPath ?? "dotnet";
        var assembly = System.Reflection.Assembly.GetEntryAssembly()?.Location ?? "";
        var args = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? new[] { assembly, "--mcp-stdio" }
            : new[] { "--mcp-stdio" };
        var stdio = new { command = executable, args, env = new { TESTPILOT_MCP_URL = endpoint } };
        var cursor = ClientJson(stdio);
        var codex = $"[mcp_servers.testpilot]\ncommand = {JsonSerializer.Serialize(executable)}\nargs = {JsonSerializer.Serialize(args)}\n\n[mcp_servers.testpilot.env]\nTESTPILOT_MCP_URL = {JsonSerializer.Serialize(endpoint)}\n";
        return new(cursor, cursor, codex);
    }
}
