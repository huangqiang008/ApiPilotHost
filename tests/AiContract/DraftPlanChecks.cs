using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FarmPaperlessService.ApiVerify;

internal static class DraftPlanChecks
{
    internal static async Task RunAsync(ApiVerifyStore store)
    {
        var previous = await store.ReadAsync(s => s.ActiveProjectId);
        var workspace = new ApiVerifyWorkspace();
        workspace.Environments.Add(new ApiVerifyEnvironment { Id = "draft-env", BaseUrl = "http://draft.invalid" });
        workspace.Apis.Add(new ApiVerifyOperation { Id = "POST:/create", Method = "POST", Path = "/create", RequestContentType = "application/json",
            RequestSchema = JsonSerializer.SerializeToElement(new { type = "object", required = new[] { "convertID", "url" }, properties = new { convertID = new { type = "integer" }, url = new { type = "string" } } }),
            Parameters = new() { new() { Name = "token", In = "header", Required = true } } });
        workspace.Apis.Add(new ApiVerifyOperation { Id = "GET:/record", Method = "GET", Path = "/record", Parameters = new() { new() { Name = "id", In = "query", Required = true } } });
        var plan = new ApiVerifyPlan { Name = "提交后查询并核对结果", Category = "业务闭环", Parameters = new()
        {
            new() { Name = "testToken", Description = "测试账号的 token，字符串，填入真实隔离测试身份" },
            new() { Name = "convertID", Description = "有效转换类型，JSON整数" },
            new() { Name = "fileUrl", Description = "测试模型已上传URL，字符串" }
        }, Steps = new()
        {
            new() { ApiId = "POST:/create", Name = "提交模型", Scenario = "S01 完整转换链路", Input = JsonNode.Parse("""{"headers":{"token":"{{testToken}}"},"body":{"convertID":"{{convertID}}","url":"{{fileUrl}}"}}""")!.AsObject(),
                Extract = new() { new() { Name = "recordId", JsonPath = "$.data.id" } }, Assertions = new() { new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) } } },
            new() { ApiId = "GET:/record", Name = "查询本次创建的模型并检查转换类型", Scenario = "S01 完整转换链路", Input = JsonNode.Parse("""{"query":{"id":"{{recordId}}"}}""")!.AsObject(),
                Assertions = new() { new() { Kind = "jsonPath", Path = "$.data.convertID", Expected = JsonSerializer.SerializeToElement("{{convertID}}") }, new() { Kind = "jsonPath", Path = "$.data.id", Expected = JsonSerializer.SerializeToElement("{{recordId}}") } } }
        } };
        var batch = new ApiVerifyPlanBatch { Plans = new() { plan }, Coverage = plan.Steps.Select(s => new ApiVerifyCoverage { ApiId = s.ApiId, Category = plan.Category, Scenario = s.Scenario, Evidence = "Fixture Create and Read methods" }).ToList() };
        ApiVerifyPlanContext.PrepareBatch(batch, workspace.Apis, "draft-env", "完整逻辑不因缺参数而删除");
        ApiVerifyPlanContext.SaveBatch(batch, workspace);
        if (plan.Steps.Count != 2 || plan.Parameters.Count != 3) throw new Exception("缺少参数导致业务链路被缩减");
        await store.WriteAsync(s => { s.Projects.Add(new ApiVerifyProject { Id = "draft-checks", Workspace = workspace }); s.ActiveProjectId = "draft-checks"; return true; });
        var handler = new Handler();
        var runner = new ApiVerifyRunner(new HttpClient(handler), store);
        var missing = await runner.ValidateAsync(plan);
        if (missing.Count != 3 || !missing.All(e => e.Contains("待补参数"))) throw new Exception("未一次列出全部待补参数");
        try { await runner.RunAsync(plan.Id); throw new Exception("缺参数仍开始运行"); } catch (InvalidOperationException) { }
        if (handler.Calls != 0) throw new Exception("执行前检查未阻止请求");

        plan.Parameters[0].Value = JsonValue.Create("fixture-account-secret");
        plan.Parameters[1].Value = JsonValue.Create("wrong-type");
        plan.Parameters[2].Value = JsonValue.Create("http://storage.invalid/model.step");
        if (ApiVerifyRunner.ValidateForStorage(plan, workspace).Count == 0) throw new Exception("填写的参数类型不合法仍保存成功");
        plan.Parameters[1].Value = JsonValue.Create(12);
        var manual = new ApiVerifyStep { Id = "manual", Kind = "manual", Scenario = plan.Steps[0].Scenario, Name = "等待转换结束并核验存储文件", Instructions = "按本次recordId等待状态变为成功，检查结果文件；完成或超时后再决定是否继续。依据 Fixture.AsyncTask。" };
        plan.Steps.Insert(1, manual);
        var storageErrors = ApiVerifyRunner.ValidateForStorage(plan, workspace);
        var executionErrors = await runner.ValidateAsync(plan);
        if (storageErrors.Count != 0 || !executionErrors.Any(e => e.Contains("人工衔接"))) throw new Exception("人工环节未保留或被静默当成可执行：" + string.Join("；", storageErrors.Concat(executionErrors)));
        await store.WriteAsync(s => { s.Workspace.Plans[0] = plan; return true; });
        try { await runner.RunAsync(plan.Id); throw new Exception("人工逻辑被跳过运行"); } catch (InvalidOperationException) { }
        if (handler.Calls != 0) throw new Exception("含人工环节时已发送部分业务请求");
        plan.Steps.Remove(manual);
        await store.WriteAsync(s => { s.Workspace.Plans[0] = plan; return true; });
        var result = await runner.RunAsync(plan.Id);
        if (!result.Passed || handler.Calls != 2 || result.Variables["testToken"] != "***") throw new Exception("参数补齐后的完整链路或秘密脱敏失败");
        var reviewPlan = new ApiVerifyPlan { Id = "pending-permission", Name = "跨账号规则确认与依赖故障核查", Category = "权限与故障处理", EnvironmentId = "draft-env",
            Parameters = new() { new() { Name = "resourceId", Description = "隔离账号的测试资源标识" }, new() { Name = "expectedHttpStatus", Description = "根据确认的权限契约填写HTTP状态码，JSON整数，不能从当前响应倒推" } },
            Steps = new()
            {
                new() { Id = "prepare", Kind = "manual", Name = "确认权限预期并设置故障", Scenario = "S02 待确认权限", Instructions = "确认跨账号规则，准备隔离资源，按约定模拟依赖失败；记录注入范围及恢复操作。" },
                new() { Id = "probe", ApiId = "GET:/record", Name = "调用待核查接口", Scenario = "S02 待确认权限", Input = JsonNode.Parse("""{"query":{"id":"{{resourceId}}"}}""")!.AsObject(),
                    Assertions = new() { new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement("{{expectedHttpStatus}}") } } },
                new() { Id = "restore", Kind = "manual", Name = "核查副作用并恢复环境", Scenario = "S02 待确认权限", Instructions = "依据确认的权限规则检查是否泄露资源，保存证据并恢复依赖、清理隔离资源；失败也必须恢复。" }
            }, Coverage = new() { new() { ApiId = "GET:/record", Category = "权限与故障处理", Scenario = "S02 待确认权限", Evidence = "Fixture.Record permission contract and dependency failure branch" } } };
        var reviewBatch = new ApiVerifyPlanBatch { Plans = new() { reviewPlan }, Coverage = reviewPlan.Coverage };
        ApiVerifyPlanContext.PrepareBatch(reviewBatch, workspace.Apis.Where(a => a.Id == "GET:/record").ToList(), "draft-env", "规则和注入条件未就绪也保留计划");
        ApiVerifyPlanContext.SaveBatch(reviewBatch, workspace);
        await store.WriteAsync(s => { s.Workspace.Plans.Insert(0, reviewPlan); return true; });
        var reviewErrors = await runner.ValidateAsync(reviewPlan);
        if (reviewPlan.Steps.Count != 3 || !reviewErrors.Any(e => e.Contains("expectedHttpStatus")) || !reviewErrors.Any(e => e.Contains("人工衔接")))
            throw new Exception("未知权限预期或故障人工准备未作为完整待执行计划保存");
        try { await runner.RunAsync(reviewPlan.Id); throw new Exception("规则未确认仍发送请求"); } catch (InvalidOperationException) { }
        if (handler.Calls != 2) throw new Exception("待确认权限或故障计划产生了业务请求");
        plan.Parameters[1].Name = plan.Parameters[0].Name;
        if (ApiVerifyRunner.ValidateForStorage(plan, workspace).Count == 0) throw new Exception("重复参数名被接受");
        await store.WriteAsync(s => { s.ActiveProjectId = previous; return true; });
        Console.WriteLine("PASS: complete business draft with missing inputs, aggregated readiness errors, zero requests before readiness, manual logic retention, typed JSON parameters, extraction/expected references and parameter redaction.");
    }

    private sealed class Handler : HttpMessageHandler
    {
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (request.Method == HttpMethod.Post)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                if (body.RootElement.GetProperty("convertID").GetInt32() != 12 || request.Headers.GetValues("token").Single() != "fixture-account-secret") throw new Exception("参数类型或认证头错误");
            }
            else if (request.RequestUri!.Query != "?id=42") throw new Exception("未使用本次创建的 ID");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":{\"id\":42,\"convertID\":12}}") };
        }
    }
}
