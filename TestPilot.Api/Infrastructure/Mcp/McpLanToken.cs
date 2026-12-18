using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace TestPilot.Api.Infrastructure.Mcp;

/// <summary>局域网客户端共用独立的随机密钥。仅登录后生成配置时签发，关闭 MCP 时撤销。</summary>
internal sealed class McpLanToken(TestPilotRuntimeSettings settings, IDataProtectionProvider provider)
{
    private readonly IDataProtector protector = provider.CreateProtector("TestPilot.Mcp.Lan.v1");
    private readonly string path = Path.Combine(settings.ProjectDataRoot, "mcp-lan.key");
    private readonly object sync = new();
    private string? token;

    public string GetOrCreate()
    {
        lock (sync)
        {
            if (Read() is { } existing) return existing;
            var value = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            Directory.CreateDirectory(settings.ProjectDataRoot);
            var temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temporary, protector.Protect(value));
                File.Move(temporary, path, overwrite: true);
                return token = value;
            }
            finally { File.Delete(temporary); }
        }
    }

    public void Revoke()
    {
        lock (sync)
        {
            token = null;
            File.Delete(path);
        }
    }

    private string? Read()
    {
        if (token is not null || !File.Exists(path)) return token;
        try { return token = protector.Unprotect(File.ReadAllText(path)); }
        catch (CryptographicException) { return null; }
    }

    public bool Allows(HttpContext context, TestPilotAccess access)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (header.Length == 0) return TestPilotAccess.IsLocalMcpClient(context.Connection);
        if (access.SetupRequired || !access.IsLanClient(context) ||
            !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
        lock (sync)
        {
            return Read() is { } expected && header.Length == expected.Length + 7 &&
                CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header[7..]), Encoding.UTF8.GetBytes(expected));
        }
    }
}
