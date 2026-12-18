namespace TestPilot.Api.Middlewares;

internal sealed class WorkspaceAccessMiddleware(RequestDelegate next, TestPilotAccess access, McpLanToken mcpToken)
{
    /// <summary>网页和连接设置使用登录会话，MCP 消息入口单独认证。</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; script-src 'self'; frame-ancestors 'none'";
        context.Response.Headers.CacheControl = "no-store";
        if (!access.AllowedHost(context) || !TestPilotAccess.SameOrigin(context.Request) || context.Request.Headers["Sec-Fetch-Site"] == "cross-site")
        { await Error(context, 403, "请求地址或来源不符合工作台访问策略。"); return; }
        var local = TestPilotAccess.IsLoopback(context.Connection.RemoteIpAddress);
        if (!local && !access.IsLanClient(context))
        { await Error(context, 403, "工作台仅接受本机或已开启的局域网连接。"); return; }
        var path = context.Request.Path;
        var mcp = path.StartsWithSegments("/api/testpilot/mcp", out var rest) ||
                  path.StartsWithSegments("/api/apiverify/mcp", out rest);
        if (mcp && (!rest.HasValue || rest == "/"))
        {
            if (!HttpMethods.IsPost(context.Request.Method))
            {
                context.Response.Headers.Allow = "POST";
                context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
                return;
            }
            if (!mcpToken.Allows(context, access))
            {
                context.Response.Headers.WWWAuthenticate = "Bearer";
                await Error(context, 401, "请使用工作台生成的局域网 MCP 连接密钥。");
                return;
            }
            await next(context);
            return;
        }

        var read = HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method);
        var loginPage = read && (path == "/login.html" || path == "/js/login.js" ||
            path == "/access/session" || access.IsLoginAsset(path.Value ?? ""));
        var loginAction = HttpMethods.IsPost(context.Request.Method) && (path == "/access/login" || path == "/access/setup");
        if (loginPage || loginAction)
        { await next(context); return; }
        if (access.NeedsLogin(context))
        {
            if (HttpMethods.IsGet(context.Request.Method) && (path == "/" || path == "/index.html")) context.Response.Redirect("/login.html");
            else await Error(context, 401, "请先登录工作台。");
            return;
        }
        await next(context);
    }

    private static async Task Error(HttpContext context, int status, string message)
    { context.Response.StatusCode = status; await context.Response.WriteAsJsonAsync(new ErrorDto(message)); }

}
