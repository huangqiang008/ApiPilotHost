using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class RequestSigningChecks
{
    private const string Prefix = "/YunKu/OpenApi";
    private const string Secret = "signing-fixture-only";

    internal static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", Path.Combine(Path.GetTempPath(), "testpilot-sign-" + Guid.NewGuid().ToString("N")));
        try
        {
            var store = new TestPilotStore();
            var env = new TestPilotEnvironment { Id = "test", BaseUrl = "http://fixture.invalid",
                Signing = new(Prefix, Secret), RoleCredentials = [new() { Role = "user", Token = "role-value" }] };
            TestPilotStep Step(string id, string path, string role = "") => new()
            {
                Id = id, Name = id, ApiId = "GET:" + path, AuthRole = role,
                ApiSnapshot = new() { Id = "GET:" + path, Path = path },
                Assertions = [new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) }]
            };
            var poll = Step("poll", Prefix + "/Tasks", "user");
            poll.ApiSnapshot!.Parameters = [new() { In = "header", Name = "TIMESTAMPDATA", Required = true },
                new() { In = "header", Name = "apiKeyData", Required = true }];
            poll.Poll = new() { Path = "$.done", Equals = true, IntervalMs = 1100, MaxAttempts = 2 };
            poll.Extract = [new() { Name = "returned", JsonPath = "$.echo" }];
            var legacy = Step("legacy", Prefix + "/Legacy");
            legacy.Input["headers"] = JsonNode.Parse("""{"timeStampData":"old","APIKEYDATA":"{{sig}}"}""");
            var health = Step("health", Prefix + "/Common/Health/");
            health.Input["query"] = new JsonObject { ["check"] = "1" };
            var plan = new TestPilotPlan { Id = "signed", EnvironmentId = env.Id, Name = "动态签名",
                Parameters = [new() { Name = "sig", Description = "旧签名参数" }],
                Steps = [poll, legacy, health, Step("other", Prefix + "Other/Tasks"), Step("public", Prefix + "/Login", "anonymous")] };
            await store.WriteAsync(s => { s.Workspace.Environments.Add(env); s.Workspace.Plans.Add(plan); return true; });
            var reopened = new TestPilotStore();
            var w = await reopened.ReadPlanningAsync(default);
            var saved = w.Environments.Single();
            if (saved.Signing != env.Signing || TestPilotRunner.InheritedHeaders(plan, saved)["sig"] != "APIKEYDATA")
                throw new Exception("重新读取签名配置或识别旧计划失败");
            using var host = ControllerFixture.Create(reopened);
            using var scope = host.Services.CreateScope();
            var context = await scope.ServiceProvider.GetRequiredService<PlanGenerationService>()
                .ContextAsync(JsonSerializer.SerializeToElement(new { project_id = w.ProjectId }), default);
            var metadata = JsonSerializer.Serialize(context);
            if (metadata.Contains(Secret) || !metadata.Contains("timeStampData")) throw new Exception("计划生成上下文签名摘要错误");
            var handler = new Capture();
            using var client = new HttpClient(handler);
            var run = await new TestPilotRunner(client, reopened).RunAsync(plan.Id);
            if (!run.Passed || handler.Calls != 6 || handler.Signatures.Count != 3 || handler.Signatures[0] == handler.Signatures[1])
                throw new Exception("轮询签名未刷新或签名范围错误：" + string.Join(",", run.Steps.Select(s => s.Error)));
            var report = JsonSerializer.Serialize(run);
            if (run.Steps[0].Attempts != 2 || run.Steps[0].Request?["headers"]?["apiKeyData"]?.ToString() != "***")
                throw new Exception("轮询请求没有记录末次签名头或未脱敏");
            if (handler.Signatures.Any(report.Contains) || report.Contains(Secret)) throw new Exception("回显或提取的签名进入报告");
            legacy.Input["query"] = new JsonObject { ["q"] = "{{sig}}" };
            if (!TestPilotRunner.ValidateForExecution(plan, w).Any(e => e.Contains("待补参数 sig")))
                throw new Exception("签名错误满足了业务参数");
            saved.Signing = null;
            if (!TestPilotRunner.ValidateForExecution(plan, w).Any(e => e.Contains("缺少必填 headers")))
                throw new Exception("关闭签名后仍跳过校验");
            var custom = Step("custom", "/new/task", "user");
            custom.ApiSnapshot!.Parameters = [new() { In = "header", Name = "x-custom", Required = true }];
            custom.Input = JsonNode.Parse("""{"headers":{"X-Custom":"{{sig}}","X-Api-Key":"old"},"query":{"id":42}}""")!.AsObject();
            var scripted = new TestPilotPlan { Id = "custom", Name = "脚本", EnvironmentId = saved.Id,
                Parameters = plan.Parameters, Steps = [custom] };
            RequestSigning Rule(string source) => SigningScripts.Configure(new(true, "/", null, source), null, saved)!;
            foreach (var bad in new[] { "return {}", "return { Host: 1 }", "return { x: 1, X: 2 }",
                "return { 'Bad Name': 3 }", "return { 'X': }", "return { 'Content-Length': 1 }" })
            {
                try { Rule(bad); throw new Exception("错误脚本被接受"); }
                catch (BusinessException) { }
            }
            const string script = """
                const path = request.method + ':' + request.path + '?' + request.query
                return { 'X-Custom': sha256(env.appId + path), 'X-Api-Key': nonce, 'Extra': base64('test') }
                """;
            saved.Variables["appId"] = "app";
            saved.Signing = Rule(script);
            var customHandler = new ScriptCapture();
            using var customClient = new HttpClient(customHandler);
            var runner = new TestPilotRunner(customClient, reopened);
            Task<TestPilotRun> Execute() => runner.RunPreparedAsync(new(scripted, w), default, deferSave: true);
            var good = await Execute();
            if (!good.Passed || customHandler.Calls != 1 || customHandler.Returned.Any(v => JsonSerializer.Serialize(good).Contains(v)))
                throw new Exception("自定义脚本发送或脱敏失败：" + good.Steps.Single().Error);
            custom.Input["headers"]!.AsObject().Remove("X-Api-Key");
            foreach (var bad in new[] { "throw Error('fixture-sensitive-value');", "while (true) {}", "const x = missing();",
                "const x = 'bad\\r\\nvalue';", "const x = null;", "const x = undefined;" })
            {
                saved.Signing = Rule(bad + "\nreturn { 'X-Custom': x }");
                var stopped = await Execute();
                if (stopped.Passed || stopped.Steps.Single().RequestSent || customHandler.Calls != 1 ||
                    JsonSerializer.Serialize(stopped).Contains("fixture-sensitive-value"))
                    throw new Exception("脚本错误时未阻止请求或泄漏异常内容");
            }
            Console.WriteLine("PASS: user-defined script headers, environment variables, redaction, timeout and no dispatch on script failure.");
            Console.WriteLine("PASS: signed plan, poll refresh, role, legacy input, path filtering, redaction and storage.");
        }
        finally { Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous); }
    }

    private sealed class ScriptCapture : HttpMessageHandler
    {
        internal int Calls;
        internal string[] Returned = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls++;
            Returned = new[] { "X-Custom", "X-Api-Key", "Extra" }.Select(key => req.Headers.GetValues(key).Single()).ToArray();
            if (Returned[0] != Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("appGET:/new/task?id=42"u8)) ||
                Returned[1].Length != 32 || Returned[2] != "dGVzdA==") throw new Exception("签名输入不正确");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(JsonSerializer.Serialize(new { echoed = Returned })) });
        }
    }

    private sealed class Capture : HttpMessageHandler
    {
        internal int Calls;
        internal readonly List<string> Signatures = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls++;
            var signature = req.Headers.TryGetValues("apiKeyData", out var values) ? values.Single() : null;
            if (Calls <= 3)
            {
                if (signature?.Length != 16 || !long.TryParse(req.Headers.GetValues("timeStampData").Single(), out _) ||
                    Calls <= 2 && req.Headers.GetValues("token").Single() != "role-value")
                    throw new Exception("签名头或角色错误");
                Signatures.Add(signature);
            }
            else if (signature != null || req.Headers.Contains("timeStampData")) throw new Exception("不应签名");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(JsonSerializer.Serialize(new { done = Calls > 1, echo = signature })) });
        }
    }
}
