using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using TestPilot.Api;

if (args is ["--database-upgrade", var provider, var port])
{
    await DatabaseUpgradeChecks.RunAsync(provider, int.Parse(port));
    return;
}
if (args is ["--coverage-batch", var profile])
{
    await CoverageBatchChecks.RunAsync(profile);
    return;
}
if (args is ["--directory-fixture"])
{
    Console.WriteLine(await DirectoryChecks.CreateFixtureAsync());
    return;
}
Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", Path.Combine(Path.GetTempPath(), "testpilot-current-" + Guid.NewGuid().ToString("N")));
var store = new TestPilotStore();
var workspace = new TestPilotWorkspace { ProjectId = "local", Environments = new() { new() { Id = "local", BaseUrl = "http://fixture.invalid" } },
    Apis = new() { new() { Id = "GET:/create", Path = "/create" }, new() { Id = "GET:/read", Path = "/read" }, new() { Id = "GET:/cleanup", Path = "/cleanup" } } };
TestPilotAssertion Status() => new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) };
var plan = new TestPilotPlan { Id = "current", Name = "创建查询清理", Category = "原分类 <历史>", EnvironmentId = "local", Steps = new() {
    new() { Id = "create", ApiId = "GET:/create", Scenario = "中文仅展示", Extract = new() { new() { Name = "taskId", JsonPath = "$.id" } }, Assertions = new() { Status() } },
    new() { Id = "read", ApiId = "GET:/read", Scenario = "中文仅展示", Input = JsonNode.Parse("""{"query":{"id":"{{taskId}}"}}""")!.AsObject(), Assertions = new() { Status() } },
    new() { Id = "cleanup", ApiId = "GET:/cleanup", Scenario = "中文仅展示", AlwaysRun = true, Assertions = new() { Status() } }
} };
workspace.Plans.Add(plan);
await store.WriteAsync(s => { s.Workspace = workspace; return true; });
var handler = new Fixture(); var runner = new TestPilotRunner(new HttpClient(handler), store);
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
Check((await runner.ValidateAsync(plan)).Count == 0, "单场景计划未就绪");
Check((await runner.RunAsync(plan.Id)).Passed && handler.Reads == 1 && handler.Cleanups == 1, "变量传递失败");
var firstRun = await store.ReadAsync(s => s.Workspace.Runs[0]);
Check(firstRun.PlanCategory == plan.Category && firstRun.EnvironmentId == "local" && firstRun.EnvironmentName == workspace.Environments[0].Name, "执行没有保存分类与环境快照");
await store.WriteAsync(s => { s.Workspace.Plans[0].Category = "新分类"; s.Workspace.Environments[0].Name = "新环境"; return true; });
var historicalRun = await store.ReadAsync(s => s.Workspace.Runs.First(r => r.Id == firstRun.Id));
Check(historicalRun.PlanCategory == firstRun.PlanCategory && historicalRun.EnvironmentName == firstRun.EnvironmentName, "修改计划或环境改变了历史记录");
var reopenedHistory = await new TestPilotStore().ReadAsync(s => s.Workspace.Runs.First(r => r.Id == firstRun.Id));
Check(reopenedHistory.PlanCategory == firstRun.PlanCategory && reopenedHistory.EnvironmentName == firstRun.EnvironmentName, "重新读取数据库丢失历史快照");
Check(TestPilotReports.Html(historicalRun).Contains("原分类 &lt;历史&gt;") && !TestPilotReports.Html(historicalRun).Contains("新环境"), "导出报告未使用转义后的历史快照");
var oldRun = JsonSerializer.Deserialize<TestPilotRun>("{\"PlanName\":\"旧记录\"}")!;
Check(oldRun.PlanCategory is null && oldRun.EnvironmentName is null && TestPilotReports.Html(oldRun).Contains("历史环境未记录"), "旧记录被伪造快照或无法导出");
Console.WriteLine("PASS: run category/environment snapshots survive plan/environment edits and database reopen; legacy metadata remains unknown; HTML escapes historical values.");
var reads = handler.Reads; handler.Fail = true;
var failed = await runner.RunAsync(plan.Id);
Check(!failed.Passed && failed.Steps[1].Skipped && handler.Reads == reads && handler.Cleanups == 2, "失败依赖跳过或清理失败");
handler.Timeout = true;
var timed = await runner.RunAsync(plan.Id);
Check(!timed.Passed && timed.Steps[0].Error!.Contains("超时") && handler.Cleanups == 3, "超时后未清理");
Check(timed.Steps[0].Request != null && failed.Steps[0].Request != null && failed.Steps[1].Request == null, "超时、失败或跳过步骤的请求快照错误");
handler.Fail = handler.Timeout = false;
foreach (var kind in new[] { "multi", "manual", "rows" })
{
    var old = JsonSerializer.Deserialize<TestPilotPlan>(JsonSerializer.Serialize(plan))!;
    if (kind == "multi") old.Steps[1].Scenario = "另一个场景";
    if (kind == "manual") { old.Steps[1].Kind = "manual"; old.Steps[1].ApiId = ""; old.Steps[1].Instructions = "人工确认"; }
    if (kind == "rows") old.DataRows.Add(new() { Id = "r", Name = "旧数据", Evidence = "旧依据" });
    var original = JsonSerializer.Serialize(old);
    await store.WriteAsync(s => { s.Workspace.Plans[0] = old; return true; });
    var calls = handler.Calls;
    Check((await runner.ValidateAsync(old)).Count > 0, "未阻止旧计划：" + kind);
    try { await runner.RunAsync(old.Id); throw new Exception("执行了不支持的旧计划"); } catch (InvalidOperationException) { }
    Check(handler.Calls == calls && JsonSerializer.Serialize(old) == original, "旧计划被执行或修改");
}
TestPilotCompactPolicy.Prepare(plan);
Check(plan.Steps.All(s => s.Scenario == "plan"), "计划内部作用域未统一");
await store.WriteAsync(s => { s.Workspace.Plans[0] = plan; return true; });
Check((await runner.RunAsync(plan.Id)).Passed, "内部固定标识未保留变量");
using var cancel = new CancellationTokenSource(); handler.OnCall = () => cancel.Cancel();
var beforeCalls = handler.Calls; var cancelled = await runner.RunAsync(plan.Id, cancel.Token);
Check(cancelled.Status == "cancelled" && handler.Calls == beforeCalls + 1, "取消后仍有请求");
handler.OnCall = null;
Console.WriteLine("PASS: one plan one scope; extraction; failure skip/cleanup; timeout; cancellation; legacy data/manual/multi-scenario blocked without altering saved data.");
// These checks use their own isolated stores and scan delegates.
ArchitectureChecks.Run(store);
using (var host = ControllerFixture.Create(store))
using (var scope = host.Services.CreateScope())
{
    var mcp = scope.ServiceProvider.GetRequiredService<IMcpService>();
    async Task CheckVersion(object parameters, string expected)
    {
        var request = JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = parameters });
        var response = await mcp.HandleAsync(request, default);
        var result = JsonSerializer.SerializeToElement(response?.Result);
        Check(result.GetProperty("protocolVersion").GetString() == expected, $"MCP 协议版本协商失败，输入 {parameters}，预期 {expected}");
    }
    foreach (var protocolVersion in new[] { "2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25" })
        await CheckVersion(new { protocolVersion }, protocolVersion);
    await CheckVersion(new { protocolVersion = "unknown" }, "2025-11-25");
    await CheckVersion(new { }, "2025-11-25");
    await CheckVersion(new { protocolVersion = 123 }, "2025-11-25");
    Console.WriteLine("PASS: MCP initialize negotiates four supported versions and defaults for unknown, missing or non-string versions.");
}
await ErrorLogChecks.RunAsync(store);
await StoreLockChecks.RunAsync(store);
await ProjectStorageChecks.RunAsync();
await DirectoryChecks.RunAsync();
await UpgradeChecks.RunAsync();
await ReuseChecks.RunAsync();
await CatalogStorageChecks.RunAsync();
await ExecutionIntegrityChecks.RunAsync();
await CatalogIntegrityChecks.RunAsync(store);
await ExecutionReviewChecks.RunAsync();
await DescriptionReferenceChecks.RunAsync();
await DescriptionSchemaChecks.RunAsync();
await HeaderOverrideChecks.RunAsync();
await RequestSnapshotChecks.RunAsync();
await RequestSigningChecks.RunAsync();
await AutoLoginChecks.RunAsync();
await LanAccessChecks.RunAsync();
await RuntimeSettingsChecks.RunAsync();
await RoleCredentialChecks.RunAsync();
UploadLimitChecks.Run();
await GenerationChecks.RunAsync();
await BatchExecutionChecks.RunAsync();
await RegressionChecks.RunAsync();
await WorkflowChecks.RunAsync(store);
CoverageBatchChecks.CheckMetrics();
await DataGroupChecks.RunAsync();
await PreparationChecks.RunAsync();
await ResultOverviewChecks.RunAsync();
await CleanupChecks.RunAsync();
await ApiCleanupChecks.RunAsync();
Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", null);
await WorkbenchFeatureChecks.RunAsync();

sealed class Fixture : HttpMessageHandler
{
    internal int Calls, Reads, Cleanups; internal bool Fail, Timeout; internal Action? OnCall;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++; OnCall?.Invoke(); var route = request.RequestUri!.AbsolutePath;
        if (route == "/create" && Timeout) throw new TaskCanceledException("timeout");
        if (route == "/read") { Reads++; if (request.RequestUri.Query != "?id=42") throw new Exception("变量未传递"); }
        if (route == "/cleanup") Cleanups++;
        return Task.FromResult(new HttpResponseMessage(route == "/create" && Fail ? HttpStatusCode.BadRequest : HttpStatusCode.OK) { Content = new StringContent(route == "/create" ? "{\"id\":42}" : "{}") });
    }
}
