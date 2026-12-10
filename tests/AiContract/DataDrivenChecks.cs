using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FarmPaperlessService.ApiVerify;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

internal static class DataDrivenChecks
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json), Json)!;
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    static ApiVerifyAssertion Status(object expected) => new() { Kind = "httpStatus", Operator = "equals", Expected = JsonSerializer.SerializeToElement(expected) };
    static ApiVerifyDataRow Row(string id, string values) => new() { Id = id, Name = id, Evidence = "Fixture.Create / type and state branches", Values = JsonNode.Parse(values)!.AsObject() };

    internal static async Task RunAsync()
    {
        var oldData = Environment.GetEnvironmentVariable("APIPILOT_DATA_DIR");
        var oldNewData = Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR");
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", Path.Combine(Path.GetTempPath(), "apiverify-data-" + Guid.NewGuid().ToString("N")));
        var store = new ApiVerifyStore(new EphemeralDataProtectionProvider());
        Environment.SetEnvironmentVariable("APIPILOT_DATA_DIR", oldData);
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", oldNewData);
        var workspace = new ApiVerifyWorkspace { ProjectId = "data", Environments = new() { new() { Id = "local", BaseUrl = "http://fixture.invalid", Headers = new() { ["token"] = "ENV-SECRET" } } },
            Apis = new() {
                new() { Id = "POST:/create", Path = "/create", Method = "POST", RequestContentType = "application/json", RequestSchema = JsonSerializer.SerializeToElement(new { type = "object", required = new[] { "count" }, properties = new { count = new { type = "integer" } } }) },
                new() { Id = "GET:/read", Path = "/read", Method = "GET" }, new() { Id = "GET:/cleanup", Path = "/cleanup", Method = "GET" }
            } };
        var plan = new ApiVerifyPlan { Id = "matrix", Name = "逐行创建查询清理", EnvironmentId = "local", Parameters = new() {
            new() { Name = "body", Description = "创建请求对象", Type = "object" },
            new() { Name = "expectedStatus", Description = "契约确定的HTTP状态", Type = "integer" },
            new() { Name = "shared", Description = "所有行继承的公共参数", Value = JsonValue.Create("COMMON-SECRET") }
        }, Steps = new() {
            new() { Id = "create", ApiId = "POST:/create", Name = "创建", Input = JsonNode.Parse("""{"body":"{{body}}","headers":{"X-Shared":"{{shared}}"}}""")!.AsObject(), Extract = new() { new() { Name = "createdId", JsonPath = "$.id" } }, Assertions = new() { Status("{{expectedStatus}}") } },
            new() { Id = "read", ApiId = "GET:/read", Name = "查询", Input = JsonNode.Parse("""{"query":{"id":"{{createdId}}"}}""")!.AsObject(), Assertions = new() { Status(200) } },
            new() { Id = "cleanup", ApiId = "GET:/cleanup", Name = "清理", AlwaysRun = true, Assertions = new() { Status(200) } }
        }, DataRows = new() {
            Row("first", """{"body":{"count":1},"expectedStatus":200}"""),
            Row("missing-id", """{"body":{"count":2},"expectedStatus":200}"""),
            Row("last", """{"body":{"count":3},"expectedStatus":200}""")
        } };
        workspace.Plans.Add(plan);
        await store.WriteAsync(s => { s.Projects.Add(new() { Id = "data", Name = "矩阵", Workspace = workspace }); s.ActiveProjectId = "data"; return true; });
        var handler = new Fixture();
        var runner = new ApiVerifyRunner(new HttpClient(handler), store);
        var pending = Copy(plan); pending.DataRows[2].Values["body"] = null;
        Check(ApiVerifyRunner.ValidateForStorage(pending, workspace).Count == 0, "待补行不能保存");
        Check((await runner.ValidateAsync(pending)).Any(e => e.Contains("last") && e.Contains("body")), "未定位待补参数的数据行");
        await store.WriteAsync(s => { s.Workspace.Plans[0] = pending; return true; });
        try { await runner.RunAsync(plan.Id); throw new Exception("待补后续行没有阻止整批请求"); } catch (InvalidOperationException) { }
        Check(handler.Calls == 0, "待补行之前的请求已发送");
        pending.DataRows[2].Enabled = false;
        Check((await runner.ValidateAsync(pending)).Count == 0, "停用行仍阻塞待补参数");
        pending.DataRows.ForEach(r => r.Enabled = false);
        Check((await runner.ValidateAsync(pending)).Any(e => e.Contains("至少启用")), "全部停用仍能运行");
        var bad = Copy(plan); bad.DataRows[0].Values["typo"] = 1;
        Check(ApiVerifyRunner.ValidateForStorage(bad, workspace).Any(e => e.Contains("typo")), "未知数据列被接受");
        bad = Copy(plan); bad.DataRows[1].Id = bad.DataRows[0].Id;
        Check(ApiVerifyRunner.ValidateForStorage(bad, workspace).Count > 0, "重复行ID被接受");
        bad = Copy(plan); bad.DataRows[0].Values["body"] = JsonNode.Parse("""{"count":"wrong"}""");
        Check(ApiVerifyRunner.ValidateForStorage(bad, workspace).Any(e => e.Contains("integer")), "普通数据行绕过schema");
        bad = Copy(plan); bad.DataRows[0].Values["expectedStatus"] = "wrong";
        Check(ApiVerifyRunner.ValidateForStorage(bad, workspace).Count > 0, "数据行参数类型未校验");
        bad = Copy(plan); bad.DataRows[0].AllowInvalidInputSteps.Add("not-a-step");
        Check(ApiVerifyRunner.ValidateForStorage(bad, workspace).Count > 0, "非法输入步骤ID未校验");
        bad = Copy(plan); bad.DataRows = Enumerable.Range(0, 51).Select(i => Row("r" + i, "{}")).ToList();
        Check(ApiVerifyRunner.ValidateForStorage(bad, workspace).Any(e => e.Contains("50")), "行数限制失效");
        bad = Copy(plan); bad.Steps = Enumerable.Range(0, 100).Select(i => new ApiVerifyStep { Id = "s" + i, ApiId = "GET:/read" }).ToList();
        bad.DataRows = Enumerable.Range(0, 11).Select(i => Row("r" + i, "{}")).ToList();
        Check(ApiVerifyRunner.ValidateForStorage(bad, workspace).Any(e => e.Contains("1000")), "展开步数限制失效");
        await store.WriteAsync(s => { s.Workspace.Plans[0] = plan; return true; });
        var run = await runner.RunAsync(plan.Id);
        Check(!run.Passed && run.TotalSteps == 9 && run.Steps.Count == 9, "数据矩阵步数或总结果不正确");
        Check(run.DataRows.Select(r => r.Status).SequenceEqual(new[] { "passed", "failed", "passed" }), "某行失败阻止了后续行");
        Check(handler.ReadIds.SequenceEqual(new[] { "1", "3" }), "提取变量从上一行泄漏，或后续行未执行");
        Check(handler.CleanupCalls == 3 && run.Steps.Any(s => s.DataRowId == "missing-id" && s.StepId == "read" && !s.Passed), "失败行未清理或缺失提取未报错");
        Check(run.DataRows.All(r => r.Variables["shared"] == "***" && r.Variables["body"] == "***"), "数据行报告暴露参数值");
        Check(JsonSerializer.Serialize(ApiVerifyReports.Compare(run, run), Json).Contains("\"changes\":[]"), "重复步骤ID导致矩阵报告对比失败");
        Check(ApiVerifyReports.Html(run).Contains("missing-id /"), "HTML缺少行归属");

        // 同模板同时验证普通输入与明确的非法输入，HTTP预期按行替换。
        var negative = Copy(plan); negative.Steps = new() { negative.Steps[0] };
        negative.DataRows = new() { Row("valid", """{"body":{"count":1},"expectedStatus":200}"""), Row("invalid", """{"body":{},"expectedStatus":400}""") };
        negative.DataRows[1].AllowInvalidInputSteps.Add("create");
        Check((await runner.ValidateAsync(negative)).Count == 0, "参数化的明确失败断言被拒绝");
        await store.WriteAsync(s => { s.Workspace.Plans[0] = negative; return true; });
        Check((await runner.RunAsync(plan.Id)).Passed, "负例数据行未按其HTTP预期通过");
        negative.DataRows[1].Values["expectedStatus"] = 200;
        Check((await runner.ValidateAsync(negative)).Any(e => e.Contains("失败值断言")), "负例绕过明确失败预期");
        negative.DataRows[1].Values["expectedStatus"] = null;
        Check(ApiVerifyRunner.ValidateForStorage(negative, workspace).Count == 0 && (await runner.ValidateAsync(negative)).Any(e => e.Contains("expectedStatus")), "未知负例预期不能保存或未阻止执行");

        var cancel = Copy(plan); await store.WriteAsync(s => { s.Workspace.Plans[0] = cancel; return true; });
        using var cancellation = new CancellationTokenSource(); handler.OnCall = () => cancellation.Cancel();
        var before = handler.Calls; run = await runner.RunAsync(plan.Id, cancellation.Token); handler.OnCall = null;
        Check(handler.Calls == before + 1 && run.Status == "cancelled" && run.DataRows.All(r => r.Status == "cancelled"), "取消后仍执行清理或下一行");

        await store.WriteAsync(s => { s.Workspace.Plans[0] = plan; s.Ai = new() { BaseUrl = "https://ai.invalid/v1", Model = "fixture", ApiKey = "AI-SECRET" }; return true; });
        var aiHandler = new AiFixture(); var ai = new ApiVerifyAiService(new Factory(aiHandler), store);
        var controller = new ApiVerifyController(store, runner, ai, new ApiVerifyDescriptionService(new Factory(aiHandler), store), NullLogger<ApiVerifyController>.Instance);
        JsonElement Payload(IActionResult result) => JsonSerializer.SerializeToElement(((ObjectResult)result).Value, Json);
        var context = Payload(await controller.GetDataContext(plan.Id, new() { Count = 2 }, default));
        Check(context.GetProperty("mode").GetString() == "client_ai" && !context.GetProperty("completed").GetBoolean() && aiHandler.Calls == 0, "默认MCP上下文调用了独立AI");
        Check(!context.GetRawText().Contains("COMMON-SECRET") && !context.GetRawText().Contains("ENV-SECRET"), "AI上下文暴露公共值或环境凭据");
        var candidate = Payload(await controller.GenerateData(plan.Id, new() { Count = 2 }, default));
        Check(aiHandler.Calls == 1 && !aiHandler.Body.Contains("COMMON-SECRET") && !aiHandler.Body.Contains("ENV-SECRET"), "AI数据生成泄漏凭据");
        Check(await store.ReadAsync(s => s.Workspace.Plans[0].DataRows.Count == 3), "AI生成候选数据时自动覆盖了计划");
        var save = new ApiVerifySaveDataRequest { ProjectId = "data", Revision = candidate.GetProperty("revision").GetString()!, DataRows = candidate.GetProperty("dataRows").Deserialize<List<ApiVerifyDataRow>>(Json)! };
        var requestsBeforeSave = handler.Calls;
        await store.WriteAsync(s => { s.ActiveProjectId = "local"; return true; });
        await controller.SaveDataRows(plan.Id, save, default);
        await store.WriteAsync(s => { s.ActiveProjectId = "data"; return true; });
        Check(handler.Calls == requestsBeforeSave && await store.ReadAsync(s => s.Workspace.Plans[0].DataRows.Count == 2), "保存未成功或发送业务请求");
        Check(await controller.SaveDataRows(plan.Id, save, default) is ConflictObjectResult, "过期数据覆盖了修改");
        var exported = await new ApiVerifyBackups(store).ExportAsync("data", false, default);
        Check(exported.Project.Workspace.Plans[0].DataRows.All(r => r.Values.All(v => v.Value is null)), "默认备份没有清除数据行值");
        var generated = Copy(negative); generated.Name = "AI参数矩阵"; generated.Category = "输入校验";
        generated.DataRows[1].Values["expectedStatus"] = 400; generated.Steps[0].Scenario = "D01 参数矩阵";
        generated.Coverage = new() { new() { ApiId = "POST:/create", Category = generated.Category, Scenario = "D01 参数矩阵", Evidence = "Fixture.Create required count" } };
        var batch = new ApiVerifyPlanBatch { Plans = new() { generated }, Coverage = generated.Coverage.ToList() };
        ApiVerifyPlanContext.PrepareBatch(batch, workspace.Apis.Where(a => a.Id == "POST:/create").ToList(), "local", "数据矩阵");
        Check(generated.DataRows[1].AllowInvalidInputSteps.Single() == generated.Steps[0].Id, "AI计划保存时步骤ID重建丢失了数据行负例标记");
        Check(ApiVerifyRunner.ValidateForStorage(generated, workspace).Count == 0, "AI生成的参数矩阵不能保存");
        Console.WriteLine("PASS: data rows typed overrides, whole-matrix preflight, disabled rows, independent variables/failure cleanup, cancellation, parameterized negative cases, row reports/compare, AI privacy/candidate-only generation/revision save and backup scrubbing. No business or real AI requests.");
    }

    sealed class Fixture : HttpMessageHandler
    {
        internal int Calls, CleanupCalls;
        internal List<string> ReadIds = new();
        internal Action? OnCall;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; OnCall?.Invoke(); var status = HttpStatusCode.OK; var body = "{}";
            if (request.RequestUri!.AbsolutePath == "/create")
            {
                var input = JsonNode.Parse(await request.Content!.ReadAsStringAsync(CancellationToken.None))!;
                if (input["count"] is null) { status = HttpStatusCode.BadRequest; body = "{\"error\":\"required count\"}"; }
                else { var n = input["count"]!.GetValue<int>(); body = n == 2 ? "{}" : "{\"id\":" + n + "}"; }
                Check(request.Headers.GetValues("X-Shared").Single() == "COMMON-SECRET", "未继承公共参数");
            }
            else if (request.RequestUri.AbsolutePath == "/read") ReadIds.Add(request.RequestUri.Query.Split('=')[1]);
            else CleanupCalls++;
            return new(status) { Content = new StringContent(body) };
        }
    }
    sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory { public HttpClient CreateClient(string name) => new(handler, false); }
    sealed class AiFixture : HttpMessageHandler
    {
        internal int Calls; internal string Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; Body = await request.Content!.ReadAsStringAsync(ct);
            var content = JsonSerializer.Serialize(new { dataRows = new[] { Row("ai-1", """{"body":{"count":1},"expectedStatus":200}"""), Row("ai-3", """{"body":{"count":3},"expectedStatus":200}""") } }, Json);
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } })) };
        }
    }
}
