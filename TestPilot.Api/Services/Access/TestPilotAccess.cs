using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace TestPilot.Api.Services.Access;

/// <summary>工作台登录和监听范围。</summary>
internal sealed class TestPilotAccess : IAccessService
{
    internal const string Scheme = "ApiVerifyAccess";
    private const string VersionClaim = "testpilot_password_version";
    private sealed record Account(string Username, string PasswordHash, string Version);
    private readonly PasswordHasher<string> hasher = new();
    private readonly string accountPath;
    private readonly object setupLock = new();
    private volatile Account? account;
    private readonly TestPilotRuntimeSettings settings;
    private readonly HashSet<string> loginAssets = new(StringComparer.Ordinal);
    internal IPAddress ListenAddress { get; }
    internal int Port { get; }
    internal Uri? PublishedUrl { get; }
    internal bool LanEnabled => !IPAddress.IsLoopback(ListenAddress);

    internal TestPilotAccess(IConfiguration configuration, TestPilotRuntimeSettings? settings = null, string? webRoot = null)
    {
        this.settings = settings ?? new TestPilotRuntimeSettings(configuration);
        if (!IPAddress.TryParse(configuration["ListenAddress"] ?? "127.0.0.1", out var address))
            throw new ArgumentException("ListenAddress须为IP地址，例如127.0.0.1、0.0.0.0或本机局域网IP。");
        ListenAddress = Normalize(address);
        Port = configuration.GetValue("Port", 17881);
        if (Port is < 1 or > 65535) throw new ArgumentException("Port须为1–65535。");
        if (!IPAddress.IsLoopback(ListenAddress) && !ListenAddress.Equals(IPAddress.Any) && !ListenAddress.Equals(IPAddress.IPv6Any) && !IsLanAddress(ListenAddress))
            throw new ArgumentException("仅支持本机或局域网监听地址。");
        // Docker 端口映射保留浏览器的 Host，连接的本地地址则是容器 IP。
        if (configuration["PublishedUrl"] is { Length: > 0 } url)
        {
            if (!LanEnabled || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttp || uri.Port < 1 || uri.AbsolutePath != "/" ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                !IPAddress.TryParse(uri.IdnHost, out var ip) || !IsLanAddress(ip))
                throw new ArgumentException("PublishedUrl 需要开启局域网监听并填写宿主机内网 HTTP 地址，例如 http://192.168.1.10:8001。");
            PublishedUrl = uri;
        }
        var password = configuration["TESTPILOT_ACCESS_PASSWORD"] ?? configuration["APIVERIFY_ACCESS_PASSWORD"];
        accountPath = Path.Combine(this.settings.ProjectDataRoot, "workspace-account.json");
        if (!string.IsNullOrEmpty(password))
        {
            account = CreateAccount("admin", password);
        }
        else if (File.Exists(accountPath))
        {
            account = JsonSerializer.Deserialize<Account>(File.ReadAllText(accountPath));
            if (account is null || string.IsNullOrWhiteSpace(account.Username) ||
                string.IsNullOrWhiteSpace(account.PasswordHash) || string.IsNullOrEmpty(account.Version))
                throw new InvalidDataException("工作台账号文件无效，请从备份恢复。");
        }
        if (webRoot is not null) LoadLoginAssets(webRoot);
    }

    private sealed record ViteChunk(string File, string[]? Imports, string[]? Css, string[]? Assets);

    /// <summary>启动时只收集登录页静态引用的共享脚本和样式和图标。</summary>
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
            foreach (var asset in chunk.Assets ?? []) AddAsset(asset);
            foreach (var css in chunk.Css ?? []) AddAsset(css);
            foreach (var import in chunk.Imports ?? []) Visit(import);
        }

        // 清单只能补充 assets 下的静态文件，不能放行工作台入口或 API。
        void AddAsset(string file)
        {
            if (file.StartsWith("assets/", StringComparison.Ordinal) && file == "assets/" + Path.GetFileName(file)
                && Path.GetExtension(file) is ".js" or ".css" or ".svg")
                loginAssets.Add("/" + file);
        }
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    internal static bool IsLoopback(IPAddress? address) => address is not null && IPAddress.IsLoopback(Normalize(address));

    // 本机通过自己的网卡地址调用 MCP 时，TCP 两端的 IP 相同。
    internal static bool IsLocalMcpClient(ConnectionInfo connection)
    {
        var remote = connection.RemoteIpAddress;
        return IsLoopback(remote) || (remote is not null && connection.LocalIpAddress is { } local &&
            IsLanAddress(local) && Normalize(remote).Equals(Normalize(local)));
    }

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

    internal bool AllowedHost(HttpContext context)
    {
        var host = context.Request.Host.Host.Trim('[', ']');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return IsLoopback(context.Connection.RemoteIpAddress);
        if (!IPAddress.TryParse(host, out var address)) return false;
        address = Normalize(address);
        if (IPAddress.IsLoopback(address)) return IsLoopback(context.Connection.RemoteIpAddress);
        if (PublishedUrl is { } url && address.Equals(IPAddress.Parse(url.IdnHost)))
            return context.Request.Scheme == url.Scheme && (context.Request.Host.Port ?? 80) == url.Port;
        return LanEnabled && context.Connection.LocalIpAddress is { } local && address.Equals(Normalize(local)) && IsLanAddress(address);
    }

    /// <summary>配置工作台网页登录会话。会话有效期固定，密码变更后旧会话在下次校验时失效。</summary>
    internal void ConfigureCookie(CookieAuthenticationOptions options)
    {
        // 不同端口的预览和正式工作台可同时登录，浏览器默认会跨端口共享同名 Cookie。
        options.Cookie.Name = $"TestPilot.Access.{PublishedUrl?.Port ?? Port}";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromHours(settings.SessionHours);
        options.SlidingExpiration = false;
        var sessions = new LoginSessions();
        options.TicketDataFormat = sessions;
        options.Events.OnSigningOut = context =>
        {
            sessions.Remove(context.Request.Cookies[options.Cookie.Name!]);
            return Task.CompletedTask;
        };
        options.Events.OnValidatePrincipal = context =>
        {
            if (account is not { } current || context.Principal?.FindFirstValue(VersionClaim) != current.Version ||
                context.Principal.Identity?.Name != current.Username) context.RejectPrincipal();
            return Task.CompletedTask;
        };
    }

    internal bool IsLanClient(HttpContext context) =>
        LanEnabled && context.Connection.RemoteIpAddress is { } remote && IsLanAddress(remote);

    internal bool NeedsLogin(HttpContext context) => context.User.Identity?.IsAuthenticated != true;
    public bool SetupRequired => account is null;
    internal bool IsLoginAsset(string path) => loginAssets.Contains(path);

    private Account CreateAccount(string name, string password) =>
        new(name, hasher.HashPassword(name, password), Guid.NewGuid().ToString("N"));

    public ClaimsPrincipal Setup(string? username, string? password)
    {
        lock (setupLock)
        {
            if (account is not null || File.Exists(accountPath))
                throw new BusinessException(FailureKind.Conflict, "账号已创建，请刷新后登录。");
            var name = username?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 64 || name.Any(char.IsControl))
                throw new BusinessException(FailureKind.Invalid, "请输入 1 至 64 个字符的账号。");
            if (string.IsNullOrEmpty(password))
                throw new BusinessException(FailureKind.Invalid, "请输入密码。");
            var created = CreateAccount(name, password);
            Directory.CreateDirectory(settings.ProjectDataRoot);
            var temporary = accountPath + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(created));
                File.Move(temporary, accountPath, overwrite: false);
                account = created;
            }
            finally { File.Delete(temporary); }
            return Principal(created);
        }
    }

    public ClaimsPrincipal? Authenticate(string? username, string? password)
    {
        var current = account;
        if (current is null || string.IsNullOrEmpty(password) ||
            hasher.VerifyHashedPassword(current.Username, current.PasswordHash, password) == PasswordVerificationResult.Failed ||
            !string.Equals(current.Username, username?.Trim(), StringComparison.Ordinal))
            return null;
        return Principal(current);
    }

    private static ClaimsPrincipal Principal(Account current) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.Name, current.Username),
        new Claim(VersionClaim, current.Version)
    }, Scheme));
}
