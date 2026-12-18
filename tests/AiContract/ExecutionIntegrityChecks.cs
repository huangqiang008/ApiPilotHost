using System.Text.Json;
using System.Text.Json.Nodes;
using TestPilot.Api;
using Microsoft.AspNetCore.DataProtection;

internal static class ExecutionIntegrityChecks
{
    internal static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", Path.Combine(Path.GetTempPath(), "testpilot-integrity-" + Guid.NewGuid().ToString("N")));
        var root = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        var provider = new EphemeralDataProtectionProvider();
        var store = new TestPilotStore(provider);
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous);
        var fixture = new Fixture();
        using var http = new HttpClient(fixture);
        var runner = new TestPilotRunner(http, store);
        var workspace = new TestPilotWorkspace {
            Environments = new() { new() { Id = "local", BaseUrl = "http://fixture.invalid" } },
            Apis = new() { new() { Id = "GET:/test", Path = "/test" } }
        };
        var plan = new TestPilotPlan { Id = "same", Name = "check", EnvironmentId = "local" };
        workspace.Plans.Add(plan);
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        static TestPilotAssertion AssertValue(string kind, object? expected, string op = "equals") =>
            new() { Kind = kind, Path = "$.id", Operator = op, Expected = JsonSerializer.SerializeToElement(expected) };
        static TestPilotStep Step(string id) => new() { Id = id, ApiId = "GET:/test", Scenario = "plan",
            Assertions = new() { AssertValue("httpStatus", 200) } };
        var create = Step("create");
        create.Extract.Add(new() { Name = "item", JsonPath = "$.id" });
        var read = Step("read");
        read.Input = JsonNode.Parse("""{"query":{"id":"{{item}}"}}""")!.AsObject();
        read.Extract.Add(new() { Name = "item", JsonPath = "$.id" });
        read.Assertions.Add(AssertValue("jsonPath", "{{item}}"));
        var cleanup = Step("cleanup");
        cleanup.AlwaysRun = true;
        cleanup.Input = read.Input.DeepClone().AsObject();
        plan.Steps = new() { create, read, cleanup };
        async Task<TestPilotRun> Run(params string[] responses)
        {
            fixture.Queries.Clear();
            fixture.Responses = new(responses);
            return await runner.RunAsync(plan.Id, frozenWorkspace: workspace);
        }
        var result = await Run("""{"id":1}""", """{"id":2}""", "{}");
        Check(!result.Passed && fixture.Queries.SequenceEqual(new[] { "", "?id=1", "?id=2" }), "同名提取覆盖断言预期或清理未取得新值");
        create.Poll = new() { Path = "$.status", Equals = "done", MaxAttempts = 2, IntervalMs = 100 };
        read.Extract.Clear();
        read.Assertions.RemoveAt(1);
        plan.Steps.Remove(cleanup);
        const string pending = """{"status":"pending","id":19}""";
        result = await Run(pending, """{"status":"done"}""");
        Check(!result.Passed && fixture.Queries.Count == 2 && result.Steps[0].Error?.Contains("$.id") == true, "轮询沿用了旧值");
        Check((await Run(pending, """{"status":"done","id":23}""", "{}")).Passed && fixture.Queries.Last() == "?id=23", "最终值未提交");
        create.Poll.TimeoutMs = 100;
        create.Poll.IntervalMs = 500;
        result = await Run(pending);
        Check(!result.Passed && fixture.Queries.Count == 1 && result.Steps[0].Error?.Contains("超时") == true, "轮询超时后使用了中间变量");
        create.Poll.TimeoutMs = 3000;
        fixture.Responses = new([pending]);
        using (var stop = new CancellationTokenSource(100))
        {
            result = await runner.RunAsync(plan.Id, stop.Token, frozenWorkspace: workspace);
            Check(result.Status == "cancelled" && fixture.Responses.Count == 0, "轮询取消未正确传递");
        }
        create.Poll.IntervalMs = 100;
        create.Poll.FailureValues.Add("failed");
        Check(!(await Run(pending, """{"status":"failed"}""")).Passed && fixture.Queries.Count == 2, "失败状态后仍发送请求");
        plan.Steps = new() { Step("text") };
        var check = plan.Steps[0];
        check.Assertions = new() { AssertValue("contains", "hello") };
        Check((await Run("hello")).Passed && !(await Run("bye")).Passed, "全文包含断言错误");
        check.Assertions[0].Operator = "exists";
        Check(TestPilotRunner.ValidateForExecution(plan, workspace).Count > 0, "非法全文断言未被拒绝");
        check.Assertions = new() { AssertValue("jsonPath", null) };
        Check(!(await Run("{}")).Passed && (await Run("""{"id":null}""")).Passed, "缺失与显式 null 未区分");
        check.Assertions = new() { AssertValue("jsonPath", 1, "notEquals") };
        Check(!(await Run("{}")).Passed, "缺失路径误判不相等");
        check.Assertions[0].Path = "$..id";
        Check(TestPilotRunner.ValidateForExecution(plan, workspace).Count > 0, "非法路径未在预检拒绝");
        check.Assertions = new() { AssertValue("jsonPath", 2, "contains") };
        Check((await Run("""{"id":[1,2]}""")).Passed, "数组 contains 失败");
        check.Assertions = new() { AssertValue("jsonPath", 2, "arrayLength") };
        Check((await Run("""{"id":[1,null]}""")).Passed && !(await Run("""{"id":[1,2,3]}""")).Passed &&
            !(await Run("""{"id":"ab"}""")).Passed && !(await Run("{}")).Passed, "数组长度检查错误");
        check.Assertions = new() { AssertValue("jsonPath", -1, "arrayLength") };
        Check(TestPilotRunner.ValidateForStorage(plan, workspace).Count > 0, "接受了负数长度");
        check.Assertions = new() { AssertValue("jsonPath", 1, "arrayLength") };
        check.Assertions[0].Path = "$.id[?name={{label}}]";
        Check(TestPilotRunner.ValidateForStorage(plan, workspace).Count > 0, "接受了未定义的筛选变量");
        plan.Parameters.Add(new() { Name = "label", Description = "测试名称", Type = "string", Value = "A.[]" });
        plan.Parameters.Add(new() { Name = "unique", Description = "每轮名称", Type = "string", Value = "AV{{runKey}}" });
        check.Extract.Add(new() { Name = "chosen", JsonPath = "$.id[?name={{label}}][0].code" });
        check.Input = JsonNode.Parse("""{"query":{"name":"{{unique}}"}}""")!.AsObject();
        var next = Step("next");
        next.Input = JsonNode.Parse("""{"query":{"name":"{{unique}}","code":"{{chosen}}"}}""")!.AsObject();
        plan.Steps.Add(next);
        const string tree = """{"id":[{"name":"other","code":"wrong"},{"name":"A.[]","code":"right"}]}""";
        result = await Run(tree, "{}");
        var firstQuery = "?name=AV" + result.Id[4..16];
        Check(result.Passed && fixture.Queries.SequenceEqual(new[] { firstQuery, firstQuery + "&code=right" }), "筛选或运行标识不一致");
        Check((await Run(tree, "{}")).Passed && fixture.Queries[0] != firstQuery, "不同运行复用了名称");
        Check(!(await Run("""{"id":[{"name":"A.[]","code":"a"},{"name":"A.[]","code":"b"}]}""")).Passed &&
            fixture.Queries.Count == 1, "重复匹配后仍发送请求");
        Check(!(await Run("""{"id":[]}""")).Passed && fixture.Queries.Count == 1, "未匹配时仍发送请求");
        plan.Parameters.Clear();
        plan.Steps = new() { Step("text") };
        workspace.Environments[0].Headers["X-Context"] = "ok";
        workspace.Apis[0].Parameters.Add(new() { Name = "x-context", In = "header", Required = true });
        await store.WriteAsync(s => { s.Workspace = workspace; return true; });
        Check((await runner.ValidateAsync(plan)).Count == 0, "读取后请求头大小写匹配失败");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
        var reopened = new TestPilotStore(provider);
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous);
        Check(await reopened.ReadAsync(s => s.Workspace.Environments[0].Headers.ContainsKey("x-context")), "重启后请求头匹配失败");
        // 同步内存响应固定为 8 KiB。仅比较发布进度额外分配，跳过磁盘和真实网络波动。
        var payload = JsonSerializer.Serialize(new { data = new string('x', 8192) });
        foreach (var count in new[] { 10, 50, 100 })
        {
            plan.Steps = Enumerable.Range(0, count).Select(i => Step("s" + i)).ToList();
            var prepared = new TestPilotRunner.Preflight(plan, workspace);
            long Measure(Action<TestPilotRun>? report)
            {
                fixture.Responses = new(Enumerable.Repeat(payload, count));
                var before = GC.GetAllocatedBytesForCurrentThread();
                var run = runner.RunPreparedAsync(prepared, default, report, deferSave: true).GetAwaiter().GetResult();
                Check(run.Passed && run.Steps.Count == count, "进度测试计划未完成");
                return GC.GetAllocatedBytesForCurrentThread() - before;
            }
            TestPilotRun? first = null;
            void Observe(TestPilotRun r) { if (r.Steps.Count == 1) first ??= r; }
            Measure(Observe);
            var baseline = Measure(null);
            var measured = Measure(Observe);
            Check(first?.Steps.Count == 1 && measured - baseline < count * 5_000, "发布进度重复复制累计正文或共用了可变列表");
            Console.WriteLine($"PASS: {count} steps, 8 KiB response, progress overhead {measured - baseline} bytes.");
        }
        Console.WriteLine("PASS: extraction order, cleanup, polling, text assertions, JSON paths and header persistence.");
    }

    private sealed class Fixture : HttpMessageHandler
    {
        internal Queue<string> Responses = new();
        internal List<string> Queries = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Queries.Add(request.RequestUri!.Query);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(Responses.Dequeue()) });
        }
    }
}
