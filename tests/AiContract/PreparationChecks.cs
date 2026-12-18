using System.Text.Json;
using System.Text.Json.Nodes;
using TestPilot.Api;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

internal static class PreparationChecks
{
    internal static async Task RunAsync()
    {
        var oldRoot = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", Path.Combine(Path.GetTempPath(), "testpilot-inputs-" + Guid.NewGuid().ToString("N")));
        var store = new TestPilotStore(new EphemeralDataProtectionProvider());
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", oldRoot);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        TestPilotPlan Plan(string id) => new() { Id = id, Name = id, EnvironmentId = "local", Parameters = new() {
            new() { Name = "count", Description = "数量", Type = "integer" },
            new() { Name = "enabled", Description = "开关", Type = "boolean" },
            new() { Name = "token", Description = "认证", Type = "string" },
            new() { Name = "file", Description = "文件", Type = "file", Value = JsonNode.Parse("""{"fileName":"old.txt","base64":"YWJj"}""") }
        }, Steps = new() { new() { Id = "s", ApiId = "GET:/read", Input = JsonNode.Parse("""{"headers":{"token":"{{token}}"}}""")!.AsObject(), Assertions = new() { new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) } } } } };
        await store.WriteAsync(s => { s.Workspace = new() { ProjectId = "local", Apis = new() { new() { Id = "GET:/read", Path = "/read" } },
            Environments = new() { new() { Id = "local", BaseUrl = "http://fixture.invalid", Headers = new() { ["token"] = "SECRET" } }, new() { Id = "empty", BaseUrl = "http://fixture.invalid" } },
            Plans = new() { Plan("first"), Plan("second") } }; return true; });
        using var http = new HttpClient(new NoRequests());
        using var hostFixture = ControllerFixture.Create(store);
        using var requestScope = hostFixture.Services.CreateScope();
        var servicesForTest = requestScope.ServiceProvider;
        var controller = ActivatorUtilities.CreateInstance<PreparationController>(servicesForTest);
        async Task<JsonElement> Overview() => JsonSerializer.SerializeToElement(await controller.Preparations(default), json);
        async Task<TestPilotPreparationBatchRequest> Request(params string[] ids)
        {
            var view = await Overview();
            return new() { ProjectId = "local", EnvironmentRevision = view.GetProperty("environmentRevision").GetString()!, Items = ids.Select(id => new TestPilotPreparationItem {
                PlanId = id, EnvironmentId = "local", Revision = view.GetProperty("items").EnumerateArray().First(i => i.GetProperty("planId").GetString() == id).GetProperty("revision").GetString()!,
                Values = new() { ["count"] = JsonValue.Create(0), ["enabled"] = JsonValue.Create(false) } }).ToList() };
        }
        var view = await Overview();
        Check(!view.ToString().Contains("SECRET") && !view.ToString().Contains("YWJj"), "集中查询泄漏环境凭据或传送文件内容");
        Check(view.GetProperty("items")[0].GetProperty("inheritedHeaders").GetProperty("token").GetString() == "token", "未识别公共认证");
        Check(await ControllerFixture.Status(controller.SavePreparations(await Request("first", "second"), default)) == 200, "合法集中输入保存失败");
        Check(await store.ReadAsync(s => s.Workspace.Plans.All(p => p.Parameters[0].Value!.GetValue<int>() == 0 && !p.Parameters[1].Value!.GetValue<bool>() && p.Parameters[2].Value is null && p.Parameters[3].Value!["base64"]!.GetValue<string>() == "YWJj")), "零值/false丢失、凭据被持久化或已有文件丢失");
        var invalid = await Request("first", "second");invalid.Items[0].Values["count"] = JsonValue.Create(12);invalid.Items[1].Values["count"] = JsonValue.Create("bad");
        Check(await ControllerFixture.Status(controller.SavePreparations(invalid, default)) == 400, "非法类型未拒绝");
        Check(await store.ReadAsync(s => s.Workspace.Plans[0].Parameters[0].Value!.GetValue<int>() == 0), "后项失败造成部分保存");
        invalid = await Request("first");invalid.Items[0].Values["file"] = JsonNode.Parse("""{"fileName":"bad","base64":"!"}""");
        Check(await ControllerFixture.Status(controller.SavePreparations(invalid, default)) == 400, "损坏文件未拒绝");
        invalid = await Request("first");invalid.Items[0].Values["unknown"] = JsonValue.Create(1);
        Check(await ControllerFixture.Status(controller.SavePreparations(invalid, default)) == 400, "额外参数可写入");
        var stale = await Request("first", "second");await store.WriteAsync(s => { s.Workspace.Plans[1].Description = "AI更新"; return true; });
        Check(await ControllerFixture.Status(controller.SavePreparations(stale, default)) == 409, "计划并发更新未拒绝");
        stale = await Request("first");await store.WriteAsync(s => { s.Workspace.Environments[0].Headers["token"] = "NEW"; return true; });
        Check(await ControllerFixture.Status(controller.SavePreparations(stale, default)) == 409, "环境并发更新未拒绝");
        invalid = await Request("first");invalid.ProjectId = "foreign";
        Check(await ControllerFixture.Status(controller.SavePreparations(invalid, default)) == 409, "跨项目输入未拒绝");
        invalid = await Request("first");invalid.Items.Add(invalid.Items[0]);
        Check(await ControllerFixture.Status(controller.SavePreparations(invalid, default)) == 400, "重复计划未拒绝");
        var switchEnvironment = await Request("first");switchEnvironment.Items[0].EnvironmentId = "empty";
        Check(await ControllerFixture.Status(controller.SavePreparations(switchEnvironment, default)) == 200, "切换环境不能保存");
        view = await Overview();
        Check(view.GetProperty("items")[0].GetProperty("errors").EnumerateArray().Any(e => e.GetString()!.Contains("待补参数 token")), "切换环境未重新检查认证");
        await store.WriteAsync(s => { s.Workspace.Plans[1].Design = new() { PendingConfirmations = new() { "权限规则未知" } }; return true; });
        Check(await ControllerFixture.Status(controller.SavePreparations(await Request("second"), default)) == 200, "业务预期待确认影响输入保存");
        Check((await Overview()).GetProperty("items")[1].GetProperty("errors").EnumerateArray().Any(e => e.GetString()!.Contains("预期待确认")), "输入保存错误解除业务规则阻塞");
        Console.WriteLine("PASS: centralized typed preparation, inherited auth without persisted secrets, file metadata/preservation, atomic rollback, plan/environment conflicts, project isolation and pending rules. No HTTP requests.");
    }
    private sealed class NoRequests : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => throw new Exception("准备输入发送了HTTP请求");
    }
}
