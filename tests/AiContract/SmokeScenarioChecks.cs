using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FarmPaperlessService.ApiVerify;

internal static class SmokeScenarioChecks
{
    internal static async Task RunAsync(ApiVerifyStore store)
    {
        var originalId = await store.ReadAsync(s => s.ActiveProjectId);
        var workspace = new ApiVerifyWorkspace();
        workspace.Environments.Add(new ApiVerifyEnvironment { Id = "smoke-env", BaseUrl = "http://fixture.invalid" });
        workspace.Apis.Add(new ApiVerifyOperation { Id = "GET:/missing", Path = "/missing", Method = "GET",
            Parameters = new() { new ApiVerifyParameter { Name = "id", In = "query", Required = true } } });
        workspace.Apis.Add(new ApiVerifyOperation { Id = "POST:/ok", Path = "/ok", Method = "POST", RequestContentType = "application/json",
            RequestSchema = JsonSerializer.SerializeToElement(new { type = "object", required = new[] { "name" }, properties = new { name = new { type = "string" } } }) });
        ApiVerifyAssertion Status(int code) => new() { Kind = "httpStatus", Operator = "equals", Expected = JsonSerializer.SerializeToElement(code) };
        var plan = new ApiVerifyPlan { Id = "smoke", Name = "冒烟测试集", EnvironmentId = "smoke-env", Steps = new()
        {
            new() { Id = "negative", ApiId = "GET:/missing", Name = "缺参负例", Scenario = "S01 缺参", AllowInvalidInput = true, Assertions = new() { Status(400) } },
            new() { Id = "fail", ApiId = "GET:/missing", Name = "非预期错误", Scenario = "S02 主链路", Input = new JsonObject { ["query"] = new JsonObject { ["id"] = 1 } }, Assertions = new() { Status(200) } },
            new() { Id = "skipped", ApiId = "POST:/ok", Name = "失败后不执行依赖步骤", Scenario = "S02 主链路", Input = new JsonObject { ["body"] = new JsonObject { ["name"] = "isolated" } }, Assertions = new() { Status(200) } },
            new() { Id = "independent", ApiId = "POST:/ok", Name = "独立场景继续", Scenario = "S03 正常", Input = new JsonObject { ["body"] = new JsonObject { ["name"] = "isolated" } }, Assertions = new() { Status(200) } }
        } };
        foreach (var step in plan.Steps)
            plan.Coverage.Add(new ApiVerifyCoverage { ApiId = step.ApiId, Scenario = step.Scenario, Evidence = "SyntheticFixture controller branch" });
        void ExpectInvalid(string label)
        {
            if (ApiVerifyRunner.ValidateForStorage(plan, workspace).Count == 0) throw new Exception(label);
        }
        if (ApiVerifyRunner.ValidateForStorage(plan, workspace).Count != 0) throw new Exception("有效多场景测试集未通过校验");
        plan.Steps[0].AllowInvalidInput = false;
        ExpectInvalid("未显式开启非法输入就绕过了必填校验");
        plan.Steps[0].AllowInvalidInput = true;
        plan.Steps[0].Assertions.Clear();
        ExpectInvalid("负例没有失败断言仍可保存");
        plan.Steps[0].Assertions.Add(Status(400));
        plan.Steps[2].Extract.Add(new ApiVerifyExtraction { Name = "previousId", JsonPath = "$.data.id" });
        plan.Steps[3].Input["body"]!["name"] = "{{previousId}}";
        ExpectInvalid("跨场景变量引用被接受");
        plan.Steps[3].Input["body"]!["name"] = "isolated";
        plan.Steps[3].Scenario = "S01 缺参";
        ExpectInvalid("不连续场景被接受");
        plan.Steps[3].Scenario = "S03 正常";
        plan.Steps[3].Input["body"]!["name"] = 123;
        ExpectInvalid("普通步骤绕过 schema 校验");
        plan.Steps[3].Input["body"]!["name"] = "isolated";
        plan.Coverage[0].Scenario = "不存在的场景";
        ExpectInvalid("覆盖清单可以虚构已覆盖场景");
        plan.Coverage[0].Scenario = "S01 缺参";
        try { ApiVerifyPlanContext.ValidateCoverage(plan, new[] { new ApiVerifyOperation { Id = "GET:/uncovered" } }); throw new Exception("接口覆盖缺口被忽略"); }
        catch (InvalidDataException) { }
        foreach (var c in plan.Coverage) c.Category = "正常链路";
        ApiVerifyPlanContext.ValidateCoverage(plan, workspace.Apis);
        plan.Coverage[0].Category = "  ";
        try { ApiVerifyPlanContext.ValidateCoverage(plan, workspace.Apis); throw new Exception("空白测试分类被接受"); }
        catch (InvalidDataException) { }
        plan.Coverage[0].Category = new string('分', 61);
        try { ApiVerifyPlanContext.ValidateCoverage(plan, workspace.Apis); throw new Exception("超长测试分类被接受"); }
        catch (InvalidDataException) { }
        plan.Coverage[0].Category = "本项目的数据回滚风险";
        ApiVerifyPlanContext.ValidateCoverage(plan, workspace.Apis);

        await store.WriteAsync(s => { s.Projects.Add(new ApiVerifyProject { Id = "smoke-fixture", Workspace = workspace }); s.ActiveProjectId = "smoke-fixture"; s.Workspace.Plans.Add(plan); return true; });
        var handler = new BusinessHandler();
        var runner = new ApiVerifyRunner(new HttpClient(handler), store);
        var run = await runner.RunAsync(plan.Id);
        if (run.Passed || run.Steps.Count != 4 || !run.Steps[0].Passed || run.Steps[1].Passed || !run.Steps[2].Skipped || !run.Steps[3].Passed || handler.Calls != 3)
            throw new Exception("场景级失败隔离或预期 HTTP 错误判断失败");
        await store.WriteAsync(s => {
            var steps = s.Workspace.Plans[0].Steps;
            steps[0].Assertions.Add(new ApiVerifyAssertion { Kind = "jsonPath", Path = "$.error", Expected = JsonSerializer.SerializeToElement("different") });
            return true;
        });
        var wrongBusinessValue = await runner.RunAsync(plan.Id);
        if (wrongBusinessValue.Steps[0].Passed) throw new Exception("预期 HTTP 错误覆盖了业务断言失败");
        await store.WriteAsync(s => { s.ActiveProjectId = originalId; return true; });
        Console.WriteLine("PASS: negative input opt-in, exact HTTP errors, business failure assertions, scene isolation/skip/continuation, local variables, contiguous groups and coverage validation. No network calls.");
    }

    private sealed class BusinessHandler : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var missing = request.RequestUri!.AbsolutePath == "/missing";
            return Task.FromResult(new HttpResponseMessage(missing ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
            { Content = new StringContent(missing ? "{\"error\":\"required id\"}" : "{\"data\":{\"id\":42}}") });
        }
    }
}
