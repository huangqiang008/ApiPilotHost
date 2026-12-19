using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

internal static class ControllerFixture
{
    internal static IHost Create(TestPilotStore store)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Services.AddLogging();
        var access = new TestPilotAccess(new ConfigurationBuilder().Build(), store.Settings);
        builder.Services.AddSingleton(access);
        builder.Services.AddSingleton<IAccessService>(access);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(store.Settings);
        builder.Services.AddSingleton<TestPilotExecutions>();
        builder.Services.AddTransient<TestPilotSuites>();
        builder.Services.AddSingleton<TestPilotScans>();
        builder.Services.AddSingleton<TestPilotDescriptionSchemas>();
        builder.Services.AddTransient<TestPilotDescriptionService>();
        builder.Services.AddHttpClient<TestPilotRunner>();
        builder.Services.AddApplicationServices();
        return builder.Build();
    }

    // 直接调用控制器时也通过生产异常中间件检查响应码。
    internal static async Task<int> Status(Task action)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var middleware = new ExceptionMiddleware(_ => action, NullLogger<ExceptionMiddleware>.Instance);
        await middleware.InvokeAsync(context);
        return context.Response.StatusCode;
    }
}
