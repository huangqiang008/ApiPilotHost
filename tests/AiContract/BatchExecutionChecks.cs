using System.Net;
using System.Text.Json;
using TestPilot.Api;
using Microsoft.Extensions.Hosting;

internal static class BatchExecutionChecks
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    internal static async Task RunAsync()
    {
        var old = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        var root = Path.Combine(Path.GetTempPath(), "testpilot-batch-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
        var store = new TestPilotStore();
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", old);
        TestPilotPlan Plan(string id, string route) => new() { Id = id, Name = id, EnvironmentId = "local", Steps = new() {
            new() { Id = "step", ApiId = "GET:" + route, Assertions = new() { new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) } } }
        } };
        var workspace = new TestPilotWorkspace { ProjectId = "batch", Environments = new() { new() { Id = "local", BaseUrl = "http://fixture.invalid" } },
            Apis = new() { new() { Id = "GET:/pass", Path = "/pass" }, new() { Id = "GET:/fail", Path = "/fail" }, new() { Id = "GET:/slow", Path = "/slow" } },
            Plans = new() { Plan("first", "/fail"), Plan("second", "/pass"), Plan("slow", "/slow"), Plan("blocked", "/pass") } };
        workspace.Plans[^1].Parameters.Add(new() { Name = "missing", Description = "必须补齐" });
        await store.WriteAsync(s => { s.Projects.Clear(); s.Projects.Add(new() { Id = "batch", Workspace = workspace }); s.Projects.Add(new() { Id = "other", Workspace = new() { ProjectId = "other" } }); s.ActiveProjectId = "batch"; return true; });
        var handler = new Handler();
        using var services = new ServiceCollection().AddSingleton(store).AddTransient(_ => new TestPilotRunner(new HttpClient(handler), store)).AddTransient<TestPilotSuites>().BuildServiceProvider();
        var executions = new TestPilotExecutions(store, services.GetRequiredService<IServiceScopeFactory>(), new Lifetime());
        async Task<TestPilotExecutionRequest> Request(params string[] ids) => new() { Kind = "batch", ProjectId = "batch", Revision = TestPilotExecutions.BatchRevision(await store.ReadAsync(s => s.Workspace)), PlanIds = ids.ToList() };
        async Task Reject(TestPilotExecutionRequest request)
        {
            var calls = handler.Calls.Count;
            try { await executions.StartAsync(request, default); throw new Exception("接受了无效批次"); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
            Check(handler.Calls.Count == calls, "预检失败仍发送了请求");
        }
        async Task<TestPilotExecution> Finish(string id)
        {
            for (var i = 0; i < 300; i++)
            {
                var result = await executions.GetAsync(id, default, "batch");
                if (result?.Status != "running" && result is not null && await store.ReadAsync(s => s.Workspace.Executions.Any(e => e.Id == id && e.Status != "running"))) return result;
                await Task.Delay(10);
            }
            throw new Exception("批次未结束");
        }
        using var hostFixture = ControllerFixture.Create(store);
        using var requestScope = hostFixture.Services.CreateScope();
        var servicesForTest = requestScope.ServiceProvider;
        var controller = ActivatorUtilities.CreateInstance<ProjectController>(servicesForTest);
        var environments = ActivatorUtilities.CreateInstance<EnvironmentController>(servicesForTest);
        async Task<TestPilotExecutionRequest> Single()
        {
            var w = await store.ReadPlanningAsync(default);
            return new() { Kind = "plan", ProjectId = w.ProjectId, TargetId = "second",
                Revision = TestPilotExecutions.SingleRevision(w, w.Plans.Single(p => p.Id == "second")) };
        }
        async Task CheckDeletion() => Check(await ControllerFixture.Status(controller.DeleteProject("batch", default)) == 409, "允许删除运行中的项目");
        var before = await Single();
        var envVersion = RevisionHash.Environment(workspace);
        async Task CheckEnvironment() => Check(await ControllerFixture.Status(environments.UpsertEnvironment("local", new() { BaseUrl = "http://wrong.invalid" }, new() { ProjectId = "batch", Revision = envVersion }, default)) == 409, "过期环境写入成功");
        await store.WriteAsync(s => { var other = s.Projects.Last().Workspace;
            other.Plans.Add(Plan("second", "/pass")); other.Apis = s.Workspace.Apis.ToList(); other.Environments = s.Workspace.Environments.ToList();
            s.ActiveProjectId = "other"; return true; });
        var wrongProject = await Single();
        wrongProject.Revision = before.Revision;
        await Reject(wrongProject);
        Check(await ControllerFixture.Status(environments.UpsertEnvironment("local", new() { BaseUrl = "http://wrong.invalid" },
            new() { ProjectId = "other", Revision = envVersion }, default)) == 409, "接受了另一个项目的环境版本");
        await store.WriteAsync(s => { s.ActiveProjectId = "batch"; s.Workspace.Plans[1].Name += " updated"; return true; });
        await Reject(before);
        before = await Single();
        await Reject(await Request());
        await Reject(await Request("second", "second"));
        await Reject(await Request(Enumerable.Repeat("second", 51).ToArray()));
        await Reject(await Request("second", "not-found"));
        await Reject(await Request("second", "blocked"));
        var foreign = await Request("second"); foreign.ProjectId = "other"; await Reject(foreign);
        var stale = await Request("second");
        await store.WriteAsync(s => { s.Workspace.Environments[0].BaseUrl = "http://fixture-changed.invalid"; return true; });
        await Reject(stale);
        await Reject(before);
        await CheckEnvironment();
        var execution = await executions.StartAsync(await Request("first", "second"), default);
        var done = await Finish(execution.Id);
        Check(done.Status == "failed" && done.SuiteRun!.Items.Select(i => i.Status).SequenceEqual(new[] { "failed", "passed" }), "失败后没有继续下一条或结果不正确");
        Check(handler.Calls.SequenceEqual(new[] { "/fail", "/pass" }), "没有按所选顺序执行");
        Check(done.SuiteRun!.Items.All(i => i.RunId is not null), "没有保留逐条报告");
        Check(await store.ReadAsync(s => s.Workspace.Runs.All(r => r.PlanCategory == "" && r.EnvironmentId == "local" && r.EnvironmentName == workspace.Environments[0].Name)), "批量执行未保留分类环境快照");
        Check(await store.ReadAsync(s => s.Workspace.Suites.Count == 0 && s.Workspace.Runs.Count == 2), "批次创建了永久测试集或未保存报告");
        Check(execution.SuiteRun!.Items.All(i => i.Status == "queued"), "启动响应与运行进度共用了可变条目");
        done.SuiteRun.Items.Clear();
        Check((await executions.GetAsync(execution.Id, default, "batch"))!.SuiteRun!.Items.Count == 2, "修改查询结果污染了任务进度");
        var stopping = await executions.StartAsync(await Request("slow", "second"), default);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await CheckDeletion();
        Check(!await executions.StopAsync(execution.Id, default, "batch"), "已结束的任务仍能停止");
        // 此时没有写入竞争。对照复制整份状态的分配量，同时检查运行中和已结束两条查询路径。
        await store.WriteAsync(s => { s.Projects.First(p => p.Id == "other").Workspace.Plans.Add(new() { Description = new string('x', 512_000) }); return true; });
        await executions.GetAsync(stopping.Id, default, "batch");
        await executions.GetAsync(execution.Id, default, "batch");
        var start = GC.GetAllocatedBytesForCurrentThread();
        var live = await executions.GetAsync(stopping.Id, default, "batch");
        var liveBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        var saved = await executions.GetAsync(execution.Id, default, "batch");
        var lookupBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        var summaries = await store.ProjectSummariesAsync(default);
        var listBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        var full = await store.ReadAsync(s => s.Workspace.Executions.First(e => e.Id == execution.Id));
        var fullBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Check(listBytes < fullBytes / 10 && summaries.Count == 2, "项目列表仍复制无关历史");
        Console.WriteLine($"PASS: project summaries allocated {listBytes} bytes vs {fullBytes} bytes.");
        Check(live?.Status == "running" && saved?.Status == full.Status, "任务查询状态不正确");
        Check(liveBytes < fullBytes / 2 && lookupBytes < fullBytes / 2, "任务查询仍在复制无关工作区数据");
        Console.WriteLine($"PASS: execution lookup allocated {liveBytes} bytes running, {lookupBytes} bytes finished vs {fullBytes} bytes with full workspace copy.");
        await store.WriteAsync(s => { s.ActiveProjectId = "other"; return true; });
        Check(await executions.GetAsync(stopping.Id, default, "batch") is { Status: "running" }, "默认项目变化导致任务丢失");
        Check(await executions.GetAsync(stopping.Id, default, "other") is null && !await executions.StopAsync(stopping.Id, default, "other"), "其他项目可以读取或停止批次");
        Check(await executions.StopAsync(stopping.Id, default, "batch"), "无法停止原项目任务");
        await store.WriteAsync(s => { s.ActiveProjectId = "batch"; return true; });
        done = await Finish(stopping.Id);
        Check(done.Status == "cancelled" && done.SuiteRun!.Items.All(i => i.Status == "cancelled"), "停止没有取消当前和等待计划");
        Check(done.Run?.EnvironmentId == "local" && done.Run.PlanCategory == "", "取消记录丢失分类环境快照");
        Check(handler.Calls.Count == 3, "取消后仍启动后续计划");
        if (OperatingSystem.IsWindows())
        {
            handler.Hold = true;
            var task = await executions.StartAsync(await Single(), default);
            await handler.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await CheckDeletion();
            using (File.Open(Path.Combine(root, "data", "writer.lock"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                handler.Resume.SetResult();
                await Task.Delay(1100);
                Check(await executions.GetAsync(task.Id, default, "batch") is { Status: "passed", PersistencePending: true }, "持续占用未显示待保存状态");
                Check(!await executions.StopAsync(task.Id, default, "batch"), "保存重试中仍能停止已完成的请求");
            }
            var restored = await Finish(task.Id);
            Check(restored.Status == "passed" && handler.Calls.Count == 4 &&
                await store.ReadAsync(s => s.Workspace.Runs.Count(r => r.Id == restored.Run!.Id) == 1), "恢复后报告丢失或重复发送请求");
            Console.WriteLine("PASS: sustained file lock recovery saved one report without repeating the request.");
        }
        Check(await store.ReadAsync(s => s.Projects.First(p => p.Id == "other").Workspace.Runs.Count == 0), "结果写入了其他项目");
        Console.WriteLine("PASS: batch preflight rejects invalid/missing/unready/stale/cross-project inputs without requests; sequential failure continuation, per-plan reports, cancellation and project isolation.");
    }
    sealed class Handler : HttpMessageHandler
    {
        internal readonly List<string> Calls = new();
        internal bool Hold;
        internal readonly TaskCompletionSource Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var route = request.RequestUri!.AbsolutePath; Calls.Add(route);
            if (Hold) { Waiting.TrySetResult(); await Resume.Task.WaitAsync(ct); }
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
