using System.Net;
using FarmPaperlessService.ApiVerify;
using Microsoft.AspNetCore.DataProtection;

if (args.Contains("--mcp-stdio"))
{
    await ApiVerifyMcpStdio.RunAsync();
    return;
}

var builder = WebApplication.CreateBuilder(args);
// 独立入口，只监听 loopback，不加载原业务服务或其配置。
builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, builder.Configuration.GetValue("Port", 17881)));
var dataRoot = Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR") ??
    Environment.GetEnvironmentVariable("APIPILOT_DATA_DIR") ??
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FarmPaperlessSercvice", "ApiPilot");
var protection = builder.Services.AddDataProtection().SetApplicationName("ApiPilotHost")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataRoot, "keys")));
if (OperatingSystem.IsWindows()) protection.ProtectKeysWithDpapi();
builder.Services.AddSingleton<ApiVerifyStore>();
builder.Services.AddSingleton<IApiVerifyOpenApiSource, ApiVerifyOpenApiFileSource>();
builder.Services.AddHttpClient("ApiVerifyAI").ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<ApiVerifyRunner>(c => c.Timeout = TimeSpan.FromSeconds(60))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddTransient<ApiVerifyAiService>();
builder.Services.AddTransient<ApiVerifyDescriptionService>();
builder.Services.AddSingleton<ApiVerifyDescriptionSchemas>();
builder.Services.AddTransient<ApiVerifySuites>();
builder.Services.AddSingleton<ApiVerifyScans>();
builder.Services.AddSingleton<ApiVerifyExecutions>();
builder.Services.AddSingleton<ApiVerifyBackups>();
builder.Services.AddControllers();
var app = builder.Build();
app.Use(async (context, next) =>
{
    var host = context.Request.Host.Host;
    if (!(host == "localhost" || IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip)))
    { context.Response.StatusCode = 403; return; }
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self'; script-src 'self'; frame-ancestors 'none'";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapControllers();
var store = app.Services.GetRequiredService<ApiVerifyStore>();
await store.WriteAsync(state =>
{
    foreach (var execution in state.Projects.SelectMany(p => p.Workspace.Executions).Where(e => e.Status == "running"))
    { execution.Status = "interrupted"; execution.Error = "服务重启，原执行已中断，请检查远端状态后重测。"; execution.FinishedAt = DateTimeOffset.UtcNow; }
    if (state.Workspace.Environments.Count == 0)
        state.Workspace.Environments.Add(new ApiVerifyEnvironment { Id = "local", Name = "本机开发", BaseUrl = "http://localhost:8001" });
    return true;
});
if (await store.ReadAsync(state => state.Workspace.ProjectId == "local" &&
    !state.Workspace.ApiCatalogInitialized && state.Workspace.Apis.Count == 0))
{
    using var doc = await app.Services.GetRequiredService<IApiVerifyOpenApiSource>().LoadAsync(CancellationToken.None);
    await store.WriteAsync(state => ApiVerifyOpenApiImporter.Import(state.Workspace, doc.RootElement));
}
await app.RunAsync();
