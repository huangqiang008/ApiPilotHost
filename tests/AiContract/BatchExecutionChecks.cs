using System.Net;
using System.Text.Json;
using FarmPaperlessService.ApiVerify;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;

internal static class BatchExecutionChecks
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    internal static async Task RunAsync()
    {
        var old = Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR");
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", Path.Combine(Path.GetTempPath(), "apiverify-batch-" + Guid.NewGuid().ToString("N")));
        var store = new ApiVerifyStore(new EphemeralDataProtectionProvider());
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", old);
        ApiVerifyPlan Plan(string id, string route) => new() { Id = id, Name = id, EnvironmentId = "local", Steps = new() {
            new() { Id = "step", ApiId = "GET:" + route, Assertions = new() { new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) } } }
        } };
        var workspace = new ApiVerifyWorkspace { ProjectId = "batch", Environments = new() { new() { Id = "local", BaseUrl = "http://fixture.invalid" } },
            Apis = new() { new() { Id = "GET:/pass", Path = "/pass" }, new() { Id = "GET:/fail", Path = "/fail" }, new() { Id = "GET:/slow", Path = "/slow" } },
            Plans = new() { Plan("first", "/fail"), Plan("second", "/pass"), Plan("slow", "/slow"), Plan("blocked", "/pass") } };
        workspace.Plans[^1].Parameters.Add(new() { Name = "missing", Description = "必须补齐" });
        await store.WriteAsync(s => { s.Projects.Clear(); s.Projects.Add(new() { Id = "batch", Workspace = workspace }); s.Projects.Add(new() { Id = "other", Workspace = new() { ProjectId = "other" } }); s.ActiveProjectId = "batch"; return true; });
        var handler = new Handler();
        using var services = new ServiceCollection().AddSingleton(store).AddTransient(_ => new ApiVerifyRunner(new HttpClient(handler), store)).AddTransient<ApiVerifySuites>().BuildServiceProvider();
        var executions = new ApiVerifyExecutions(store, services.GetRequiredService<IServiceScopeFactory>(), new Lifetime());
        async Task<ApiVerifyExecutionRequest> Request(params string[] ids) => new() { Kind = "batch", ProjectId = "batch", Revision = ApiVerifyExecutions.BatchRevision(await store.ReadAsync(s => s.Workspace)), PlanIds = ids.ToList() };
        async Task Reject(ApiVerifyExecutionRequest request)
        {
            var calls = handler.Calls.Count;
            try { await executions.StartAsync(request, default); throw new Exception("接受了无效批次"); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
            Check(handler.Calls.Count == calls, "预检失败仍发送了请求");
        }
        async Task<ApiVerifyExecution> Finish(string id)
        {
            for (var i = 0; i < 300; i++)
            {
                var result = await executions.GetAsync(id, default);
                if (result?.Status != "running" && result is not null && await store.ReadAsync(s => s.Workspace.Executions.Any(e => e.Id == id && e.Status != "running"))) return result;
                await Task.Delay(10);
            }
            throw new Exception("批次未结束");
        }
        await Reject(await Request());
        await Reject(await Request("second", "second"));
        await Reject(await Request(Enumerable.Repeat("second", 51).ToArray()));
        await Reject(await Request("second", "not-found"));
        await Reject(await Request("second", "blocked"));
        var foreign = await Request("second"); foreign.ProjectId = "other"; await Reject(foreign);
        var stale = await Request("second");
        await store.WriteAsync(s => { s.Workspace.Environments[0].BaseUrl = "http://fixture-changed.invalid"; return true; });
        await Reject(stale);
        var execution = await executions.StartAsync(await Request("first", "second"), default);
        var done = await Finish(execution.Id);
        Check(done.Status == "failed" && done.SuiteRun!.Items.Select(i => i.Status).SequenceEqual(new[] { "failed", "passed" }), "失败后没有继续下一条或结果不正确");
        Check(handler.Calls.SequenceEqual(new[] { "/fail", "/pass" }), "没有按所选顺序执行");
        Check(done.SuiteRun!.Items.All(i => i.RunId is not null), "没有保留逐条报告");
        Check(await store.ReadAsync(s => s.Workspace.Runs.All(r => r.PlanCategory == "" && r.EnvironmentId == "local" && r.EnvironmentName == workspace.Environments[0].Name)), "批量执行未保留分类环境快照");
        Check(await store.ReadAsync(s => s.Workspace.Suites.Count == 0 && s.Workspace.Runs.Count == 2), "批次创建了永久测试集或未保存报告");
        var stopping = await executions.StartAsync(await Request("slow", "second"), default);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await store.WriteAsync(s => { s.ActiveProjectId = "other"; return true; });
        Check(await executions.GetAsync(stopping.Id, default) is null && !await executions.StopAsync(stopping.Id, default), "其他项目可以读取或停止批次");
        await store.WriteAsync(s => { s.ActiveProjectId = "batch"; return true; });
        await executions.StopAsync(stopping.Id, default);
        done = await Finish(stopping.Id);
        Check(done.Status == "cancelled" && done.SuiteRun!.Items.All(i => i.Status == "cancelled"), "停止没有取消当前和等待计划");
        Check(done.Run?.EnvironmentId == "local" && done.Run.PlanCategory == "", "取消记录丢失分类环境快照");
        Check(handler.Calls.Count == 3, "取消后仍启动后续计划");
        Check(await store.ReadAsync(s => s.Projects.First(p => p.Id == "other").Workspace.Runs.Count == 0), "结果写入了其他项目");
        Console.WriteLine("PASS: batch preflight rejects invalid/missing/unready/stale/cross-project inputs without requests; sequential failure continuation, per-plan reports, cancellation and project isolation.");
    }
    sealed class Handler : HttpMessageHandler
    {
        internal readonly List<string> Calls = new();
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var route = request.RequestUri!.AbsolutePath; Calls.Add(route);
            if (route == "/slow") { Started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); }
            return new(route == "/fail" ? HttpStatusCode.BadRequest : HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }
    sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}
