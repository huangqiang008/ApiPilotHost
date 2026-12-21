using System.Net;
using System.Security.Claims;
using TestPilot.Api;
using Microsoft.Extensions.Configuration;

internal static class LanAccessChecks
{
    internal static async Task RunAsync()
    {
        static void Check(bool ok, string error) { if (!ok) throw new Exception(error); }
        TestPilotAccess Access(string address = "0.0.0.0", string? password = "fixture-password", string? published = null) => new(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ListenAddress"] = address, ["Port"] = "18080", ["TESTPILOT_ACCESS_PASSWORD"] = password, ["PublishedUrl"] = published }).Build());
        var access = Access();
        var settings = new TestPilotRuntimeSettings(new ConfigurationBuilder().Build());
        var token = new McpLanToken(settings);
        Check(access.LanEnabled && access.Port == 18080 && !Access("127.0.0.1", null).LanEnabled, "监听地址或默认本机行为错误");
        foreach (var invalid in new[] { "hostname", "8.8.8.8" })
        {
            try { Access(invalid); throw new Exception("错误监听地址未拒绝"); } catch (ArgumentException) { }
        }
        foreach (var password in new[] { "1", " ", new string('a', 1025) })
        {
            var configured = Access(password: password);
            Check(configured.Authenticate("admin", password) is not null, "启动密码不应限制长度或字符组合");
            Check(configured.Authenticate("admin", password + "x") is null, "错误密码被接受");
        }
        Check(TestPilotAccess.IsLoopback(IPAddress.Parse("::ffff:127.0.0.1")), "未识别映射回环地址");
        Check(TestPilotAccess.IsLanAddress(IPAddress.Parse("192.168.1.20")) && TestPilotAccess.IsLanAddress(IPAddress.Parse("fd00::1")) && !TestPilotAccess.IsLanAddress(IPAddress.Parse("8.8.8.8")), "局域网范围检查错误");
        DefaultHttpContext Context(string remote = "192.168.1.20", string host = "192.168.1.10:18080", string path = "/api/testpilot/workspace", bool authenticated = false)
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
            await new WorkspaceAccessMiddleware(_ => { called = true; return Task.CompletedTask; }, access, token).InvokeAsync(context);
            return called;
        }
        foreach (var password in new string?[] { null, "" })
        {
            access = Access(password: password);
            Check(!await Allowed(Context(path: "/")) && !await Allowed(Context()) && !await Allowed(Context(path: "/js/app.js")), "未初始化时错误放行工作台");
            Check(!await Allowed(Context(remote: "127.0.0.1", host: "localhost:18080")), "本机未登录可访问工作台");
            Check(await Allowed(Context(path: "/access/session")), "无法读取初始化状态");
            Check(!await Allowed(Context(remote: "8.8.8.8")) && !await Allowed(Context(path: "/api/testpilot/mcp")), "未初始化时放行了公网或MCP");
        }
        access = Access();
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
        Check(!await Allowed(Context(path: "/api/testpilot/mcp", authenticated: true)), "LAN登录后可调用MCP");
        Check(!await Allowed(Context(path: "/api/apiverify/mcp", authenticated: true)), "LAN可通过旧路径调用MCP");
        remote = Context(path: "/api/apiverify/mcp/config", authenticated: true);remote.Request.Method = "PUT";
        Check(await Allowed(remote), "已登录的局域网用户无法通过旧路径管理 MCP");
        remote = Context(path: "/api/testpilot/mcp/config", authenticated: true);remote.Request.Method = "PUT";
        Check(await Allowed(remote), "已登录的局域网用户无法管理 MCP");
        remote = Context(path: "/api/testpilot/mcp/config");remote.Request.Method = "PUT";
        Check(!await Allowed(remote) && remote.Response.StatusCode == 401, "未登录即可管理 MCP");
        Check(await Allowed(Context(path: "/api/testpilot/mcp/config", authenticated: true)), "LAN无法读取MCP状态");
        var mcp = Context(remote: "127.0.0.1", host: "localhost:18080", path: "/api/testpilot/mcp");
        mcp.Request.Method = "POST";
        Check(await Allowed(mcp), "原本机MCP被破坏");
        var secret = token.GetOrCreate();
        Check(File.ReadAllText(Path.Combine(settings.ProjectDataRoot, "mcp-lan.key")) == secret, "MCP 密钥未按原文保存");
        Check(new McpLanToken(settings).GetOrCreate() == secret, "重启后密钥未保留");
        foreach (var path in new[] { "/api/testpilot/mcp", "/api/apiverify/mcp", "/api/testpilot/mcp/" })
        {
            var sameMachine = Context(remote: "192.168.1.10", path: path);
            sameMachine.Request.Method = "POST";
            Check(await Allowed(sameMachine), "本机不能通过自身网卡 IP 调用 MCP");
            var otherMachine = Context(path: path, authenticated: true);
            otherMachine.Request.Method = "POST";
            Check(!await Allowed(otherMachine) && otherMachine.Response.StatusCode == 401, "网页登录代替了 MCP 密钥");
            var peer = Context(path: path);
            peer.Request.Method = "POST";
            peer.Request.Headers.Authorization = "Bearer " + new string('0', 64);
            Check(!await Allowed(peer), "无效密钥被接受");
            peer.Request.Headers.Authorization = "Bearer " + secret;
            Check(await Allowed(peer), "携带密钥的局域网客户端无法访问");
            peer.Request.Headers.Origin = "http://external.invalid";
            Check(!await Allowed(peer), "密钥绕过了来源限制");
            peer.Request.Headers.Remove("Origin");
            peer.Connection.RemoteIpAddress = IPAddress.Parse("8.8.8.8");
            Check(!await Allowed(peer), "密钥绕过了局域网限制");
        }
        remote.Request.Headers.Authorization = "Bearer " + secret;
        Check(!await Allowed(remote), "MCP 密钥不应允许修改工作台配置");
        token.Revoke();
        Check(token.GetOrCreate() != secret, "关闭后重新启用复用了旧密钥");
        token.Revoke();
        Check(McpEndpoint.IsAllowed(new Uri("http://192.168.1.99/mcp")) &&
            !McpEndpoint.IsAllowed(new Uri("https://8.8.8.8/mcp")), "桥接地址范围错误");
        Check(McpEndpoint.Resolve(IPAddress.Parse("192.168.1.10"), 18080) == "http://192.168.1.10:18080/api/testpilot/mcp", "未使用指定的部署 IP");
        Check(McpEndpoint.Resolve(IPAddress.Loopback, 18080) == "http://127.0.0.1:18080/api/testpilot/mcp", "回环监听地址错误");
        var localOnly = Context();await new WorkspaceAccessMiddleware(_ => throw new Exception("本机模式放行LAN"), Access("127.0.0.1", null), token).InvokeAsync(localOnly);
        Check(localOnly.Response.StatusCode == 403, "本机模式未拒绝LAN");
        const string published = "http://192.168.1.99:8001";
        foreach (var invalid in new[] { "http://8.8.8.8", "http://localhost", "https://192.168.1.99", published + "/path", published + "?q=1" })
        {
            try { Access(published: invalid); throw new Exception("无效的宿主机地址未拒绝"); } catch (ArgumentException) { }
        }
        access = Access(published: published);
        var mapped = Context(host: "192.168.1.99:8001", authenticated: true);
        mapped.Connection.LocalIpAddress = IPAddress.Parse("172.18.0.2");
        mapped.Request.Headers.Origin = published;
        Check(await Allowed(mapped), "容器映射地址无法访问");
        var config = new McpConfigurationService(new McpRepository(new TestPilotStore(settings)), access, token);
        Check(config.GetEndpoint(mapped.Connection) == published + "/api/testpilot/mcp", "容器 MCP 地址未使用映射端口");
        mapped.Request.Headers.Origin = "http://192.168.1.99:18080";
        Check(!await Allowed(mapped), "容器映射未检查来源");
        Check(!await Allowed(Context(host: "192.168.1.99:18080", authenticated: true)), "错误映射端口被接受");
        Check(!await Allowed(Context(remote: "8.8.8.8", host: "192.168.1.99:8001", authenticated: true)), "映射地址放行公网客户端");
        var mappedMcp = Context(host: "192.168.1.99:8001", path: "/api/testpilot/mcp", authenticated: true);
        mappedMcp.Request.Method = "POST";
        Check(!await Allowed(mappedMcp) && mappedMcp.Response.StatusCode == 401, "容器映射绕过了 MCP 密钥");
        Console.WriteLine("PASS: LAN sign-in, local compatibility, remote MCP authentication, revocation and private-network/Host/origin checks. No network requests.");
    }
}
