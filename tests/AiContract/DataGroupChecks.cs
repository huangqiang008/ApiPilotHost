using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class DataGroupChecks
{
    private sealed class Stub : HttpMessageHandler
    {
        public CancellationTokenSource? CancelOnSend { get; set; }
        public List<string> Keys { get; } = [];
        public List<string> Routes { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
        {
            var path = req.RequestUri!.AbsolutePath;
            Routes.Add(path);
            CancelOnSend?.Cancel();
            token.ThrowIfCancellationRequested();
            if (path == "/query")
            {
                if (req.Headers.GetValues("token").Single() != "test-secret") throw new Exception("未绑定环境凭据");
                Keys.Add(req.RequestUri.Query);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { id = Keys.Count, token = "test-secret", echo = "test-secret", items = new[] { 123 } }))
            });
        }
    }

    public static async Task RunAsync()
    {
        static void Check(bool value, string error) { if (!value) throw new Exception(error); }
        var original = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var store = new TestPilotStore();
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", original);
        var stub = new Stub();
        var runner = new TestPilotRunner(new HttpClient(stub),store);
        TestPilotAssertion status = new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) };
        var plan = new TestPilotPlan { Id = "flow", Name = "query", EnvironmentId = "local", DataRowsVersion = 1,
            Parameters = [new() { Name = "auth", Description = "环境认证" }, new() { Name = "key", Description = "独立标识", Type = "string", Value = "x-{{runKey}}" },
                new() { Name = "expected", Type = "integer", Description = "预期数量", Value = 1 }],
            Steps = [
                new() { Id = "get", ApiId = "GET:/query", Assertions = [status],
                    Input = JsonNode.Parse("""{"headers":{"token":"{{auth}}"},"query":{"key":"{{key}}"}}""")!.AsObject(),
                    Extract = [new() { Name = "id", JsonPath = "$.id" }] },
                new() { Id = "check", ApiId = "GET:/check", Assertions = [status, new() { Path = "$.id", Expected = JsonSerializer.SerializeToElement("{{id}}") }] },
                new() { Id = "clean", ApiId = "GET:/clean", AlwaysRun = true, Assertions = [status] }
            ],
            DataRows = Enumerable.Range(1,3).Select(n => new TestPilotDataRow {
                Id = "d"+n, Name = "查询"+n, Goal = "查询", Evidence = "测试夹具",
                Values = new() { ["expected"] = n == 2 ? 2 : 1 },
                Assertions = new() { ["get"] = [new() { Path = "$.items", Operator = "arrayLength", Expected = JsonSerializer.SerializeToElement("{{expected}}") },
                    new() { Path = "$.token", Operator = "exists" }] }
            }).ToList()
        };
        var w = new TestPilotWorkspace { Plans = [plan], Environments = [new() { Id="local", BaseUrl="http://fixture.invalid", Headers = new() { ["token"]="test-secret" } }],
            Apis = plan.Steps.Select(s => new TestPilotOperation { Id = s.ApiId, Method = "GET", Path = s.ApiId[4..] }).ToList() };
        await store.WriteAsync(s => { s.Workspace = w; return true; });
        TestPilotRunner.Preflight Prepare(List<string>? ids=null) => new(plan,w,ids);
        Check(Prepare([]).Errors.Count != 0 && Prepare(["d1","d1"]).Errors.Count != 0,"空选择或重复");
        foreach (var row in plan.DataRows) row.Enabled = false;
        Check(Prepare().Errors.Count != 0 && Prepare(["d2"]).Errors.Count != 0, "停用组被选中");
        foreach (var row in plan.DataRows) row.Enabled = true;
        plan.DataRows[1].PendingConfirmations.Add("待确认");
        Check(Prepare().Errors.Count > 0 && Prepare(["d1"]).Errors.Count == 0, "未选择的待确认阻塞");
        plan.DataRows[1].PendingConfirmations.Clear();
        plan.DataRows[0].Assertions["get"].Add(new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(400) });
        Check(TestPilotRunner.ValidateForStorage(plan,w).Any(e=>e.Contains("冲突") && e.Contains("get")), "覆盖公共断言");
        plan.DataRows[0].Assertions["get"].RemoveAt(2);
        plan.Design = new() { PendingConfirmations = ["计划待确认"] };
        Check(Prepare(["d1"]).Errors.Any(e=>e.Contains("计划待确认")), "丢失计划设计");
        plan.Design = null;
        var full = await runner.RunPreparedAsync(Prepare(), default);
        Check(full.DataRows.Select(r=>r.Status).SequenceEqual(["passed","failed","passed"]) &&
            stub.Routes.Count(p=>p=="/clean")==3 && full.Steps[4].Skipped, "组间隔离、清理失败");
        Check(!JsonSerializer.Serialize(full).Contains("test-secret"),"凭据出现在报告");
        plan.DataRows[1].Values["expected"] = 1;
        var partial = await runner.RunPreparedAsync(Prepare(["d2"]),default);
        Check(partial.Passed && partial.Scope!.Partial && stub.Keys.Distinct().Count()==4 && partial.TotalSteps==3, "局部执行或 runKey");
        var history = await new TestPilotStore(store.Settings).ReadResultsAsync(default,"local");
        Check(history.Runs.First().DataRows.Count == 1 && history.Runs.First().Scope!.Partial &&
            TestPilotResultOverview.Build(history,[]).Items.Single().RunId == full.Id, "重启丢失范围或覆盖完整结论");
        using var cancel = new CancellationTokenSource();
        var cancelled = await runner.RunPreparedAsync(Prepare(),cancel.Token,r=>{if(r.Steps.Count==1)cancel.Cancel();});
        Check(cancelled.DataRows.Select(r=>r.Status).SequenceEqual(["cancelled","not_run","not_run"]) &&
            stub.Routes.Last()=="/query","停止后又执行");
        Check(cancelled.Unexecuted?.Count == cancelled.TotalSteps - 1 &&
            cancelled.Summary().Unexecuted == null && TestPilotReports.Html(cancelled).Contains("未执行步骤"),
            "中断后丢失未执行检查或摘要携带详情");
        using var inFlight = new CancellationTokenSource();
        stub.CancelOnSend = inFlight;
        var stopped = await runner.RunPreparedAsync(Prepare(), inFlight.Token);
        Check(stopped.Status == "cancelled" && stopped.Steps.Single() is { RequestSent: true, ApiId: "GET:/query" } &&
            stopped.DataRows.Last().Status == "not_run", "请求途中停止丢失已调用接口");
        stub.CancelOnSend = null;
        var interrupted = full.Summary();
        interrupted.Id = "run_crashed";
        interrupted.StartedAt = DateTimeOffset.UtcNow;
        interrupted.Status = "running";
        interrupted.DataRows[1].Status = "running";
        interrupted.DataRows[2].Status = "queued";
        await store.WriteAsync(s =>
        {
            s.Workspace.Executions.Add(new() { ProjectId = "local", TargetId = plan.Id, Scope = interrupted.Scope, Checkpoint = interrupted });
            return true;
        });
        var reopened = new TestPilotStore(store.Settings);
        await new WorkspaceInitializer(reopened, store.Settings).InitializeAsync(default);
        var recovered = await reopened.ReadRunAsync(interrupted.Id, default, "local");
        Check(recovered?.Status == "interrupted" && recovered.DataRows.Select(r=>r.Status).SequenceEqual(["passed","interrupted","not_run"]), "重启恢复组进度失败");
        using (var db = store.Settings.Database.Open())
            db.Updateable<TestPilot.Database.RunRow>().SetColumns(r => r.ExpiresAt == DateTime.UtcNow.AddDays(-1))
                .Where(r => r.RunId == partial.Id).ExecuteCommand();
        var expired = await reopened.ReadRunAsync(partial.Id, default, "local");
        Check(expired is { SummaryOnly: true, Scope.Partial: true } && expired.DataRows.Single().Id == "d2" &&
            expired.Steps.Count == 0 && expired.RowCounts["passed"] == 1, "过期摘要丢失或回填当前断言");
        Console.WriteLine("PASS: group expansion, assertion conflict, bound credentials, typed expectations, keys, pending, cancellation and reopened partial history.");
    }
}
