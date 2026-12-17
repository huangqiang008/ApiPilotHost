using System.Net;
using FarmPaperlessService.ApiVerify;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

// stdio 模式只转发 JSON-RPC 消息。提前返回，避免启动第二个 Web 服务或把启动日志混入标准输出。
if (args.Contains("--mcp-stdio"))
{
    await ApiVerifyMcpStdio.RunAsync();
    return;
}

var builder = WebApplication.CreateBuilder(args);
// 部署参数在启动时解析一次，提供给监听、执行器和历史裁剪逻辑。项目内可编辑的业务环境由 Store 另行保存。
var settings = new ApiVerifyRuntimeSettings(builder.Configuration, builder.Environment.ContentRootPath);
// 明文数据和静态资源必须使用不同的目录，包括启动时显式指定 webroot 的情况。
var publicRoot = builder.Environment.WebRootPath ?? Path.Combine(builder.Environment.ContentRootPath, "wwwroot");
static bool ContainsPath(string parent, string child)
{
    var relative = Path.GetRelativePath(parent, child);
    return !Path.IsPathRooted(relative) && relative != ".." &&
        !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
}
if (ContainsPath(publicRoot, settings.ProjectDataRoot) || ContainsPath(settings.ProjectDataRoot, publicRoot))
    throw new InvalidOperationException("工作台数据目录和网页静态资源目录不可重叠。");
builder.Services.AddSingleton(settings);
var access = new ApiVerifyAccess(builder.Configuration, settings, builder.Environment.WebRootPath);
builder.Services.AddSingleton(access);
builder.WebHost.UseKestrel(options =>
{
    options.Listen(access.ListenAddress, access.Port);
    // 绑定指定局域网IP时仍提供独立回环入口，供本机MCP桥接使用。
    if (access.LanEnabled && !access.ListenAddress.Equals(IPAddress.Any) && !access.ListenAddress.Equals(IPAddress.IPv6Any))
        options.Listen(IPAddress.Loopback, access.Port);
});
builder.Services.AddAuthentication(ApiVerifyAccess.Scheme).AddCookie(ApiVerifyAccess.Scheme, access.ConfigureCookie);
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = settings.LoginAttemptsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.OnRejected = async (context, ct) =>
    {
        context.HttpContext.Response.StatusCode = 429;
        await context.HttpContext.Response.WriteAsJsonAsync(new { error = "登录尝试过多，请一分钟后重试。" }, ct);
    };
});
var protection = builder.Services.AddDataProtection().SetApplicationName("ApiVerifyHost")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(settings.DataRoot, "keys")));
if (OperatingSystem.IsWindows()) protection.ProtectKeysWithDpapi();
builder.Services.AddSingleton<ApiVerifyStore>();
builder.Services.AddSingleton<IApiVerifyOpenApiSource, ApiVerifyOpenApiFileSource>();
// 执行器按步骤组装请求。禁用自动 Cookie 和重定向，避免不同计划共享登录状态或跳过对目标地址的检查。
builder.Services.AddHttpClient<ApiVerifyRunner>(c => c.Timeout = TimeSpan.FromSeconds(settings.RequestTimeoutSeconds))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddTransient<ApiVerifyDescriptionService>();
builder.Services.AddSingleton<ApiVerifyDescriptionSchemas>();
builder.Services.AddTransient<ApiVerifySuites>();
// 扫描预览和活动任务需要跨 HTTP 请求保留。改动服务生命周期时需同时检查预览提交、轮询和停止操作。
builder.Services.AddSingleton<ApiVerifyScans>();
builder.Services.AddSingleton<ApiVerifyExecutions>();
builder.Services.AddControllers();
var app = builder.Build();
// 先恢复工作台登录身份，再做访问检查。静态文件同样经过检查，新增登录页依赖时须同步维护允许匿名加载的资源。
app.UseAuthentication();
app.Use(access.HandleAsync);
app.UseRateLimiter();
app.MapPost("/access/login", (Func<HttpContext, Task<IResult>>)access.LoginAsync).RequireRateLimiting("login");
app.MapPost("/access/logout", async (HttpContext context) => { await context.SignOutAsync(ApiVerifyAccess.Scheme); return Results.Ok(); });
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapControllers();
var store = app.Services.GetRequiredService<ApiVerifyStore>();
await store.WriteAsync(state =>
{
    // 重启后内存中的任务已丢失，远端操作却可能已经生效。只标记中断，避免自动重试造成重复写入。
    var changed = false;
    foreach (var execution in state.Projects.SelectMany(p => p.Workspace.Executions).Where(e => e.Status == "running"))
    { changed = true; execution.Status = "interrupted"; execution.Error = "服务重启，原执行已中断，请检查远端状态后重测。"; execution.FinishedAt = DateTimeOffset.UtcNow; }
    if (state.Workspace.Environments.Count == 0)
    {
        state.Workspace.Environments.Add(settings.CreateDefaultEnvironment());
        changed = true;
    }
    return changed;
}, shouldCommit: changed => changed);
// 主动清空目录也会设置初始化标记，不能仅凭接口数量为零就重新导入。
if (await store.NeedsDefaultCatalogAsync())
{
    using var doc = await app.Services.GetRequiredService<IApiVerifyOpenApiSource>().LoadAsync(CancellationToken.None);
    await store.WriteAsync(state => ApiVerifyOpenApiImporter.Import(state.Workspace, doc.RootElement));
}
await app.RunAsync();
