using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using TestPilot.Api;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

internal static class RoleCredentialChecks
{
    internal static async Task RunAsync()
    {
        static void Check(bool ok, string error) { if (!ok) throw new Exception(error); }
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", Path.Combine(Path.GetTempPath(), "testpilot-roles-" + Guid.NewGuid().ToString("N")));
        var protector = new EphemeralDataProtectionProvider();
        var store = new TestPilotStore(protector);
        var environment = new TestPilotEnvironment { Id = "roles", Name = "角色环境", BaseUrl = "http://fixture.invalid", Headers = new() {
            ["token"] = "wrong-default", ["Authorization"] = "wrong-auth", ["Cookie"] = "wrong-cookie", ["X-Identity"] = "wrong-custom", ["X-Context"] = "keep-context"
        }, RoleCredentials = new() {
            new() { Role = "管理员", Token = "admin-secret" },
            new() { Role = "普通用户", HeaderName = "Authorization", Prefix = "Bearer ", Token = "user-secret" },
            new() { Role = "自定义", HeaderName = "X-Identity", Token = "custom-secret" }
        } };
        var plan = new TestPilotPlan { Id = "roles-plan", Name = "多角色计划", EnvironmentId = environment.Id, Steps = new() {
            Step("admin", "管理员"), Step("user", "普通用户"), Step("anonymous", "anonymous"), Step("custom", "自定义")
        } };
        await store.WriteAsync(s => { s.Workspace.Environments.Add(environment); s.Workspace.Apis.Add(new() { Id = "GET:/roles", Path = "/roles" }); s.Workspace.Plans.Add(plan); return true; });
        var handler = new Capture();
        var runner = new TestPilotRunner(new HttpClient(handler), store);
        Check((await runner.ValidateAsync(plan)).Count == 0, "多角色计划未就绪");
        var run = await runner.RunAsync(plan.Id);
        Check(run.Passed && handler.Requests.Count == 4, "多角色计划未完成");
        Check(handler.Requests[0].Auth.SequenceEqual(new[] { "token=admin-secret" }), "管理员身份错误或残留公共凭据");
        Check(handler.Requests[1].Auth.SequenceEqual(new[] { "Authorization=Bearer user-secret" }), "普通用户身份错误或残留公共凭据");
        Check(handler.Requests[2].Auth.Length == 0, "未登录步骤仍发送凭据");
        Check(handler.Requests[3].Auth.SequenceEqual(new[] { "X-Identity=custom-secret" }), "自定义认证头未绑定");
        Check(handler.Requests.All(r => r.Context == "keep-context"), "角色选择丢失非认证公共头");
        Check(run.Steps.Select(s => s.AuthRole).SequenceEqual(plan.Steps.Select(s => s.AuthRole)), "报告未记录实际角色");
        Check(!JsonSerializer.Serialize(run).Contains("-secret"), "报告出现角色token");
        Check(!JsonSerializer.Serialize(await store.ReadAsync(s => s.Workspace.Plans)).Contains("-secret"), "token复制进计划");
        Check(!JsonSerializer.Serialize(TestPilotRoleCredentials.Describe(environment)).Contains("-secret"), "生成上下文泄漏凭据");
        Check((await new TestPilotStore(protector).ReadAsync(s => s.Workspace.Environments.First(e => e.Id == environment.Id))).RoleCredentials[1].Token == "user-secret", "数据库重开丢失角色token");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous);

        var workspace = await store.ReadAsync(s => s.Workspace);
        var required = new TestPilotPlan { Id = "required", Name = "必填认证头", EnvironmentId = environment.Id, Steps = new() { Step("required", "管理员") } };
        required.Steps[0].ApiSnapshot = new() { Id = "GET:/roles", Path = "/roles", Parameters = new() { new() { Name = "token", In = "header", Required = true } } };
        Check(TestPilotRunner.ValidateForStorage(required, workspace).Count == 0 && TestPilotRunner.ValidateForExecution(required, workspace).Count == 0, "角色未满足必填认证头");
        required.Steps[0].AuthRole = "未配置角色";
        Check(TestPilotRunner.ValidateForStorage(required, workspace).Count == 0, "缺角色不能保存完整计划");
        Check(TestPilotRunner.ValidateForExecution(required, workspace).Any(e => e.Contains("未配置角色")), "缺角色未阻止执行");
        plan.Steps[^1].AuthRole = "未配置角色";
        await store.WriteAsync(s => { s.Workspace.Plans[0] = plan; return true; });
        var calls = handler.Requests.Count;
        try { await runner.RunAsync(plan.Id); throw new Exception("缺角色仍执行"); } catch (InvalidOperationException) { }
        Check(handler.Requests.Count == calls, "缺角色在前序请求已发送后才拦截");
        plan.Steps[^1].AuthRole = "自定义";
        environment.RoleCredentials[0].Token = "";
        workspace.Environments[0] = environment;
        Check(TestPilotRunner.ValidateForExecution(plan, workspace).Any(e => e.Contains("管理员")), "空token回退到公共token");
        environment.RoleCredentials[0].Token = "admin-secret";
        plan.Steps[0].Input["headers"] = JsonNode.Parse("""{"ToKeN":"override"}""");
        Check(TestPilotRunner.ValidateForStorage(plan, workspace).Any(e => e.Contains("不能同时")), "角色与显式认证混用未拦截");
        plan.Parameters.Add(new() { Name = "authToken", Description = "旧认证", Value = null });
        plan.Steps[0].Input["headers"] = JsonNode.Parse("""{"token":"{{authToken}}"}""");
        Check(TestPilotRunner.InheritedHeaders(plan, environment).Count == 0, "角色步骤的旧空参数仍误继承公共token");
        plan.Parameters.Clear(); plan.Steps[0].Input.Clear();
        var alternate = JsonSerializer.Deserialize<TestPilotEnvironment>(JsonSerializer.Serialize(environment))!;
        alternate.Id = "alternate"; alternate.RoleCredentials[0].Token = "alternate-secret";
        plan.EnvironmentId = alternate.Id;
        await store.WriteAsync(s => { s.Workspace.Environments.Add(alternate); s.Workspace.Plans[0] = plan; return true; });
        Check((await runner.RunAsync(plan.Id)).Passed && handler.Requests[^4].Auth.SequenceEqual(new[] { "token=alternate-secret" }), "切换环境没有重新绑定同名角色");
        alternate.RoleCredentials[0].Token = "updated-secret";
        await store.WriteAsync(s => { s.Workspace.Environments[^1] = alternate; return true; });
        Check((await runner.RunAsync(plan.Id)).Passed && handler.Requests[^4].Auth.SequenceEqual(new[] { "token=updated-secret" }), "更新token后仍使用旧值");
        var project = await store.ReadAsync(s => s.ActiveProjectId);
        var backup = await new TestPilotBackups(store).ExportAsync(project, false, CancellationToken.None);
        Check(backup.Project.Workspace.Environments.SelectMany(e => e.RoleCredentials).All(c => c.Token == ""), "无秘密备份泄漏角色凭据");
        alternate.RoleCredentials.Add(new() { Role = "管理员" });
        Check(TestPilotRoleCredentials.CheckConfiguration(alternate).Count > 0, "重复角色未拒绝");
        await CheckManualRoleEditing(store, runner, plan.Id);
        Console.WriteLine("PASS: multi-role binding, anonymous isolation, required auth headers, preflight missing-token block, environment/token changes, database persistence and credential-free plan/context/backup. No business requests.");
    }

    private static async Task CheckManualRoleEditing(TestPilotStore store, TestPilotRunner runner, string id)
    {
        static void Check(bool ok, string error) { if (!ok) throw new Exception(error); }
        using var hostFixture = ControllerFixture.Create(store);
        using var requestScope = hostFixture.Services.CreateScope();
        var servicesForTest = requestScope.ServiceProvider;
        var controller = ActivatorUtilities.CreateInstance<PreparationController>(servicesForTest);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        async Task<TestPilotPreparationRequest> Request(string stepId, string? role)
        {
            var prep = JsonSerializer.SerializeToElement(((OkObjectResult)(await controller.Preparation(id, default)).Result!).Value, json);
            return new() { ProjectId = prep.GetProperty("projectId").GetString()!, Revision = prep.GetProperty("revision").GetString()!,
                EnvironmentId = await store.ReadAsync(s => s.Workspace.Plans.First(p => p.Id == id).EnvironmentId),
                EnvironmentRevision = prep.GetProperty("environmentRevision").GetString(), AuthRoles = new() { [stepId] = role! } };
        }
        var before = await store.ReadAsync(s => s.Workspace.Plans.First(p => p.Id == id));
        var edit = await Request("admin", "普通用户");
        Check(await ControllerFixture.Status(controller.SavePreparation(id, edit, default)) == 200, "无法手动修改步骤执行角色");
        var after = await store.ReadAsync(s => s.Workspace.Plans.First(p => p.Id == id));
        Check(after.Steps[0].AuthRole == "普通用户", "修改角色未持久化");
        before.Steps[0].AuthRole = "普通用户"; before.UpdatedAt = after.UpdatedAt;
        Check(JsonSerializer.Serialize(before) == JsonSerializer.Serialize(after), "角色保存修改了其他步骤或断言");
        Check(await ControllerFixture.Status(controller.SavePreparation(id, edit, default)) == 409, "角色修改未检测计划版本冲突");
        Check(await ControllerFixture.Status(controller.SavePreparation(id, await Request("not-a-step", "管理员"), default)) == 400, "角色编辑可新增步骤");
        Check(await ControllerFixture.Status(controller.SavePreparation(id, await Request("admin", "不存在"), default)) == 400, "可手动选择未配置角色");
        Check(await ControllerFixture.Status(controller.SavePreparation(id, await Request("admin", null), default)) == 400, "null角色未拒绝");
        var stale = await Request("admin", "管理员");
        await store.WriteAsync(s => { s.Workspace.Environments[0].Name += " changed"; return true; });
        Check(await ControllerFixture.Status(controller.SavePreparation(id, stale, default)) == 409, "修改角色未检测环境版本冲突");
        var noRevision = await Request("admin", "管理员"); noRevision.EnvironmentRevision = null;
        Check(await ControllerFixture.Status(controller.SavePreparation(id, noRevision, default)) == 409, "修改角色绕过环境版本检查");
        Check(await store.ReadAsync(s => s.Workspace.Plans.First(p => p.Id == id).Steps[0].AuthRole == "普通用户"), "拒绝保存仍改变角色");
        Check(await ControllerFixture.Status(controller.SavePreparation(id, await Request("admin", "anonymous"), default)) == 200, "不能手动选择未登录");
        Check(await ControllerFixture.Status(controller.SavePreparation(id, await Request("admin", ""), default)) == 200, "不能恢复默认认证");
        Console.WriteLine("PASS: manual per-step role edits persist without other plan changes; invalid steps/roles, stale plan/environment and missing revision rejected; anonymous/default supported.");
    }

    private static TestPilotStep Step(string id, string role) => new() { Id = id, ApiId = "GET:/roles", Name = id, AuthRole = role,
        Assertions = new() { new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) } } };

    private sealed class Capture : HttpMessageHandler
    {
        internal List<(string[] Auth, string? Context)> Requests = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.Headers.Where(h => h.Key != "X-Context").SelectMany(h => h.Value.Select(v => h.Key + "=" + v)).ToArray(), request.Headers.GetValues("X-Context").Single()));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
    }
}
