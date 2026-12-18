using System.Net;
using System.Text.Json;
using Serilog;

internal static class ErrorLogChecks
{
    public static async Task RunAsync(TestPilotStore store)
    {
        var root = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR")!;
        using var file = ErrorFileLog.Create();
        using var factory = LoggerFactory.Create(logging => logging.AddSerilog(file));
        var logger = factory.CreateLogger<TestPilotRunner>();
        var workspace = new TestPilotWorkspace
        {
            ProjectId = "local",
            Environments = [new() { Id = "local", BaseUrl = "http://fixture.invalid" }],
            Apis = [new() { Id = "GET:/check", Path = "/check" }]
        };
        var handler = new Handler();
        using var http = new HttpClient(handler);
        var runner = new TestPilotRunner(http, store, errorLogger: logger);
        Task<TestPilotRun> Execute(int expected, CancellationToken ct = default)
        {
            var plan = new TestPilotPlan
            {
                Id = "plan_log_check", Name = "错误日志", EnvironmentId = "local",
                Steps = [new() { Id = "check_status", ApiId = "GET:/check",
                    Assertions = [new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(expected) }] }]
            };
            return runner.RunPreparedAsync(new(plan, workspace), ct, deferSave: true);
        }
        logger.LogWarning("warning-marker");
        logger.LogInformation("info-marker");
        if (!(await Execute(503)).Passed || (await Execute(200, new CancellationToken(true))).Status != "cancelled")
            throw new Exception("预期 HTTP 错误或取消结果不正确");
        var failed = await Execute(200);
        handler.Throw = true;
        var fault = await Execute(200);
        var context = new DefaultHttpContext();
        await new ExceptionMiddleware(_ => throw new IOException("db-failure Server=db;Password=hidden-check"),
            factory.CreateLogger<ExceptionMiddleware>()).InvokeAsync(context);
        var logs = string.Concat(Directory.GetFiles(Path.Combine(root, "logs"), "error-*.log").Select(path =>
        {
            using var reader = new StreamReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return reader.ReadToEnd();
        }));
        if (logs.Split("[ERR]").Length != 4 || !logs.Contains(failed.Id) || !logs.Contains(fault.Id) ||
            !logs.Contains("plan_log_check") || !logs.Contains("check_status") || !logs.Contains("503") ||
            !logs.Contains("HttpRequestException") || !logs.Contains(nameof(Handler)) || !logs.Contains("db-failure") ||
            logs.Contains("hidden-check") || logs.Contains("warning-marker") || logs.Contains("info-marker"))
            throw new Exception("错误日志级别、执行标识、异常堆栈或凭据遮盖不正确");
        Console.WriteLine("PASS: errors only, request exceptions, unexpected HTTP status, scope, redaction and middleware.");
    }

    private sealed class Handler : HttpMessageHandler
    {
        public bool Throw;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Throw ? throw new HttpRequestException("Authorization: Bearer hidden-check")
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    { Content = new StringContent("hidden-check") });
    }
}
