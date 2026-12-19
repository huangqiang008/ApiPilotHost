using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class RegressionChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
    private sealed class MockApi : HttpMessageHandler
    {
        internal int Created;
        internal bool Fail;
        internal bool BooleanId;
        internal List<string> Deleted = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Post) Created++;
            if (request.Method == HttpMethod.Delete) Deleted.Add(request.RequestUri!.Query);
            return Task.FromResult(new HttpResponseMessage(Fail ? HttpStatusCode.Conflict : HttpStatusCode.OK)
            { Content = new StringContent(JsonSerializer.Serialize(new { id = BooleanId ? (object)true : Created, secret = "masked" })) });
        }
    }
    internal static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("testpilot-regression-").FullName;
        var old = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
        var settings = new TestPilotRuntimeSettings(new ConfigurationBuilder().Build());
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", old);
        var store = new TestPilotStore(settings);
        TestPilotOperation create = new() { Id = "POST:/Test/create", Group = "Test", Method = "POST", Path = "/Test/create" };
        TestPilotOperation delete = new() { Id = "DELETE:/Test/remove", Group = "Test", Method = "DELETE", Path = "/Test/remove" };
        TestPilotAssertion ok = new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) };
        TestPilotStep setup = new()
        {
            Id = "seed",
            ApiId = create.Id,
            ApiSnapshot = create,
            Assertions = [ok],
            Resource = new("测试分类", "newId", "manual", "remove"),
            Extract = [new() { Name = "newId", JsonPath = "$.id" }]
        };
        TestPilotStep cleanup = new()
        {
            Id = "remove",
            ApiId = delete.Id,
            ApiSnapshot = delete,
            AlwaysRun = true,
            Assertions = [ok],
            Input = JsonNode.Parse("""{"query":{"id":"{{newId}}"}}""")!.AsObject()
        };
        var plan = new TestPilotPlan { Id = "plan", Name = "回收", EnvironmentId = "test", Steps = [setup, cleanup] };
        var w = new TestPilotWorkspace { Plans = [plan], Apis = [create, delete], Environments = [new() { Id = "test", BaseUrl = "http://fixture.invalid" }] };
        await store.WriteAsync(s => { s.Workspace = w; return true; });
        var api = new MockApi();
        var runner = new TestPilotRunner(new HttpClient(api), store);
        var report = await runner.RunAsync("plan");
        Check(report.Passed && api.Created == 1 && api.Deleted.Count == 0 && report.Resources.Single().Status == "pending", "手动策略发出了清理请求");
        var service = new RegressionService(new TestPilotStore(settings), runner);
        var data = JsonSerializer.SerializeToElement(await service.QueryAsync(new("local", "resources"), default), ContractJson.Options);
        var record = data.GetProperty("items")[0];
        var revision = record.GetProperty("revision").GetString()!;
        var request = new CleanupRequest("local", report.Id, report.Resources[0].Id, revision);
        Check(await ControllerFixture.Status(service.CleanupAsync(request with { Revision = "stale" }, default)) == 409, "陈旧清理未被拒绝");
        await service.CleanupAsync(request, default);
        Check(await ControllerFixture.Status(service.CleanupAsync(request, default)) == 409, "重复清理未被拒绝");
        Check(api.Deleted.SequenceEqual(["?id=1"]) && api.Created == 1 &&
            (await store.ReadRunAsync(report.Id, default, "local"))!.Resources.Single().Status == "cleaned", "清理目标或持久化错误");
        var again = await runner.RunAsync("plan");
        var asset = JsonSerializer.SerializeToElement(await service.QueryAsync(new("local", "resources"), default), ContractJson.Options).GetProperty("items")[0];
        await store.WriteWorkspaceAsync("local", x => { x.Environments[0].BaseUrl = "http://changed.invalid"; return true; }, default);
        Check(await ControllerFixture.Status(service.CleanupAsync(new("local", again.Id, again.Resources.Single().Id,
            asset.GetProperty("revision").GetString()!), default)) == 409 && api.Deleted.Count == 1, "切换环境仍在清理");
        setup.Resource = setup.Resource! with { Policy = "always" };
        api.Fail = true;
        var fail = await runner.RunPreparedAsync(new(plan, w), default, deferSave: true);
        Check(!fail.Passed && fail.Resources.Single().Status == "unknown" && api.Deleted.Count == 1, "创建失败清理了已有数据");
        api.Fail = false;
        var success = await runner.RunPreparedAsync(new(plan, w), default, deferSave: true);
        Check(success.Resources.Single().Status == "cleaned" && api.Deleted.Last() == "?id=4", "自动清理失败");
        var result = ReportComparison.Compare(new("x", [new("plan", "查询", "failed", fail)], null),
            new("y", [new("plan", "查询", "passed", success)], null), ["id"]);
        Check(result.Changes.Any(c => c.Kind.Contains("已修复")) && result.Changes.All(c => c.Path != "$.id"), "对比未忽略动态字段");
        api.BooleanId = true;
        var uncertain = await runner.RunPreparedAsync(new(plan, w), default, deferSave: true);
        Check(!uncertain.Passed && uncertain.Resources.Single().Status == "unknown" && api.Deleted.Count == 2, "布尔值被当成资源 ID");
        cleanup.Input = JsonNode.Parse("""{"path":{"id":"{{newId}}"}}""")!.AsObject();
        Check(TestPilotRunner.ValidateForStorage(plan, w).Any(e => e.Contains("清理步骤")), "没有路径参数仍允许按路径清理");
        cleanup.Input = JsonNode.Parse("""{"query":{"id":"{{newId}}"}}""")!.AsObject();
        plan.Checks = [new("p", "seed", 4)];
        Check(TestPilotRunner.ValidateForStorage(plan, w).Any(e => e.Contains("测试点")), "无效断言映射");
        plan.Checks.Clear();
        await GitChecks(root, w);
        Console.WriteLine("PASS: resource ownership, automatic and confirmed cleanup, stale/replayed rejection, response ignore, point binding, Git worktree/commit/range.");
    }

    private static async Task GitChecks(string root, TestPilotWorkspace w)
    {
        string repo = Directory.CreateDirectory(Path.Combine(root, "fixture")).FullName;
        string folder = Directory.CreateDirectory(Path.Combine(repo, "server")).FullName;
        void Git(params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = repo, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (var value in new[] { "-c", "user.name=fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false" }.Concat(args)) info.ArgumentList.Add(value);
            using var git = Process.Start(info)!;
            git.WaitForExit();
            Check(git.ExitCode == 0, "隔离 Git 夹具初始化失败");
        }
        Git("init", "-q");
        File.WriteAllText(Path.Combine(folder, "TestController.cs"), "interface IQuery { int Query(); } class TestController { IQuery service; public int Get()=>service.Query(); }");
        string service = Path.Combine(folder, "Catalog.cs");
        File.WriteAllText(service, "class Catalog : IQuery { public int Query()=>1; }");
        Git("add", "server");
        Git("commit", "-qm", "first");
        Git("tag", "baseline");
        File.WriteAllText(service, "class Catalog : IQuery { public int Query()=>2; }");
        Git("commit", "-qam", "second");
        File.WriteAllText(service, "class Catalog : IQuery { public int Query()=>3; }");
        var project = new TestPilotProject { SourcePath = folder, Workspace = w };
        foreach (var mode in new[] { "worktree", "range", "commit" })
        {
            var json = JsonSerializer.SerializeToElement(await GitImpact.ReadAsync(project,
                new("local", "impact", Mode: mode, From: "baseline", To: "HEAD"), default), ContractJson.Options);
            Check(json.GetProperty("files")[0].GetString() == "Catalog.cs" && json.GetProperty("plans").GetArrayLength() == 1 &&
                json.GetProperty("apis").GetArrayLength() == 2, "变更映射 " + mode + json);
        }
        Check(File.ReadAllText(service).Contains("=>3"), "历史分析修改工作区");
        Check(await ControllerFixture.Status(GitImpact.ReadAsync(project, new("local", "impact", Mode: "commit", To: "--help"), default)) == 400,
            "意外接受 Git 命令选项");
    }
}
