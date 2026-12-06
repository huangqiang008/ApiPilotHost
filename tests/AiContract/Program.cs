using System.Net;
using System.Text.Json;
using FarmPaperlessService.ApiPilot;
using Microsoft.AspNetCore.DataProtection;

Environment.SetEnvironmentVariable("APIPILOT_DATA_DIR", Path.Combine(Path.GetTempPath(), "ApiPilotAiContract-" + Guid.NewGuid().ToString("N")));
var store = new ApiPilotStore(new EphemeralDataProtectionProvider());
await store.WriteAsync(state =>
{
    state.Ai = new ApiPilotAiConfigurationRequest { BaseUrl = "https://ai.example.test/v1", Model = "test-model", ApiKey = "fixture-key" };
    state.Workspace.Environments.Add(new ApiPilotEnvironment { Id = "test", Name = "测试", BaseUrl = "http://127.0.0.1:17883", Variables = new() { ["password"] = "MUST_NOT_LEAK" } });
    state.Workspace.Apis.Add(new ApiPilotOperation { Id = "GET:/fixture", Method = "GET", Path = "/fixture", Name = "查询" });
    return true;
});
var handler = new FakeHandler();
var service = new ApiPilotAiService(new FakeFactory(handler), store);
var plan = await service.GenerateAsync(new ApiPilotGenerateRequest { Goal = "查询并校验", EnvironmentId = "test" }, CancellationToken.None);
if (handler.Uri != "https://ai.example.test/v1/chat/completions" || handler.Body.Contains("MUST_NOT_LEAK") || !handler.Body.Contains("password")) throw new Exception("AI 请求契约或变量隔离失败");
if (plan.Source != "ai" || plan.Steps.Count != 1 || !await store.ReadAsync(s => s.Workspace.Plans.Any(p => p.Id == plan.Id))) throw new Exception("AI 计划未保存");
handler.Invalid = true;
try { await service.GenerateAsync(new ApiPilotGenerateRequest { Goal = "查询", EnvironmentId = "test" }, CancellationToken.None); throw new Exception("未知 API 未被拒绝"); }
catch (InvalidDataException) { }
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
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri = request.RequestUri!.AbsoluteUri;
        Body = await request.Content!.ReadAsStringAsync(cancellationToken);
        var plan = new { name = "测试流程", steps = new[] { new { apiId = Invalid ? "GET:/invented" : "GET:/fixture", name = "查询", input = new { }, extract = Array.Empty<object>(), assertions = new[] { new { kind = "httpStatus", @operator = "equals", expected = 200 } } } } };
        var response = new { choices = new[] { new { message = new { content = JsonSerializer.Serialize(plan) } } } };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response)) };
    }
}
