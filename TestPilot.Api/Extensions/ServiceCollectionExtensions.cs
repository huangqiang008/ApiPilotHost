using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Mvc;
using System.Net;
using Microsoft.AspNetCore.DataProtection;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace TestPilot.Api.Extensions;

internal static class ServiceCollectionExtensions
{
    internal static TestPilotRuntimeSettings AddTestPilot(this WebApplicationBuilder builder)
    {
        // 部署参数在启动时解析一次，提供给监听、执行器和历史裁剪逻辑。项目内可编辑的业务环境由 Store 另行保存。
        // 源码运行时保留仓库根目录的 data 和 docs。发布后以部署目录为准。
        var contentRoot = builder.Environment.ContentRootPath;
        var workspaceRoot = File.Exists(Path.Combine(contentRoot, "TestPilot.Api.csproj"))
            ? Path.GetFullPath("..", contentRoot) : contentRoot;
        var settings = new TestPilotRuntimeSettings(builder.Configuration, workspaceRoot);
        WorkspacePaths.ConfigureWebRoot(builder, workspaceRoot, settings);
        builder.Services.AddSingleton(settings);
        // 使用同一份启动快照，避免热加载改变在途任务和会话的限制。
        builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(settings.Execution));
        builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(settings.Access));
        builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(settings.Retention));
        builder.AddWorkspaceAccess(settings);
        builder.AddExecutionEngine(workspaceRoot);
        builder.Services.AddApplicationServices();
        builder.Services.AddScoped<WorkspaceAccessFilter>();
        builder.Services.AddScoped<WorkspaceInitializer>();
        builder.Services.AddControllers().ConfigureApiBehaviorOptions(options =>
        {
            options.InvalidModelStateResponseFactory = context =>
            {
                var fields = context.ModelState.Where(kv => kv.Value?.Errors.Count > 0).Select(kv => kv.Key);
                return new BadRequestObjectResult(new ErrorDto("请求参数无效，请检查 " + string.Join("、", fields)));
            };
        });
        return settings;
    }

    private static void AddWorkspaceAccess(this WebApplicationBuilder builder, TestPilotRuntimeSettings settings)
    {
        var access = new TestPilotAccess(builder.Configuration, settings, builder.Environment.WebRootPath);
        builder.Services.AddSingleton(access);
        builder.Services.AddSingleton<IAccessService>(access);
        builder.WebHost.UseKestrel(options =>
        {
            options.Listen(access.ListenAddress, access.Port);
            // 绑定指定局域网IP时仍提供独立回环入口，供本机MCP桥接使用。
            if (access.LanEnabled && !access.ListenAddress.Equals(IPAddress.Any) && !access.ListenAddress.Equals(IPAddress.IPv6Any))
                options.Listen(IPAddress.Loopback, access.Port);
        });
        builder.Services.AddAuthentication(TestPilotAccess.Scheme).AddCookie(TestPilotAccess.Scheme, access.ConfigureCookie);
        builder.Services.AddRateLimiter(options =>
        {
            options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = settings.LoginAttemptsPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.OnRejected = async (context, ct) =>
            {
                context.HttpContext.Response.StatusCode = 429;
                await context.HttpContext.Response.WriteAsJsonAsync(new ErrorDto("登录尝试过多，请一分钟后重试。"), ct);
            };
        });
        // 应用隔离标识和 Store 中的保护用途必须与已保存的凭据、附件一致。
        var protection = builder.Services.AddDataProtection().SetApplicationName("ApiVerifyHost")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(settings.DataRoot, "keys")));
        if (OperatingSystem.IsWindows()) protection.ProtectKeysWithDpapi();
    }

    private static void AddExecutionEngine(this WebApplicationBuilder builder, string workspaceRoot)
    {
        builder.Services.AddSingleton<TestPilotStore>();
        builder.Services.AddSingleton<ITestPilotOpenApiSource>(new TestPilotOpenApiFileSource(builder.Configuration, workspaceRoot));
        // 执行器按步骤组装请求。禁用自动 Cookie 和重定向，避免不同计划共享登录状态或跳过对目标地址的检查。
        builder.Services.AddHttpClient<TestPilotRunner>((services, client) =>
        {
            var options = services.GetRequiredService<IOptions<ExecutionOptions>>().Value;
            client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
        })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        builder.Services.AddTransient<TestPilotDescriptionService>();
        builder.Services.AddSingleton<TestPilotDescriptionSchemas>();
        builder.Services.AddTransient<TestPilotSuites>();
        // 扫描预览和活动任务需要跨 HTTP 请求保留。改动服务生命周期时需同时检查预览提交、轮询和停止操作。
        builder.Services.AddSingleton<TestPilotScans>();
        builder.Services.AddSingleton<TestPilotExecutions>();
    }

    internal static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.AddScoped<IApiCatalogRepository, ApiCatalogRepository>();
        services.AddScoped<IMcpRepository, McpRepository>();
        services.AddScoped<IPlanningRepository, PlanningRepository>();
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<IResultRepository, ResultRepository>();
        services.AddScoped<ICleanupService, CleanupService>();
        services.AddScoped<IEnvironmentService, EnvironmentService>();
        services.AddScoped<IExecutionService, ExecutionService>();
        services.AddSingleton<McpLanToken>();
        services.AddScoped<IMcpConfigurationService, McpConfigurationService>();
        services.AddScoped<IMcpService, McpService>();
        services.AddScoped<IPlanService, PlanService>();
        services.AddScoped<IPreparationService, PreparationService>();
        services.AddScoped<IProjectService, ProjectService>();
        services.AddScoped<IResultService, ResultService>();
        services.AddScoped<PlanGenerationService>();
        services.AddScoped<McpToolDispatcher>();
        services.AddScoped<ScanTool>();
        services.AddScoped<DescriptionsTool>();
        services.AddScoped<GetApisTool>();
        services.AddScoped<ExecuteTool>();
        services.AddScoped<ExecutionTool>();
        return services;
    }
}
