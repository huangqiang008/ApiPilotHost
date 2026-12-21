using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class AutoLoginChecks
{
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fixture : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<string> Requests = new();
        internal int Logins;
        internal bool FailLogin;
        internal bool RejectNext;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var auth = req.Headers.Authorization?.ToString() ?? "-";
            if (req.RequestUri!.AbsolutePath == "/login")
            {
                Check(auth == "-" && !req.Headers.Contains("token"), "登录请求携带了环境令牌");
                var n = Interlocked.Increment(ref Logins);
                await Task.Delay(30, ct);
                var input = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!;
                Check(input["password"]!.ToString() == "private-test-only", "账号参数没有保留");
                var token = $"issued-{input["user"]}-{n}";
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
                    { code = FailLogin ? 400 : 200, data = new { token } })) };
            }
            Requests.Enqueue(auth);
            var status = RejectNext ? HttpStatusCode.Unauthorized : HttpStatusCode.OK;
            RejectNext = false;
            return new(status) { Content = new StringContent(JsonSerializer.Serialize(new { echo = auth })) };
        }
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    internal static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", Path.Combine(Path.GetTempPath(), "testpilot-auth-" + Guid.NewGuid().ToString("N")));
        try
        {
            var store = new TestPilotStore();
            TestPilotOperation Api(string path, string method = "GET") => new() { Id = method + ":" + path, Method = method, Path = path };
            var login = Api("/login", "POST");
            login.RequestContentType = "application/json";
            var read = Api("/read");
            read.Parameters.Add(new() { Name = "Authorization", Required = true, In = "header" });
            var write = Api("/write", "POST");
            var free = Api("/config");
            free.Parameters.Add(new() { Name = "Authorization", Required = true, In = "header" });
            login.Parameters.Add(new() { Name = "Authorization", Required = true, In = "header" });
            var optional = Api("/optional");
            var w = new TestPilotWorkspace { ProjectId = "local", Apis = [login, read, write, free, optional] };
            var env = new TestPilotEnvironment { Id = "env", BaseUrl = "http://fixture.invalid",
                RoleCredentials = [new() { Role = "buyer" }, new() { Role = "fixed", Token = "static", HeaderName = "Authorization", Prefix = "Bearer " }] };
            LoginAccountInput Account(string role, string user) => new(role,
                new JsonObject { ["body"] = new JsonObject { ["user"] = user, ["password"] = "private-test-only" } });
            var spec = new LoginSettingsInput(login.Id, "$.data.token", "$.code", "200", "Authorization", "Bearer ", 5,
                [Account("", "default"), Account("buyer", "buyer")]);
            env.Authentication = TestPilotRunner.ConfigureAuthentication(new([free.Id], spec), null, env, w);
            w.Environments.Add(env);
            TestPilotPlan Plan(string id, TestPilotOperation api, string role = "") => new() { Id = id, EnvironmentId = "env", Name = id,
                Steps = [new() { Id = "call", ApiId = api.Id, AuthRole = role, Assertions = [
                    new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) }] }] };
            var legacy = Plan("legacy", read);
            legacy.Parameters.Add(new() { Name = "oldToken", Description = "旧认证" });
            legacy.Steps[0].Input = JsonNode.Parse("""{"headers":{"authorization":"{{oldToken}}"}}""")!.AsObject();
            w.Plans = [legacy, Plan("second", read)];
            await store.WriteAsync(s => { s.Workspace = w; return true; });
            store = new TestPilotStore();
            w = await store.ReadPlanningAsync(default);
            var fixture = new Fixture();
            var clock = new Clock();
            var cache = new LoginTokenCache(clock);
            using var client = new HttpClient(fixture);
            TestPilotRunner Runner() => new(client, store, loginCache: cache);
            Task<TestPilotRun> Run(TestPilotPlan plan) => Runner().RunPreparedAsync(new(plan, w), default, deferSave: true);
            var preflight = new TestPilotRunner.Preflight(w.Plans[0], w);
            Check(preflight.Errors.Count == 0 && fixture.Logins == 0, "准备输入要求重复填写或触发了登录");
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Run(w.Plans[i % 2])));
            Check(results.All(r => r.Passed) && fixture.Logins == 1 && fixture.Requests.All(h => h == "Bearer issued-default-1"),
                "跨计划并发登录未合并或令牌未注入");
            Check(!JsonSerializer.Serialize(results).Contains("issued-") && w.Plans[0].Parameters[0].Value == null &&
                w.Plans[0].Steps[0].Input.ToString().Contains("oldToken"), "运行结果泄密或改写了旧计划");
            Check((await Runner().RunAsync("second")).Passed && fixture.Logins == 1, "独立执行没有复用令牌");
            await Run(Plan("buyer", read, "buyer"));
            Check(fixture.Requests.Last() == "Bearer issued-buyer-2", "角色身份串用");
            await Run(Plan("fixed", read, "fixed"));
            Check(fixture.Requests.Last() == "Bearer static", "固定令牌被覆盖");
            await Run(Plan("config", free, "buyer"));
            Check(fixture.Requests.Last() == "-", "配置接口携带了凭据");
            await Run(Plan("anonymous", optional, "anonymous"));
            Check(fixture.Requests.Last() == "-", "未登录步骤携带了凭据");
            var invalid = Plan("invalid", read);
            invalid.Steps[0].Input = JsonNode.Parse("""{"headers":{"Authorization":"Bearer invalid"}}""")!.AsObject();
            await Run(invalid);
            Check(fixture.Requests.Last() == "Bearer invalid" && fixture.Logins == 2, "负例被自动认证替换");
            clock.Now = clock.Now.AddMinutes(6);
            await Run(legacy);
            Check(fixture.Requests.Last() == "Bearer issued-default-3", "令牌到期未刷新");
            fixture.RejectNext = true;
            Check((await Run(legacy)).Passed && fixture.Requests.Last() == "Bearer issued-default-4", "读请求 401 未刷新重试");
            fixture.RejectNext = true;
            int count = fixture.Requests.Count;
            Check(!(await Run(Plan("write", write))).Passed && fixture.Requests.Count == count + 1, "写请求被重复发送");
            fixture.FailLogin = true;
            var failed = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Run(legacy)));
            Check(failed.All(r => !r.Passed && !r.Steps.Single().RequestSent) && fixture.Requests.Count == count + 1 &&
                fixture.Logins == 5 && !JsonSerializer.Serialize(failed).Contains("private-test-only"),
                "登录失败未合并、请求了业务接口或泄密");
            fixture.FailLogin = false;
            Check((await Run(legacy)).Passed && fixture.Logins == 6, "登录失败污染后续计划");
            var negative = Plan("expected401", read);
            negative.Steps[0].Assertions[0].Expected = JsonSerializer.SerializeToElement(401);
            fixture.RejectNext = true;
            count = fixture.Requests.Count;
            Check((await Run(negative)).Passed && fixture.Requests.Count == count + 1 && fixture.Logins == 6,
                "预期 401 的步骤被重发");
            var savedEnv = w.Environments.Single();
            var auth = savedEnv.Authentication!;
            var settings = auth.Login!;
            var storedLogin = w.Apis.Single(a => a.Id == login.Id);
            storedLogin.Path = "/changed";
            Check(new TestPilotRunner.Preflight(legacy, w).Errors.Contains(LoginSettings.ChangedMessage) &&
                new TestPilotRunner.Preflight(Plan("skip", free), w).Errors.Count == 0 && fixture.Logins == 6,
                "变更登录接口后未阻止凭据发送或误伤免认证接口");
            storedLogin.Path = login.Path;
            savedEnv.Authentication = auth with { NoDefault = true, Login = settings with {
                Accounts = settings.Accounts.Where(a => a.Role != "").ToArray() } };
            savedEnv.Headers["token"] = "static";
            Check((await Run(Plan("noDefault", optional))).Passed && fixture.Requests.Last() == "-" && fixture.Logins == 6,
                "关闭公共认证后仍注入凭据");
            savedEnv.Headers.Clear();
            savedEnv.Authentication = auth;
            Check((await Run(legacy)).Passed && fixture.Logins == 7, "预期 401 后仍复用失效令牌");
            w.ProjectId = "other";
            savedEnv.Authentication = auth with { Login = settings with { ProjectId = w.ProjectId } };
            Check((await Run(legacy)).Passed && fixture.Logins == 8, "跨项目复用了缓存");
            w.ProjectId = settings.ProjectId;
            savedEnv.Authentication = auth;
            var otherEnv = Plan("otherEnv", read);
            savedEnv.Id = otherEnv.EnvironmentId = "another";
            Check((await Run(otherEnv)).Passed && fixture.Logins == 9, "跨环境复用了缓存");
            savedEnv.Id = "env";
            Check((await Run(legacy)).Passed && fixture.Requests.Last() == "Bearer issued-default-7", "原环境缓存被覆盖");
            savedEnv.BaseUrl = "http://changed.invalid";
            Check((await Run(legacy)).Passed && fixture.Logins == 10, "环境配置变更未刷新");
            using var host = ControllerFixture.Create(store);
            using var scope = host.Services.CreateScope();
            var context = await scope.ServiceProvider.GetRequiredService<PlanGenerationService>()
                .ContextAsync(JsonSerializer.SerializeToElement(new { project_id = "local" }), default);
            var metadata = JsonSerializer.Serialize(context);
            Check(metadata.Contains("autoLogin") && !metadata.Contains("private-test-only") && !metadata.Contains("issued-"), "MCP 泄漏凭据");
            Console.WriteLine("PASS: concurrent auto-login, cross-plan reuse, expiry, 401, write protection, role isolation, redaction and failed login.");
        }
        finally { Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous); }
    }
}
