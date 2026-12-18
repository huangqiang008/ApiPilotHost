using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.Memory;

namespace TestPilot.Api.Services.Access;

/// <summary>浏览器仅保存随机会话号，登录票据随退出、到期或服务重启失效。</summary>
internal sealed class LoginSessions : ISecureDataFormat<AuthenticationTicket>
{
    private readonly MemoryCache tickets = new(new MemoryCacheOptions());
    private sealed record Session(string? Purpose, byte[] Ticket);

    public string Protect(AuthenticationTicket data) => Protect(data, null);

    public string Protect(AuthenticationTicket data, string? purpose)
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var expires = data.Properties.ExpiresUtc ?? throw new InvalidOperationException("登录票据缺少有效期。");
        tickets.Set(id, new Session(purpose, TicketSerializer.Default.Serialize(data)), expires);
        return id;
    }

    public AuthenticationTicket? Unprotect(string? id) => Unprotect(id, null);

    public AuthenticationTicket? Unprotect(string? id, string? purpose) =>
        id is { Length: 64 } && tickets.TryGetValue(id, out Session? session) && session != null && session.Purpose == purpose
            ? TicketSerializer.Default.Deserialize(session.Ticket) : null;

    public void Remove(string? id)
    {
        if (id != null) tickets.Remove(id);
    }
}
