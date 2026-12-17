// Historical full-workbench contract, retained as reference; not the current product test entry.
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FarmPaperlessService.ApiVerify;
using Microsoft.AspNetCore.DataProtection;

Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", Path.Combine(Path.GetTempPath(), "ApiVerifyAiContract-" + Guid.NewGuid().ToString("N")));
var store = new ApiVerifyStore(new EphemeralDataProtectionProvider());
await store.WriteAsync(state =>
{
    state.Ai = new ApiVerifyAiConfigurationRequest { BaseUrl = "https://ai.example.test/v1", Model = "test-model", ApiKey = "fixture-key" };
    state.Workspace.Environments.Add(new ApiVerifyEnvironment { Id = "test", Name = "测试", BaseUrl = "http://127.0.0.1:17883", Variables = new() { ["password"] = "MUST_NOT_LEAK" } });
    state.Workspace.Apis.Add(new ApiVerifyOperation { Id = "GET:/fixture", Method = "GET", Path = "/fixture", Name = "查询" });
    return true;
});
var handler = new FakeHandler();
var service = new ApiVerifyAiService(new FakeFactory(handler), store);
var firstBatch = await service.GenerateAsync(new ApiVerifyGenerateRequest { Goal = "查询并校验", TestCases = "TC-001：调用查询接口，预期 HTTP 200。", EnvironmentId = "test" }, CancellationToken.None);
var plan = firstBatch.Plans.Single();
if (handler.Uri != "https://ai.example.test/v1/chat/completions" || handler.Body.Contains("MUST_NOT_LEAK") || !handler.Body.Contains("password")) throw new Exception("AI 请求契约或变量隔离失败");
if (plan.Source != "ai" || plan.Steps.Count != 1 || !await store.ReadAsync(s => s.Workspace.Plans.Any(p => p.Id == plan.Id))) throw new Exception("AI 计划未保存");
await StoreLockChecks.RunAsync(store);
handler.Invalid = true;
try { await service.GenerateAsync(new ApiVerifyGenerateRequest { Goal = "查询", TestCases = "TC-001：调用查询接口，预期 HTTP 200。", EnvironmentId = "test" }, CancellationToken.None); throw new Exception("未知 API 未被拒绝"); }
catch (InvalidDataException) { }
var sourceDir = Path.Combine(Path.GetTempPath(), "ApiVerifyDescription-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(sourceDir);
await File.WriteAllTextAsync(Path.Combine(sourceDir, "Example.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
await File.WriteAllTextAsync(Path.Combine(sourceDir, "Example.cs"), "public class Request { public string modelCode { get; set; } }\n// modelCode is the model identifier\n// fixture: returns HTTP 200 for query\n");
await File.AppendAllTextAsync(Path.Combine(sourceDir, "Example.cs"), "// fixture calls LoadBusiness()\n");
await File.WriteAllTextAsync(Path.Combine(sourceDir, "Business.cs"), "public string LoadBusiness() {\n" + string.Join("\n", Enumerable.Repeat("// business preparation", 35)) + "\nreturn \"resource not found\";\n}");
const string openApi = """
{"openapi":"3.0.1","paths":{"/fixture":{"post":{"requestBody":{"content":{"application/json":{"schema":{"$ref":"#/components/schemas/Request"}}}},"responses":{"200":{"description":"OK"}}}}},"components":{"schemas":{"Request":{"type":"object","properties":{"modelCode":{"type":"string"},"fileType":{"type":"integer","description":"已有说明"}}}}}}
""";
using (var doc = JsonDocument.Parse(openApi)) await store.WriteAsync(state => {
    state.Projects[0].SourcePath = sourceDir;
    ApiVerifyOpenApiImporter.Import(state.Workspace, doc.RootElement);
    return true;
});
handler.Invalid = false;
var planRequest = new ApiVerifyGenerateRequest { EnvironmentId = "test", ApiIds = new() { "GET:/fixture" } };
var codeBatch = await service.GenerateAsync(planRequest, CancellationToken.None);
var codePlan = codeBatch.Plans[0];
using (var prompt = JsonDocument.Parse(handler.Body))
using (var input = JsonDocument.Parse(prompt.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!))
{
    if (input.RootElement.GetProperty("basis").GetString() != "sourceCode" || input.RootElement.GetProperty("sources").GetArrayLength() == 0 || !codePlan.Description.Contains("源码片段")) throw new Exception("无测例时未使用源码");
    if (!input.RootElement.GetProperty("sources").GetRawText().Contains("resource not found") || codeBatch.Plans.Count != 2 || codeBatch.Coverage.Count != 2 || codeBatch.Plans.Any(p => p.Steps.Select(s => s.Scenario).Distinct().Count() != 1))
        throw new Exception("业务方法分支上下文或多场景生成契约丢失");
    var instructions = prompt.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
    foreach (var direction in new[] { "核心业务闭环", "参数校验与边界", "业务规则与状态流转", "身份、权限与数据隔离", "数据正确性与一致性", "接口协作与异步处理", "重复操作与并发控制", "外部依赖与故障处理", "资源生命周期与清理" })
        if (!instructions.Contains(direction)) throw new Exception("生成缺少测试分析视角：" + direction);
    if (!instructions.Contains("不是必填目录")) throw new Exception("仍将分析视角当作固定目录");
    if (!instructions.Contains("权限契约或预期结果尚未明确时，仍须纳入独立计划") || !instructions.Contains("故障注入、跨账号数据、恢复条件或并发运行能力未就绪"))
        throw new Exception("权限预期待确认或故障准备不足仍可能被当成不设计场景的理由");
}
var beforeInvalidBatch = await store.ReadAsync(s => s.Workspace.Plans.Count);
handler.PendingCompleteFlow = true;
var pendingGenerated = await service.GenerateAsync(planRequest, CancellationToken.None);
handler.PendingCompleteFlow = false;
if (pendingGenerated.Plans[0].Parameters.Count != 1 || pendingGenerated.Plans[0].Parameters[0].Value is not null || pendingGenerated.Plans[0].Steps.Count != 2 || pendingGenerated.Plans[0].Steps[1].Kind != "manual")
    throw new Exception("内置生成未保存带待补参数和人工环节的完整逻辑");
beforeInvalidBatch = await store.ReadAsync(s => s.Workspace.Plans.Count);
handler.InvalidLastPlan = true;
try { await service.GenerateAsync(planRequest, CancellationToken.None); throw new Exception("第二条计划无效时仍保存了整批计划"); }
catch (InvalidDataException) { }
handler.InvalidLastPlan = false;
handler.CombinedPlan = true;
try { await service.GenerateAsync(planRequest, CancellationToken.None); throw new Exception("不同场景仍被塞进一条生成计划"); }
catch (InvalidDataException) { }
handler.CombinedPlan = false;
if (await store.ReadAsync(s => s.Workspace.Plans.Count) != beforeInvalidBatch) throw new Exception("无效批次留下部分计划");
var caseDirectory = Path.Combine(sourceDir, "testcases");
Directory.CreateDirectory(caseDirectory);
var casePath = Path.Combine(caseDirectory, "query.md");
await File.WriteAllTextAsync(casePath, "TC-AUTO：查询接口预期 HTTP 200。");
await service.GenerateAsync(planRequest, CancellationToken.None);
if (handler.Body.Contains("TC-AUTO")) throw new Exception("源码优先模式错误使用了自动发现测例");
planRequest.PreferSourceCode = false;
var autoCaseBatch = await service.GenerateAsync(planRequest, CancellationToken.None);
if (!handler.Body.Contains("TC-AUTO") || !autoCaseBatch.Plans[0].Description.Contains("自动发现")) throw new Exception("项目测例未自动读取");
planRequest.TestCases = "TC-MANUAL：必须以用户指定的测例为准，预期 HTTP 200。";
await service.GenerateAsync(planRequest, CancellationToken.None);
if (!handler.Body.Contains("TC-MANUAL") || handler.Body.Contains("TC-AUTO")) throw new Exception("显式测例未优先，或混入自动测例");
planRequest.TestCases = "";
planRequest.TestCaseFiles.Add(Path.Combine("testcases", "query.md"));
var fileBatch = await service.GenerateAsync(planRequest, CancellationToken.None);
if (!handler.Body.Contains("TC-AUTO") || !fileBatch.Plans[0].Description.Contains("用户提供的测例")) throw new Exception("指定测例文件未使用");
var beforeBadFile = handler.RequestCount;
planRequest.TestCaseFiles[0] = "missing.md";
try { await service.GenerateAsync(planRequest, CancellationToken.None); throw new Exception("不存在的测例未被拒绝"); }
catch (FileNotFoundException) { }
planRequest.TestCaseFiles[0] = "cases.xlsx";
try { await service.GenerateAsync(planRequest, CancellationToken.None); throw new Exception("不支持的测例格式未被拒绝"); }
catch (ArgumentException) { }
planRequest.TestCaseFiles.Clear();
planRequest.TestCases = new string('x', 100_001);
try { await service.GenerateAsync(planRequest, CancellationToken.None); throw new Exception("超限测例未被拒绝"); }
catch (ArgumentException) { }
if (handler.RequestCount != beforeBadFile) throw new Exception("测例读取失败后仍然调用了 AI");
planRequest.TestCases = "";
planRequest.PreferSourceCode = true;
await store.WriteAsync(state => { state.Projects.Add(new ApiVerifyProject { Id = "plan-other" }); return true; });
handler.OnPlanRequest = () => store.WriteAsync(state => { state.ActiveProjectId = "plan-other"; return true; });
var pinnedBatch = await service.GenerateAsync(planRequest, CancellationToken.None);
if (pinnedBatch.Plans.Count != 2) throw new Exception("项目隔离验证没有生成多条计划");
await store.ReadAsync(state => {
    if (state.Workspace.Plans.Count != 0 || pinnedBatch.Plans.Any(plan => !state.Projects[0].Workspace.Plans.Any(p => p.Id == plan.Id))) throw new Exception("生成计划期间切换项目导致保存到错误项目");
    return true;
});
handler.OnPlanRequest = null;
await store.WriteAsync(state => { state.ActiveProjectId = state.Projects[0].Id; return true; });
handler.OutsideSelection = true;
try { await service.GenerateAsync(planRequest, CancellationToken.None); throw new Exception("范围外的已知接口被接受"); }
catch (InvalidDataException) { }
handler.OutsideSelection = false;
Console.WriteLine("PASS: explicit cases, local case files, case auto-discovery, source fallback, input errors before AI, selected API scope and project-pinned plan saving.");
await SmokeScenarioChecks.RunAsync(store);
await DraftPlanChecks.RunAsync(store);
await WorkbenchFeatureChecks.RunAsync();
await DataDrivenChecks.RunAsync();
await ExecutionReviewChecks.RunAsync();
const string responseDocument = """
{"openapi":"3.0.1","paths":{"/response":{"get":{"description":"已有接口说明","responses":{"200":{"description":"OK","content":{"application/json":{"schema":{"type":"object","properties":{"data":{"type":"object","description":"[代码推断] 已展开","properties":{"total":{"type":"integer"},"list":{"type":"array","items":{"$ref":"#/components/schemas/ResponseItem"}},"choice":{"anyOf":[{"type":"object","properties":{"value":{"type":"string","description":"取值摘要","x-apiverify-description-origin":"code-assignment"}}}]}}}}}},"text/json":{"schema":{"type":"object","properties":{"data":{"type":"object","description":"父对象已有说明","properties":{"total":{"type":"integer"},"list":{"type":"array","items":{"$ref":"#/components/schemas/ResponseItem"}}}}}}}}},"400":{"description":"Bad Request","content":{"application/json":{"schema":{"type":"object","properties":{"error":{"type":"string"}}}}}}}}}},"components":{"schemas":{"ResponseItem":{"type":"object","properties":{"name":{"type":"string"},"fixed":{"type":"string","description":"保留正式说明"},"child":{"$ref":"#/components/schemas/ResponseItem"}}}}}}
""";
using (var doc = JsonDocument.Parse(responseDocument)) await store.WriteAsync(state => {
    var project = new ApiVerifyProject { Id = "response-test", SourcePath = sourceDir };
    ApiVerifyOpenApiImporter.Import(project.Workspace, doc.RootElement);
    state.Projects.Add(project); state.ActiveProjectId = project.Id;
    state.Ai = new ApiVerifyAiConfigurationRequest(); return true;
});
await File.AppendAllTextAsync(Path.Combine(sourceDir, "Example.cs"), "\n// response fixture: total is record count; name is display name; error is failure reason; value is selected value.\n");
var responseService = new ApiVerifyDescriptionService(new FakeFactory(handler), store);
var beforeResponseCalls = handler.RequestCount;
var responseContext = JsonSerializer.SerializeToElement(await responseService.PrepareAsync("GET:/response", CancellationToken.None), new JsonSerializerOptions(JsonSerializerDefaults.Web));
var responseTargets = responseContext.GetProperty("input").GetProperty("targets").EnumerateArray().ToArray();
var responseItems = new JsonArray();
foreach (var item in responseTargets)
{
    var name = item.GetProperty("name").GetString()!;
    if (name.EndsWith(".fixed")) throw new Exception("正式返回说明进入待补充项");
    if (new[] { ".total", ".name", ".error", ".value" }.Any(suffix => name.EndsWith(suffix)))
        responseItems.Add(new JsonObject { ["id"] = item.GetProperty("id").GetString(), ["description"] = "测试返回字段说明", ["evidence"] = "total is record count; name is display name; error is failure reason; value is selected value." });
}
if (responseItems.Count != 5) throw new Exception("返回字段遍历遗漏或重复：" + responseContext);
var savedResponse = JsonSerializer.SerializeToElement(await responseService.SaveAsync("response-test", "GET:/response", responseContext.GetProperty("revision").GetString()!, responseItems, CancellationToken.None), new JsonSerializerOptions(JsonSerializerDefaults.Web));
if (savedResponse.GetProperty("added").GetInt32() != 5 || handler.RequestCount != beforeResponseCalls) throw new Exception("返回说明未保存或意外调用 AI 服务");
using (var doc = JsonDocument.Parse(responseDocument)) await store.WriteAsync(state => { ApiVerifyOpenApiImporter.Import(state.Workspace, doc.RootElement); return true; });
await store.ReadAsync(state => {
    var responses = state.Workspace.Apis[0].Responses;
    foreach (var media in new[] { "application/json", "text/json" })
        if (!responses.GetProperty("200").GetProperty("content").GetProperty(media).GetProperty("schema").GetProperty("properties").GetProperty("data").GetProperty("properties").GetProperty("total").GetProperty("description").GetString()!.StartsWith("[AI 推断]")) throw new Exception("多媒体类型返回说明丢失");
    var value = responses.GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("properties").GetProperty("data").GetProperty("properties").GetProperty("choice").GetProperty("anyOf")[0].GetProperty("properties").GetProperty("value");
    if (value.GetProperty("description").GetString() != "[AI 推断] 测试返回字段说明" || value.TryGetProperty("x-apiverify-description-origin", out _)) throw new Exception("分支字段的摘要未升级");
    if (state.Workspace.Schemas.GetProperty("ResponseItem").GetProperty("properties").GetProperty("fixed").GetProperty("description").GetString() != "保留正式说明") throw new Exception("正式返回说明被覆盖");
    return true;
});
await store.WriteAsync(state => { state.ActiveProjectId = state.Projects[0].Id; state.Ai = new ApiVerifyAiConfigurationRequest { BaseUrl = "https://ai.example.test/v1", Model = "test-model", ApiKey = "fixture-key" }; return true; });
Console.WriteLine("PASS: unified response descriptions, annotated parent traversal, nested lists/refs, cyclic refs, anyOf, error responses, media types, summary upgrade and rescan preservation without AI config.");
handler.DescriptionMode = true;
var descriptionService = new ApiVerifyDescriptionService(new FakeFactory(handler), store);
await store.WriteAsync(state => { state.Ai = new ApiVerifyAiConfigurationRequest(); return true; });
var beforeClientCompletion = handler.RequestCount;
var completionTask = JsonSerializer.SerializeToElement(await descriptionService.PrepareAsync(null, CancellationToken.None), new JsonSerializerOptions(JsonSerializerDefaults.Web));
if (completionTask.GetProperty("mode").GetString() != "client_ai" || completionTask.GetProperty("completed").GetBoolean() ||
    completionTask.GetProperty("total").GetInt32() != 2 || completionTask.GetProperty("apis").GetArrayLength() != 2)
    throw new Exception("默认补充工作流未返回完整任务清单，或错误宣称已完成");
var taskProjectId = completionTask.GetProperty("projectId").GetString()!;
await store.WriteAsync(state => { state.ActiveProjectId = "plan-other"; return true; });
var pinnedContext = JsonSerializer.SerializeToElement(await descriptionService.GetContextAsync("POST:/fixture", CancellationToken.None, taskProjectId), new JsonSerializerOptions(JsonSerializerDefaults.Web));
if (pinnedContext.GetProperty("projectId").GetString() != taskProjectId) throw new Exception("工作流项目发生漂移");
await store.WriteAsync(state => { state.ActiveProjectId = taskProjectId; return true; });
var directContext = JsonSerializer.SerializeToElement(await descriptionService.PrepareAsync("POST:/fixture", CancellationToken.None), new JsonSerializerOptions(JsonSerializerDefaults.Web));
if (directContext.GetProperty("input").GetProperty("targets").GetArrayLength() == 0) throw new Exception("单接口兼容入口未返回缺失项");
var agentContext = JsonSerializer.SerializeToElement(await descriptionService.GetContextAsync("POST:/fixture", CancellationToken.None), new JsonSerializerOptions(JsonSerializerDefaults.Web));
var target = agentContext.GetProperty("input").GetProperty("targets").EnumerateArray().First(t => t.GetProperty("name").GetString()!.EndsWith(".modelCode"));
var agentItems = new JsonArray(new JsonObject { ["id"] = target.GetProperty("id").GetString(), ["description"] = "模型标识", ["evidence"] = "modelCode is the model identifier" });
var projectId = agentContext.GetProperty("projectId").GetString()!;
var revision = agentContext.GetProperty("revision").GetString()!;
var unsupported = new JsonArray(new JsonObject { ["id"] = target.GetProperty("id").GetString(), ["description"] = "无依据", ["evidence"] = "不存在的源码证据" });
var rejected = JsonSerializer.SerializeToElement(await descriptionService.SaveAsync(projectId, "POST:/fixture", revision, unsupported, CancellationToken.None), new JsonSerializerOptions(JsonSerializerDefaults.Web));
if (rejected.GetProperty("added").GetInt32() != 0) throw new Exception("无效证据被接受");
var agentResult = JsonSerializer.SerializeToElement(await descriptionService.SaveAsync(projectId, "POST:/fixture", revision, agentItems, CancellationToken.None), new JsonSerializerOptions(JsonSerializerDefaults.Web));
if (agentResult.GetProperty("added").GetInt32() != 1) throw new Exception("智能体说明未保存");
if (handler.RequestCount != beforeClientCompletion) throw new Exception("客户端补充工作流意外调用了独立 AI 服务");
Console.WriteLine("PASS: default description workflow without AI config/network, full-project manifest, single API context and pinned project context.");
try { await descriptionService.SaveAsync(projectId, "POST:/fixture", revision, agentItems, CancellationToken.None); throw new Exception("过期上下文被接受"); }
catch (InvalidOperationException) { }
await store.ReadAsync(state => {
    var properties = state.Workspace.Schemas.GetProperty("Request").GetProperty("properties");
    if (properties.GetProperty("modelCode").GetProperty("description").GetString() != "[AI 推断] 模型标识" || properties.GetProperty("fileType").GetProperty("description").GetString() != "已有说明") throw new Exception("智能体保存丢失说明或覆盖已有说明");
    return true;
});
using (var doc = JsonDocument.Parse(openApi)) await store.WriteAsync(state => { state.Workspace.Schemas = default; ApiVerifyOpenApiImporter.Import(state.Workspace, doc.RootElement); state.Ai = new ApiVerifyAiConfigurationRequest { BaseUrl = "https://ai.example.test/v1", Model = "test-model", ApiKey = "fixture-key" }; return true; });
await descriptionService.CompleteAsync("POST:/fixture", CancellationToken.None);
await store.ReadAsync(state => {
    var properties = state.Workspace.Schemas.GetProperty("Request").GetProperty("properties");
    if (!string.IsNullOrEmpty(state.Workspace.Apis.First(a => a.Id == "POST:/fixture").Description)) throw new Exception("没有源码证据的说明被接受");
    if (properties.GetProperty("modelCode").GetProperty("description").GetString() != "[AI 推断] 模型标识") throw new Exception("AI 字段说明未保存");
    if (properties.GetProperty("fileType").GetProperty("description").GetString() != "已有说明") throw new Exception("已有说明被覆盖");
    return true;
});
using (var doc = JsonDocument.Parse(openApi)) await store.WriteAsync(state => { ApiVerifyOpenApiImporter.Import(state.Workspace, doc.RootElement); return true; });
await store.ReadAsync(state => {
    if (!state.Workspace.Schemas.GetProperty("Request").GetProperty("properties").GetProperty("modelCode").TryGetProperty("description", out _)) throw new Exception("重新扫描后 AI 说明丢失");
    return true;
});
var assignmentDocument = openApi.Replace("\"modelCode\":{\"type\":\"string\"}", "\"modelCode\":{\"type\":\"string\",\"description\":\"[代码推断] 取值自 record.Id\",\"x-apiverify-description-origin\":\"code-assignment\"}");
using (var doc = JsonDocument.Parse(assignmentDocument))
    await store.WriteAsync(state => { ApiVerifyOpenApiImporter.Import(state.Workspace, doc.RootElement); return true; });
await store.ReadAsync(state => {
    var property = state.Workspace.Schemas.GetProperty("Request").GetProperty("properties").GetProperty("modelCode");
    if (property.GetProperty("description").GetString() != "[AI 推断] 模型标识" || property.TryGetProperty("x-apiverify-description-origin", out _)) throw new Exception("自动赋值摘要覆盖了已有业务说明");
    return true;
});
using (var doc = JsonDocument.Parse(openApi.Replace("\"modelCode\":{\"type\":\"string\"}", "\"modelCode\":{\"type\":\"string\",\"description\":\"正式说明\"}")))
    await store.WriteAsync(state => { ApiVerifyOpenApiImporter.Import(state.Workspace, doc.RootElement); return true; });
await store.ReadAsync(state => {
    if (state.Workspace.Schemas.GetProperty("Request").GetProperty("properties").GetProperty("modelCode").GetProperty("description").GetString() != "正式说明") throw new Exception("正式说明未优先");
    return true;
});
Console.WriteLine("PASS: source-backed AI descriptions, existing descriptions, rescan persistence and authoritative replacement.");
await File.AppendAllTextAsync(Path.Combine(sourceDir, "Example.cs"), "\n// fixture fail next complete: batch fixture actions\n");
void ResetBatch(ApiVerifyState state)
{
    using var document = JsonDocument.Parse(openApi);
    var batch = new ApiVerifyProject { Id = "batch", SourcePath = sourceDir };
    ApiVerifyOpenApiImporter.Import(batch.Workspace, document.RootElement);
    batch.Workspace.Apis.Add(new ApiVerifyOperation { Id = "GET:/fail", Method = "GET", Path = "/fail" });
    batch.Workspace.Apis.Add(new ApiVerifyOperation { Id = "POST:/next", Method = "POST", Path = "/next", RequestSchema = batch.Workspace.Apis[0].RequestSchema });
    batch.Workspace.Apis.Add(new ApiVerifyOperation { Id = "GET:/complete", Method = "GET", Path = "/complete", Description = "完整说明" });
    state.Projects.RemoveAll(p => p.Id == "batch");
    state.Projects.Add(batch);
    if (!state.Projects.Any(p => p.Id == "other")) state.Projects.Add(new ApiVerifyProject { Id = "other", SourcePath = sourceDir });
    state.ActiveProjectId = "batch";
}
await store.WriteAsync(state => { ResetBatch(state); return true; });
handler.BatchMode = true;
handler.OnDescriptionRequest = async id => {
    if (id == "POST:/fixture") await store.WriteAsync(state => { state.ActiveProjectId = "other"; return true; });
};
var batchResult = JsonSerializer.SerializeToElement(await descriptionService.CompleteAsync(null, CancellationToken.None), new JsonSerializerOptions(JsonSerializerDefaults.Web));
if (batchResult.GetProperty("total").GetInt32() != 4 || batchResult.GetProperty("succeeded").GetInt32() != 3 || batchResult.GetProperty("failed").GetInt32() != 1 || batchResult.GetProperty("added").GetInt32() != 4)
    throw new Exception("全项目补充统计错误：" + batchResult);
if (handler.BatchTargets["POST:/next"].Any(t => t.Contains("模型 Request")) || handler.BatchTargets.ContainsKey("GET:/complete")) throw new Exception("已有说明或共享模型重复提交给 AI");
await store.ReadAsync(state => {
    var batch = state.Projects.First(p => p.Id == "batch");
    if (batch.Workspace.Apis.First(a => a.Id == "POST:/next").Description != "[AI 推断] 批量说明" || state.ActiveProjectId != "other" || state.Workspace.Apis.Count != 0) throw new Exception("批量补充跟随切换项目或失败后未继续");
    return true;
});
await store.WriteAsync(state => { ResetBatch(state); return true; });
using var batchCancellation = new CancellationTokenSource();
handler.OnDescriptionRequest = id => { if (id == "GET:/fail") batchCancellation.Cancel(); return Task.CompletedTask; };
try { await descriptionService.CompleteAsync(null, batchCancellation.Token); throw new Exception("取消后批量处理没有停止"); }
catch (OperationCanceledException) when (batchCancellation.IsCancellationRequested) { }
await store.ReadAsync(state => {
    var apis = state.Projects.First(p => p.Id == "batch").Workspace.Apis;
    if (string.IsNullOrEmpty(apis.First(a => a.Id == "POST:/fixture").Description) || !string.IsNullOrEmpty(apis.First(a => a.Id == "POST:/next").Description)) throw new Exception("取消后已完成结果丢失或继续处理后续接口");
    return true;
});
Console.WriteLine("PASS: all APIs by default, failure continuation, shared model reuse, complete API skip, project isolation and cancellation persistence.");
Console.WriteLine("PASS: AI request URL, secret isolation, generation, validation, persistence, unknown API rejection. No network calls.");

sealed class FakeFactory : IHttpClientFactory
{
    private readonly FakeHandler handler;
    public FakeFactory(FakeHandler handler) => this.handler = handler;
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}
sealed class FakeHandler : HttpMessageHandler
{
    public string Uri = "", Body = "";
    public bool Invalid;
    public bool DescriptionMode;
    public bool OutsideSelection;
    public bool InvalidLastPlan;
    public bool CombinedPlan;
    public bool PendingCompleteFlow;
    public int RequestCount;
    public Func<Task>? OnPlanRequest;
    public bool BatchMode;
    public Func<string, Task>? OnDescriptionRequest;
    public Dictionary<string, string[]> BatchTargets = new();
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri = request.RequestUri!.AbsoluteUri;
        RequestCount++;
        Body = await request.Content!.ReadAsStringAsync(cancellationToken);
        if (DescriptionMode)
        {
            using var outer = JsonDocument.Parse(Body);
            using var input = JsonDocument.Parse(outer.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            if (BatchMode)
            {
                var apiId = input.RootElement.GetProperty("api").GetProperty("id").GetString()!;
                BatchTargets[apiId] = input.RootElement.GetProperty("targets").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();
                if (OnDescriptionRequest is not null) await OnDescriptionRequest(apiId);
                cancellationToken.ThrowIfCancellationRequested();
                if (apiId == "GET:/fail") return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                var batchItems = input.RootElement.GetProperty("targets").EnumerateArray().Select(t => new { id = t.GetProperty("id").GetString(), description = "批量说明", evidence = "modelCode is the model identifier" }).ToArray();
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = JsonSerializer.Serialize(new { items = batchItems }) } } } })) };
            }
            var target = input.RootElement.GetProperty("targets").EnumerateArray().First(t => t.GetProperty("name").GetString()!.EndsWith(".modelCode"));
            var items = new[] { new { id = target.GetProperty("id").GetString()!, description = "模型标识", evidence = "modelCode is the model identifier" }, new { id = "d0", description = "伪造", evidence = "不存在的源码证据" }, new { id = "unknown", description = "伪造", evidence = "modelCode is the model identifier" } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = JsonSerializer.Serialize(new { items }) } } } })) };
        }
        if (OnPlanRequest is not null) await OnPlanRequest();
        var selectedApiId = Invalid ? "GET:/invented" : OutsideSelection ? "POST:/fixture" : "GET:/fixture";
        var steps = new[] { new { apiId = selectedApiId, scenario = "S01 正常查询", name = "查询", input = new { }, extract = Array.Empty<object>(), assertions = new[] { new { kind = "httpStatus", @operator = "equals", expected = 200 } } } }.ToList();
        using var planOuter = JsonDocument.Parse(Body);
        using var planInput = JsonDocument.Parse(planOuter.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
        if (planInput.RootElement.GetProperty("basis").GetString() == "sourceCode")
            steps.Add(new { apiId = selectedApiId, scenario = "S02 资源不存在", name = "资源缺失", input = new { }, extract = Array.Empty<object>(), assertions = new[] { new { kind = "httpStatus", @operator = "equals", expected = 404 } } });
        var coverage = steps.Select((s, i) => new { s.apiId, category = i == 0 ? "正常链路" : "资源不存在", s.scenario, evidence = "TC-001 / Example.cs fixture / Business.cs LoadBusiness", reason = "" }).ToList();
        var batch = new { plans = steps.Select((s,i) => new { name = i == 0 ? "正常逻辑 · 查询" : "异常测试 · 资源不存在", category = i == 0 ? "正常链路" : "资源不存在", steps = new[] { s } }), coverage };
        var batchNode = JsonSerializer.SerializeToNode(batch)!;
        if (PendingCompleteFlow)
        {
            batchNode["plans"]![0]!["parameters"] = new JsonArray(new JsonObject { ["name"] = "fixtureToken", ["description"] = "待用户填写的测试身份 token", ["value"] = null });
            batchNode["plans"]![0]!["steps"]![0]!["input"] = new JsonObject { ["headers"] = new JsonObject { ["token"] = "{{fixtureToken}}" } };
            batchNode["plans"]![0]!["steps"]!.AsArray().Add(new JsonObject { ["kind"] = "manual", ["name"] = "等待结果与清理", ["scenario"] = "S01 正常查询", ["instructions"] = "按本场景结果等待处理完成，检查产物，再清理隔离数据；依据 Fixture.AsyncWorkflow。" });
        }
        if (InvalidLastPlan) batchNode["plans"]![1]!["steps"]![0]!["input"] = new JsonObject { ["query"] = new JsonObject { ["id"] = "{{variableFromOtherPlan}}" } };
        if (CombinedPlan)
        {
            var allSteps = new JsonArray(steps.Select(s => JsonSerializer.SerializeToNode(s)).ToArray());
            batchNode["plans"]![0]!["steps"] = allSteps;
            batchNode["plans"]!.AsArray().RemoveAt(1);
        }
        var response = new { choices = new[] { new { message = new { content = batchNode.ToJsonString() } } } };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response)) };
    }
}
