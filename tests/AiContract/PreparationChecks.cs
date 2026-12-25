using System.Text.Json;
using System.Text.Json.Nodes;
using TestPilot.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

internal static class PreparationChecks
{
    internal static async Task RunAsync()
    {
        var oldRoot = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", Path.Combine(Path.GetTempPath(), "testpilot-inputs-" + Guid.NewGuid().ToString("N")));
        var store = new TestPilotStore();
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
        async Task<JsonElement> Overview() => JsonSerializer.SerializeToElement(await controller.Preparations(default, "local"), json);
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
        Check(await ControllerFixture.Status(controller.SavePreparations(invalid, default)) == 404, "不存在的项目未拒绝");
        invalid = await Request("first");invalid.Items.Add(invalid.Items[0]);
        Check(await ControllerFixture.Status(controller.SavePreparations(invalid, default)) == 400, "重复计划未拒绝");
        var switchEnvironment = await Request("first");switchEnvironment.Items[0].EnvironmentId = "empty";
        Check(await ControllerFixture.Status(controller.SavePreparations(switchEnvironment, default)) == 200, "切换环境不能保存");
        view = await Overview();
        Check(view.GetProperty("items")[0].GetProperty("errors").EnumerateArray().Any(e => e.GetString()!.Contains("待补参数 token")), "切换环境未重新检查认证");
        await store.WriteAsync(s => { s.Workspace.Plans[1].Design = new() { PendingConfirmations = new() { "权限规则未知" } }; return true; });
        Check(await ControllerFixture.Status(controller.SavePreparations(await Request("second"), default)) == 200, "业务预期待确认影响输入保存");
        Check((await Overview()).GetProperty("items")[1].GetProperty("errors").EnumerateArray().Any(e => e.GetString()!.Contains("预期待确认")), "输入保存错误解除业务规则阻塞");
        var sample = Plan("sample");
        sample.Steps.Add(new() { Id = "query", ApiId = "GET:/read", Assertions = sample.Steps[0].Assertions,
            Input = JsonNode.Parse("""{"query":{"count":"{{count}}","enabled":"{{enabled}}"}}""")!.AsObject() });
        sample.Steps.Add(new() { Id = "upload", ApiId = "POST:/upload",
            ApiSnapshot = new() { Id = "POST:/upload", Method = "POST", Path = "/upload", RequestContentType = "multipart/form-data" },
            Input = JsonNode.Parse("""{"body":{"file":"{{file}}"}}""")!.AsObject(), Assertions = sample.Steps[0].Assertions });
        TestPilotPlan Copy(string id)
        {
            var p = JsonSerializer.Deserialize<TestPilotPlan>(JsonSerializer.Serialize(sample))!;
            p.Id = p.Name = id;
            return p;
        }
        var target = Copy("target");
        target.Parameters[3].Value = null;
        target.Parameters[1].Choices.Add(false);
        sample.Parameters[0].Value = 0;
        sample.Parameters[2].Value = "private-token";
        var foreign = Copy("foreign");
        foreign.EnvironmentId = "empty";
        foreign.Parameters[0].Value = 3;
        var conflict = Copy("conflict");
        conflict.Parameters[0].Value = 7;
        target.Design = new() { PendingConfirmations = ["环境需配置recipient，必须是不同于分享者的接收账号。", "业务规则待定"] };
        foreach (var id in new[] { "collect", "list" })
            target.Steps.Add(new() { Id = id, Name = id, AuthRole = "recipient", ApiId = "GET:/read", Assertions = sample.Steps[0].Assertions });
        await store.WriteAsync(s => { s.Workspace.Plans = [sample, target, foreign, conflict]; return true; });
        var fill = new ReuseRequest("local", "local", "prepare", ["target"]);
        var preview = await controller.ChangeReuse(fill, default);
        Check(preview.Changes.Count == 1 && !preview.Changes[0].Contains("count") && !preview.Changes[0].Contains("YWJj"), "冲突值或文件内容进入预览");
        await store.WriteAsync(s => { s.Workspace.Plans.RemoveAt(3); return true; });
        Check(await ControllerFixture.Status(controller.ChangeReuse(fill with { PreviewRevision = preview.Revision }, default)) == 409, "未拒绝过期准备预览");
        preview = await controller.ChangeReuse(fill, default);
        Check(await store.ReadAsync(s => s.Workspace.Plans[1].Parameters[0].Value == null), "预览修改了计划");
        await controller.ChangeReuse(fill with { PreviewRevision = preview.Revision }, default);
        var prepared = await store.ReadAsync(s => s.Workspace.Plans[1]);
        Check(prepared.Parameters[0].Value?.GetValue<int>() == 0 && prepared.Parameters[1].Value?.GetValue<bool>() == false &&
            prepared.Parameters[2].Value == null && prepared.Parameters[3].Value?["base64"]?.ToString() == "YWJj", "自动准备值、文件或凭据隔离错误");
        async Task<List<string>> Issues() => (await controller.Preparations(default, "local")).Items.Single(p => p.PlanId == "target").Errors;
        var missing = await Issues();
        Check(missing.Count == 2 && missing.Count(e => e.Contains("recipient")) == 1, "角色提示未合并 " + string.Join(" ", missing));
        await store.WriteAsync(s => { s.Workspace.Environments[0].RoleCredentials.Add(new() { Role = "recipient", Token = "NEW" }); return true; });
        Check((await Issues()).Any(e => e.Contains("相同凭据")), "相同凭据可绕过身份隔离");
        await store.WriteAsync(s => { s.Workspace.Environments[0].RoleCredentials[0].Token = "OTHER"; return true; });
        var verify = fill with { Action = "confirmAccounts" };
        var check = await controller.ChangeReuse(verify, default);
        await controller.ChangeReuse(verify with { PreviewRevision = check.Revision }, default);
        Check((await Issues()) is [var remaining] && remaining.Contains("业务规则待定"), "确认账号影响了其他业务条件或未持久化");
        await store.WriteAsync(s => { s.Workspace.Environments[0].RoleCredentials[0].Token = "CHANGED"; return true; });
        Check((await Issues()).Any(e => e.StartsWith("账号待核对")), "切换凭据后沿用了旧确认");
        var w = await store.ReadAsync(s => s.Workspace);
        var grouped = Copy("grouped");
        grouped.Parameters[0].Value = null;
        grouped.Parameters[2].Value = null;
        grouped.DataRowsVersion = 1;
        grouped.DataRows = [new() { Id = "a", Name = "继承", Goal = "继承", Evidence = "用例1" },
            new() { Id = "b", Name = "待填", Goal = "待填", Evidence = "用例2", Values = new() { ["count"] = null } }];
        w.Profiles.Add(new("base", "local", 1, "默认输入", new() { ["count"] = 5 }, [], "recipient", DateTimeOffset.UtcNow));
        var changes = new List<string>();
        TestPilotRunner.PrepareInputs(w, w.Environments[0], [grouped], changes);
        Check(grouped.Profile is { UseRole:false } && grouped.Profile.Parameters["count"] == "count" &&
            grouped.Parameters[0].Value == null && TestPilotRunner.ValidateForExecution(grouped, w).Count(e => e.Contains("待补参数 count")) == 1,
            "共享配置未按版本继承、擅自改变身份或覆盖数据组待填值");
        var isolated = Copy("isolated");
        isolated.Parameters[0].Value = null;
        isolated.Steps[1].AuthRole = "recipient";
        w.Profiles.Clear();
        TestPilotRunner.PrepareInputs(w, w.Environments[0], [isolated], []);
        Check(isolated.Parameters[0].Value == null, "跨角色自动填入了其他账号的输入");
        isolated.Steps[1].AuthRole = "";
        isolated.Steps[1].ApiSnapshot = new() { Id = "GET:/read", Method = "DELETE", Path = "/read" };
        TestPilotRunner.PrepareInputs(w, w.Environments[0], [isolated], []);
        Check(isolated.Parameters[0].Value == null, "自动补齐不应为删除操作选择资源");
        Console.WriteLine("PASS: preparation preview, conflict handling, files, profile inheritance, role isolation and account confirmation lifecycle.");
        Console.WriteLine("PASS: centralized typed preparation, inherited auth without persisted secrets, file metadata/preservation, atomic rollback, plan/environment conflicts, project isolation and pending rules. No HTTP requests.");
    }
    private sealed class NoRequests : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => throw new Exception("准备输入发送了HTTP请求");
    }
}
