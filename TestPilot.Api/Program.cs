using Serilog;

// stdio 模式只转发 JSON-RPC 消息。提前返回，避免启动第二个 Web 服务或把启动日志混入标准输出。
if (args.Contains("--mcp-stdio"))
{
    await TestPilotMcpStdio.RunAsync();
    return;
}

// 配置解析、数据库初始化可能在容器建好之前失败。文件日志的生命周期覆盖整个宿主。
using var errors = ErrorFileLog.Create();
try
{
    var builder = WebApplication.CreateBuilder(args);
    builder.Logging.AddSerilog(errors);
    var settings = builder.AddTestPilot();
    var app = builder.Build();
    if (args.Contains("--init-database"))
    {
        // 升级旧接口目录需要与正常启动相同的附件目录和数据保护密钥。
        _ = app.Services.GetRequiredService<TestPilotStore>();
        Console.WriteLine($"TestPilot {settings.Database.Provider} 数据表已就绪。");
        return;
    }

    await app.UseTestPilotAsync();
    await app.RunAsync();
}
catch (Exception ex)
{
    errors.Fatal(ex, "TestPilot 服务异常退出");
    throw;
}
