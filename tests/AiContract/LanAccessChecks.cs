using System.Net;
using System.Security.Claims;
using FarmPaperlessService.ApiVerify;
using Microsoft.Extensions.Configuration;

internal static class LanAccessChecks
{
    internal static async Task RunAsync()
    {
        static void Check(bool ok, string error) { if (!ok) throw new Exception(error); }
        ApiVerifyAccess Access(string address = "0.0.0.0", string? password = "fixture-password") => new(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ListenAddress"] = address, ["Port"] = "18080", ["APIVERIFY_ACCESS_PASSWORD"] = password }).Build());
        var access = Access();
        Check(access.LanEnabled && access.Port == 18080 && !Access("127.0.0.1", null).LanEnabled, "监听地址或默认本机行为错误");
        foreach (var invalid in new[] { "hostname", "8.8.8.8" })
        {
            try { Access(invalid); throw new Exception("错误监听地址未拒绝"); } catch (ArgumentException) { }
        }
        try { Access(password: null); throw new Exception("无密码仍开启LAN"); } catch (ArgumentException) { }
        Check(ApiVerifyAccess.IsLoopback(IPAddress.Parse("::ffff:127.0.0.1")), "未识别映射回环地址");
        Check(ApiVerifyAccess.IsLanAddress(IPAddress.Parse("192.168.1.20")) && ApiVerifyAccess.IsLanAddress(IPAddress.Parse("fd00::1")) && !ApiVerifyAccess.IsLanAddress(IPAddress.Parse("8.8.8.8")), "局域网范围检查错误");
        DefaultHttpContext Context(string remote = "192.168.1.20", string host = "192.168.1.10:18080", string path = "/api/apiverify/workspace", bool authenticated = false)
        {
            var context = new DefaultHttpContext();
            context.Connection.RemoteIpAddress = IPAddress.Parse(remote); context.Connection.LocalIpAddress = IPAddress.Parse("192.168.1.10");
            context.Request.Host = new HostString(host); context.Request.Scheme = "http"; context.Request.Path = path; context.Request.Method = "GET";
            context.Response.Body = new MemoryStream();
            if (authenticated) context.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "fixture") }, "fixture"));
            return context;
        }
        async Task<bool> Allowed(DefaultHttpContext context)
        {
            var called = false;
            await access.HandleAsync(context, _ => { called = true; return Task.CompletedTask; });
            return called;
        }
        var remote = Context();Check(!await Allowed(remote) && remote.Response.StatusCode == 401, "未登录LAN可读工作区");
        remote = Context(path: "/");Check(!await Allowed(remote) && remote.Response.Headers.Location == "/login.html", "未登录网页未跳转登录");
        Check(await Allowed(Context(path: "/login.html")), "登录页被阻止");
        Check(await Allowed(Context(authenticated: true)), "已登录LAN不能访问工作区");
        Check(!await Allowed(Context(remote: "8.8.8.8", authenticated: true)), "公网客户端可以访问");
        Check(!await Allowed(Context(host: "external.invalid:18080", authenticated: true)), "任意Host被接受");
        Check(!await Allowed(Context(host: "192.168.1.99:18080", authenticated: true)), "其他IP的Host被接受");
        remote = Context(authenticated: true);remote.Request.Headers.Origin = "http://192.168.1.10:18080";
        Check(await Allowed(remote), "同源LAN被拒绝");
        remote.Request.Headers.Origin = "http://192.168.1.10:18081";Check(!await Allowed(remote), "不同端口来源未拦截");
        remote.Request.Headers.Origin = "https://192.168.1.10:18080";Check(!await Allowed(remote), "不同协议来源未拦截");
        remote.Request.Headers.Remove("Origin");remote.Request.Headers["Sec-Fetch-Site"] = "cross-site";Check(!await Allowed(remote), "跨站请求未拦截");
        Check(!await Allowed(Context(path: "/api/apiverify/mcp", authenticated: true)), "LAN登录后可调用MCP");
        remote = Context(path: "/api/apiverify/mcp/config", authenticated: true);remote.Request.Method = "PUT";
        Check(!await Allowed(remote), "LAN可修改MCP配置");
        Check(await Allowed(Context(path: "/api/apiverify/mcp/config", authenticated: true)), "LAN无法读取MCP状态");
        Check(await Allowed(Context(remote: "127.0.0.1", host: "localhost:18080", path: "/api/apiverify/mcp")), "原本机MCP被破坏");
        var localOnly = Context();await Access("127.0.0.1", null).HandleAsync(localOnly, _ => throw new Exception("本机模式放行LAN"));
        Check(localOnly.Response.StatusCode == 403, "本机模式未拒绝LAN");
        Console.WriteLine("PASS: LAN configuration/password gate, local compatibility, authenticated access, private-network/Host/origin checks and loopback-only MCP. No network requests.");
    }
}
