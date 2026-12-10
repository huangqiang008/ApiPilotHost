using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FarmPaperlessService.ApiVerify;
using Microsoft.AspNetCore.DataProtection;

internal static class HeaderOverrideChecks
{
    internal static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR");
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", Path.Combine(Path.GetTempPath(), "apiverify-headers-" + Guid.NewGuid().ToString("N")));
        var store = new ApiVerifyStore(new EphemeralDataProtectionProvider());
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", previous);
        var plan = new ApiVerifyPlan { Id = "headers", Name = "请求头覆盖", EnvironmentId = "local", Parameters = new() { new() { Name = "stepToken", Description = "步骤身份", Value = JsonValue.Create("step-value") } }, Steps = new() {
            new() { Id = "s", ApiId = "GET:/headers", Input = JsonNode.Parse("""{"headers":{"ToKeN":"{{stepToken}}","X-Context":"step-context"}}""")!.AsObject(), Assertions = new() { new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) } } }
        } };
        await store.WriteAsync(s => { s.Workspace.Environments.Add(new() { Id = "local", BaseUrl = "http://fixture.invalid", Headers = new(StringComparer.OrdinalIgnoreCase) { ["token"] = "environment-value", ["X-Context"] = "environment-context" } }); s.Workspace.Apis.Add(new() { Id = "GET:/headers", Path = "/headers" }); s.Workspace.Plans.Add(plan); return true; });
        var handler = new Capture(); var runner = new ApiVerifyRunner(new HttpClient(handler), store);
        if (!(await runner.RunAsync(plan.Id)).Passed || !handler.Tokens.SequenceEqual(new[] { "step-value" }) || !handler.Contexts.SequenceEqual(new[] { "step-context" })) throw new Exception("步骤token或普通请求头被追加而未覆盖");
        plan.Steps[0].Input = new();
        await store.WriteAsync(s => { s.Workspace.Plans[0] = plan; return true; });
        await runner.RunAsync(plan.Id);
        if (!handler.Tokens.SequenceEqual(new[] { "environment-value" })) throw new Exception("未配置步骤token时没有继承环境token");
        plan.Parameters[0].Value = null;
        plan.Steps[0].Input = JsonNode.Parse("""{"headers":{"ToKeN":"{{stepToken}}"}}""")!.AsObject();
        await store.WriteAsync(s => { s.Workspace.Plans[0] = plan; return true; });
        if ((await runner.ValidateAsync(plan)).Count > 0 || !(await runner.RunAsync(plan.Id)).Passed || !handler.Tokens.SequenceEqual(new[] { "environment-value" })) throw new Exception("null认证参数没有继承环境token");
        if (await store.ReadAsync(s => s.Workspace.Plans[0].Parameters[0].Value is not null)) throw new Exception("环境秘密被复制到保存的参数");
        plan.Steps[0].Input["query"] = JsonNode.Parse("""{"id":"{{stepToken}}"}""");
        if (!(await runner.ValidateAsync(plan)).Any(e => e.Contains("待补参数"))) throw new Exception("业务输入错误继承了认证凭据");
        plan.Steps[0].Input.Remove("query");
        var noToken = new ApiVerifyEnvironment { Headers = new() };
        if (ApiVerifyRunner.InheritedHeaders(plan, noToken).Count != 0) throw new Exception("无公共token仍标记继承");
        plan.Parameters[0].Value = JsonValue.Create("invalid-explicit");
        await store.WriteAsync(s => { s.Workspace.Plans[0] = plan; return true; });
        await runner.RunAsync(plan.Id);
        if (!handler.Tokens.SequenceEqual(new[] { "invalid-explicit" })) throw new Exception("明确的失效token被环境覆盖");
        plan.Steps[0].Input = JsonNode.Parse("""{"headers":{"token":""}}""")!.AsObject();
        await store.WriteAsync(s => { s.Workspace.Plans[0] = plan; return true; });
        await runner.RunAsync(plan.Id);
        if (handler.Tokens.Length != 0) throw new Exception("明确空token仍继承环境凭据");
        Console.WriteLine("PASS: case-insensitive step header overrides environment, exactly one token; environment fallback and explicit empty token removal. No business requests.");
    }

    private sealed class Capture : HttpMessageHandler
    {
        internal string[] Tokens = Array.Empty<string>(), Contexts = Array.Empty<string>();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Tokens = request.Headers.TryGetValues("token", out var tokens) ? tokens.ToArray() : Array.Empty<string>();
            Contexts = request.Headers.TryGetValues("X-Context", out var contexts) ? contexts.ToArray() : Array.Empty<string>();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
    }
}
