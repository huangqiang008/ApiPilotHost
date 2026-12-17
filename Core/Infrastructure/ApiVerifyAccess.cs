using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace FarmPaperlessService.ApiVerify;

/// <summary>工作台监听地址与局域网登录；MCP始终只接受回环连接。</summary>
internal sealed class ApiVerifyAccess
{
    internal const string Scheme = "ApiVerifyAccess";
    private const string VersionClaim = "apiverify_password_version";
    private readonly byte[] passwordHash;
    private readonly ApiVerifyRuntimeSettings settings;
    private readonly HashSet<string> loginAssets = new(StringComparer.Ordinal);
    internal IPAddress ListenAddress { get; }
    internal int Port { get; }
    internal bool LanEnabled => !IPAddress.IsLoopback(ListenAddress);

    internal ApiVerifyAccess(IConfiguration configuration, ApiVerifyRuntimeSettings? settings = null, string? webRoot = null)
    {
        this.settings = settings ?? new ApiVerifyRuntimeSettings(configuration);
        if (!IPAddress.TryParse(configuration["ListenAddress"] ?? "127.0.0.1", out var address))
            throw new ArgumentException("ListenAddress须为IP地址，例如127.0.0.1、0.0.0.0或本机局域网IP。");
        ListenAddress = Normalize(address);
        Port = configuration.GetValue("Port", 17881);
        if (Port is < 1 or > 65535) throw new ArgumentException("Port须为1–65535。");
        if (!IPAddress.IsLoopback(ListenAddress) && !ListenAddress.Equals(IPAddress.Any) && !ListenAddress.Equals(IPAddress.IPv6Any) && !IsLanAddress(ListenAddress))
            throw new ArgumentException("仅支持本机或局域网监听地址。");
        var password = configuration["APIVERIFY_ACCESS_PASSWORD"] ?? "";
        if (LanEnabled && (password.Length is < 8 or > 1024 || string.IsNullOrWhiteSpace(password)))
            throw new ArgumentException("开启局域网访问须设置8–1024位的APIVERIFY_ACCESS_PASSWORD，或通过启动脚本隐藏输入密码。");
        passwordHash = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        if (LanEnabled && webRoot is not null) LoadLoginAssets(webRoot);
    }

    private sealed record ViteChunk(string File, string[]? Imports, string[]? Css);

    /// <summary>启动时只收集登录页静态引用的共享脚本和样式。原版 wwwroot 没有清单，沿用固定路径。</summary>
    private void LoadLoginAssets(string webRoot)
    {
        var path = Path.Combine(webRoot, ".vite", "manifest.json");
        if (!File.Exists(path)) return;
        using var stream = File.OpenRead(path);
        var chunks = JsonSerializer.Deserialize<Dictionary<string, ViteChunk>>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Vite 构建清单为空。");
        var visited = new HashSet<string>(StringComparer.Ordinal);
        Visit("login.html");

        void Visit(string key)
        {
            if (!visited.Add(key)) return;
            if (!chunks.TryGetValue(key, out var chunk))
                throw new InvalidDataException($"Vite 构建清单缺少登录依赖 {key}。");
            AddAsset(chunk.File);
            foreach (var css in chunk.Css ?? []) AddAsset(css);
            foreach (var import in chunk.Imports ?? []) Visit(import);
        }

        // 清单只能补充 assets 下的静态文件，不能放行工作台入口或 API。
        void AddAsset(string file)
        {
            if (file.StartsWith("assets/", StringComparison.Ordinal) && file == "assets/" + Path.GetFileName(file)
                && Path.GetExtension(file) is ".js" or ".css")
                loginAssets.Add("/" + file);
        }
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    internal static bool IsLoopback(IPAddress? address) => address is not null && IPAddress.IsLoopback(Normalize(address));

    internal static bool IsLanAddress(IPAddress address)
    {
        address = Normalize(address);
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4
            ? bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 169 && bytes[1] == 254
            : address.IsIPv6LinkLocal || (bytes[0] & 0xfe) == 0xfc;
    }

    /// <summary>校验浏览器提供的 Origin。没有该头的本机客户端仍要经过主机名和连接地址检查。</summary>
    internal static bool SameOrigin(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(origin)) return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var parsed) &&
            parsed.Scheme.Equals(request.Scheme, StringComparison.OrdinalIgnoreCase) &&
            parsed.Host.Equals(request.Host.Host, StringComparison.OrdinalIgnoreCase) &&
            parsed.Port == (request.Host.Port ?? (request.IsHttps ? 443 : 80)) && parsed.AbsolutePath == "/" &&
            string.IsNullOrEmpty(parsed.UserInfo) && string.IsNullOrEmpty(parsed.Query) && string.IsNullOrEmpty(parsed.Fragment);
    }

    private bool AllowedHost(HttpContext context)
    {
        var host = context.Request.Host.Host.Trim('[', ']');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return IsLoopback(context.Connection.RemoteIpAddress);
        if (!IPAddress.TryParse(host, out var address)) return false;
        address = Normalize(address);
        if (IPAddress.IsLoopback(address)) return IsLoopback(context.Connection.RemoteIpAddress);
        return LanEnabled && context.Connection.LocalIpAddress is { } local && address.Equals(Normalize(local)) && IsLanAddress(address);
    }

    /// <summary>配置工作台网页登录会话。会话有效期固定，密码变更后旧会话在下次校验时失效。</summary>
    internal void ConfigureCookie(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = "ApiVerify.Access";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromHours(settings.SessionHours);
        options.SlidingExpiration = false;
        options.Events.OnValidatePrincipal = context =>
        {
            if (context.Principal?.FindFirstValue(VersionClaim) != Convert.ToHexString(passwordHash)) context.RejectPrincipal();
            return Task.CompletedTask;
        };
    }

    /// <summary>统一处理工作台页面、静态资源和 API 的访问。回环调用免登录，局域网用户先完成网页登录。</summary>
    /// <remarks>未登录时访问首页跳转到登录页，接口请求则返回 JSON 错误，供前端 request 统一处理。</remarks>
    internal async Task HandleAsync(HttpContext context, RequestDelegate next)
    {
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; script-src 'self'; frame-ancestors 'none'";
        context.Response.Headers.CacheControl = "no-store";
        if (!AllowedHost(context) || !SameOrigin(context.Request) || context.Request.Headers["Sec-Fetch-Site"] == "cross-site")
        { await Error(context, 403, "请求地址或来源不符合工作台访问策略。"); return; }
        if (IsLoopback(context.Connection.RemoteIpAddress)) { await next(context); return; }
        if (!LanEnabled || context.Connection.RemoteIpAddress is not { } remote || !IsLanAddress(remote))
        { await Error(context, 403, "工作台仅接受本机或已开启的局域网连接。"); return; }
        var path = context.Request.Path;
        // 已登录网页需要读取 MCP 启用状态来渲染菜单。连接管理和工具调用仍限定为本机操作。
        if (path.StartsWithSegments("/api/apiverify/mcp") && !(path == "/api/apiverify/mcp/config" && HttpMethods.IsGet(context.Request.Method)))
        { await Error(context, 403, "MCP工具调用及连接设置仅允许本机操作。"); return; }
        if (path == "/login.html" || path == "/js/login.js" || path == "/css/app.css" || path == "/access/login"
            || (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) && loginAssets.Contains(path.Value ?? ""))
        { await next(context); return; }
        if (context.User.Identity?.IsAuthenticated != true)
        {
            if (HttpMethods.IsGet(context.Request.Method) && path == "/") context.Response.Redirect("/login.html");
            else await Error(context, 401, "请先使用工作台访问密码登录。");
            return;
        }
        await next(context);
    }

    /// <summary>验证工作台访问密码并签发登录 Cookie。该身份只用于访问工作台，业务步骤的执行角色由所选环境提供。</summary>
    internal async Task<IResult> LoginAsync(HttpContext context)
    {
        if (!LanEnabled) return Results.BadRequest(new { error = "当前为仅本机访问模式，无需登录。" });
        if (!context.Request.HasJsonContentType() || context.Request.ContentLength is > 2048)
            return Results.BadRequest(new { error = "登录请求须为有效JSON。" });
        context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize = 2048;
        LoginRequest? input;
        try { input = await context.Request.ReadFromJsonAsync<LoginRequest>(context.RequestAborted); }
        catch (Exception e) when (e is System.Text.Json.JsonException or BadHttpRequestException)
        { return Results.BadRequest(new { error = "登录请求无效。" }); }
        if (input?.Password is null || input.Password.Length > 1024 || !CryptographicOperations.FixedTimeEquals(passwordHash, SHA256.HashData(Encoding.UTF8.GetBytes(input.Password))))
            return Results.Json(new { error = "访问密码错误。" }, statusCode: 401);
        var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "局域网用户"), new Claim(VersionClaim, Convert.ToHexString(passwordHash)) }, Scheme);
        await context.SignInAsync(Scheme, new ClaimsPrincipal(identity));
        return Results.Ok(new { authenticated = true });
    }

    private static async Task Error(HttpContext context, int status, string message)
    { context.Response.StatusCode = status; await context.Response.WriteAsJsonAsync(new { error = message }); }

    private sealed record LoginRequest(string? Password);
}
