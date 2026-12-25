using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using TestPilot.Database;

internal static class ReuseChecks
{
    private sealed class Endpoint : HttpMessageHandler
    {
        public readonly List<string> Calls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            var client = request.Headers.GetValues("X-Client").Single();
            var role = request.Headers.TryGetValues("token", out var headers) ? headers.Single() : "-";
            Calls.Add($"{uri.PathAndQuery}|{client}|{role}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent("""{"id":42}""", System.Text.Encoding.UTF8, "application/json") });
        }
    }

    public static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        var root = Path.Combine(Path.GetTempPath(), $"pilot-reuse-{Guid.NewGuid():N}");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
        static void Check(bool pass, string message) { if (!pass) throw new Exception(message); }
        try
        {
            var store = new TestPilotStore();
            var service = new PreparationService(new PlanningRepository(store));
            var w = new TestPilotWorkspace { ProjectId = "local", Environments = [new() { Id = "dev", BaseUrl = "http://fixture.invalid",
                Variables = new() { ["region"] = "example" }, Headers = new() { ["X-Client"] = "env" }, RoleCredentials = [new() { Role = "editor", Token = "fixture-only-secret" }] }] };
            TestPilotStep Step(string id)
            {
                var api = new TestPilotOperation { Id = "GET:/" + id, Method = "GET", Path = "/" + id };
                w.Apis.Add(api);
                return new() { Id = id, Name = id, ApiId = api.Id, ApiSnapshot = api,
                    Assertions = [new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200), GroupName = " HTTP " }] };
            }
            var seed = Step("seed");
            seed.Extract.Add(new() { Name = "key", JsonPath = "$.id" });
            var source = new TestPilotPlan { Id = "setup", Name = "模板", EnvironmentId = "dev", Steps = [seed], SetupTemplate = new("查找", "seed") };
            var verify = Step("verify");
            verify.AuthRole = "anonymous";
            verify.Input = JsonNode.Parse("""{"query":{"id":"{{key}}","value":"{{format}}"},"headers":{"X-Client":"step"}}""")!.AsObject();
            verify.Assertions.Add(new() { Path = "$.id", Expected = JsonSerializer.SerializeToElement(42), GroupName = "<归属>" });
            var target = new TestPilotPlan { Id = "target", Name = "验证", EnvironmentId = "dev", Steps = [verify],
                Parameters = [new() { Name = "format", Description = "格式", Type = "string" }],
                DataRowsVersion = 1, DataRows = [new() { Id = "A", Name = "默认", Goal = "默认", Evidence = "TC1" },
                    new() { Id = "B", Name = "覆盖", Goal = "覆盖", Evidence = "TC2", Values = new() { ["format"] = "row" } }] };
            w.Plans = [source, target];
            SetupTemplates.Apply(w, target, source.Id);
            await store.WriteAsync(s => { s.Workspace = w; return true; });
            async Task Save(ReuseRequest req)
            {
                var preview = await service.UpdateReuseAsync(req, default);
                Check(!preview.Saved && preview.Changes.Count > 0, "缺失更新预览");
                Check((await service.UpdateReuseAsync(req with { PreviewRevision = preview.Revision }, default)).Saved, "未保存更新");
            }
            var publish = new ReuseRequest("local", "dev", "publish", [], Draft: new("公共输入", new() { ["defaultFormat"] = "profile" }, new() { ["X-Client"] = "profile" }, "editor"));
            try
            {
                await service.UpdateReuseAsync(publish with { Draft = publish.Draft! with { Headers = new() { ["X-Label"] = "fixture-only-secret" } } }, default);
                throw new Exception("已知凭据被当作普通请求头");
            }
            catch (BusinessException ex) when (ex.Kind == FailureKind.Invalid) { }
            await Save(publish);
            var profile = (await store.ReadPlanningAsync(default)).Profiles.Single();
            var mcp = new PlanGenerationService(new ProjectRepository(store));
            var context = JsonSerializer.SerializeToElement(await mcp.ContextAsync(JsonSerializer.SerializeToElement(new { project_id = "local" }), default), ContractJson.Options);
            Check(context.GetProperty("profiles").GetArrayLength() == 1 && !context.ToString().Contains("fixture-only-secret") &&
                context.GetProperty("profiles")[0].GetProperty("variables")[0].GetString() == "defaultFormat", "MCP 丢失共享版本或泄露凭据");
            var bind = new ReuseRequest("local", "dev", "bind", ["target"], profile.Id, 1, Parameters: new() { ["format"] = "defaultFormat" }, UseRole: true);
            await Save(bind);
            async Task<TestPilotPlan> SetInput(bool inherit)
            {
                var before = (await service.PreparationAsync("target", default, "local"))!;
                var result = await service.SavePreparationAsync("target", new()
                {
                    ProjectId = "local", EnvironmentId = "dev", Revision = before.Revision,
                    EnvironmentRevision = before.EnvironmentRevision, Values = new() { ["format"] = null },
                    InheritParameters = inherit ? ["format"] : []
                }, default);
                return result.Plan;
            }
            Check((await SetInput(true)).Profile!.Parameters.ContainsKey("format") &&
                !(await SetInput(false)).Profile!.Parameters.ContainsKey("format"), "继承与清空待补无法区分");
            await Save(bind);
            var stale = await service.UpdateReuseAsync(bind, default);
            await Save(publish with { Id = profile.Id, Version = 1, Draft = publish.Draft! with { Variables = new() { ["defaultFormat"] = new JsonObject { ["environment"] = "region" } } } });
            try { await service.UpdateReuseAsync(bind with { PreviewRevision = stale.Revision }, default); throw new Exception("配置更新未使旧预览失效"); }
            catch (BusinessException ex) when (ex.Kind == FailureKind.Conflict) { }
            var bindingPreview = await service.UpdateReuseAsync(bind with { Version = 2 }, default);
            Check(bindingPreview.Changes.Any(c => c.Contains("环境变量 region")), "缺少环境变量来源");
            var handler = new Endpoint();
            var runner = new TestPilotRunner(new HttpClient(handler), new TestPilotStore());
            var run = await runner.RunAsync("target");
            Check(run.Passed && handler.Calls.SequenceEqual(["/seed|profile|fixture-only-secret", "/verify?id=42&value=profile|step|-",
                "/seed|profile|fixture-only-secret", "/verify?id=42&value=row|step|-"]), "版本、身份或组覆盖不正确 " + string.Join(" ", handler.Calls));
            var detail = run.Steps[1];
            var html = TestPilotReports.Html(run);
            Check(detail.AssertionGroups is [{ Name:"HTTP", Passed:1 }, { Name:"<归属>", Passed:1 }] &&
                detail.Origins!.Any(o => o.SourceStep == "seed" && o.Path == "$.id") && !html.Contains("fixture-only-secret") &&
                html.Contains("&lt;") && !html.Contains("<归属>"), "断言分组、来源定位或报告转义失败");
            await store.WriteAsync(s => { s.Workspace.Plans[0].Steps[0].Name = "更新准备"; return true; });
            var refresh = new ReuseRequest("local", "dev", "refresh", ["target"]);
            await Save(refresh);
            var latest = await new TestPilotStore().ReadPlanningAsync(default);
            Check(latest.Plans[1].Steps[0].Name == "更新准备" && latest.Plans[1].Parameters[0].Value == null &&
                latest.Plans[1].Profile!.Version == 1 && latest.Plans[1].DataRows.Count == 2, "模板更新污染独立参数或升级了共享配置");
            await store.WriteAsync(s => { s.Workspace.Plans[0].Steps[0].Name = "第二次更新"; return true; });
            context = JsonSerializer.SerializeToElement(await mcp.ContextAsync(JsonSerializer.SerializeToElement(new { project_id = "local" }), default), ContractJson.Options);
            var revision = context.GetProperty("revision").GetString();
            var proposal = JsonSerializer.SerializeToElement(await mcp.SaveAsync(JsonSerializer.SerializeToElement(new
            {
                project_id = "local", revision, plans = Array.Empty<object>(), refresh_setup = "target", preview_only = true
            }), default), ContractJson.Options);
            Check(proposal.GetProperty("templateChanges").GetArrayLength() > 0 &&
                (await store.ReadPlanningAsync(default)).Plans[1].Steps[0].Name == "更新准备", "模板预览写入了目标");
            await mcp.SaveAsync(JsonSerializer.SerializeToElement(new
            {
                project_id = "local", revision, plans = Array.Empty<object>(), refresh_setup = "target",
                preview_revision = proposal.GetProperty("previewRevision").GetString()
            }), default);
            Check((await store.ReadPlanningAsync(default)).Plans[1].Steps[0].Name == "第二次更新", "模板确认未落盘");
            await store.WriteAsync(s => { s.Workspace.Plans[1].Steps[0].Name = "本地修改"; return true; });
            try { await service.UpdateReuseAsync(refresh, default); throw new Exception("本地修改未阻断更新"); }
            catch (BusinessException ex) when (ex.Message.Contains("副本已修改")) { }
            var upgrade = new ReuseRequest("local", "dev", "upgrade", ["target"], profile.Id, 2);
            try
            {
                await service.UpdateReuseAsync(upgrade with { PlanIds = ["target", "setup", "removed"] }, default);
                throw new Exception("未阻止冲突批次");
            }
            catch (BusinessException ex) when (ex.Message.Contains("共 2 条计划冲突") && ex.Message.Contains("setup") &&
                ex.Message.Contains("removed") && !ex.Message.Contains("fixture-only-secret")) { }
            Check((await store.ReadPlanningAsync(default)).Plans[1].Profile!.Version == 1, "冲突导致部分升级");
            await Save(bind with { PlanIds = ["setup"], Parameters = new(), UseRole = false });
            await Save(upgrade with { PlanIds = ["setup", "target"] });
            var upgraded = (await store.ReadPlanningAsync(default)).Plans;
            Check(upgraded[0].Profile is { Version: 2, UseRole: false, Parameters.Count: 0 } &&
                upgraded[1].Profile is { Version: 2, UseRole: true } binding && binding.Parameters["format"] == "defaultFormat",
                "升级覆盖了各计划独立的参数映射或角色选择");
            await store.WriteAsync(s => { s.Workspace.Plans.RemoveAt(0); return true; });
            var detached = await new TestPilotStore().ReadPlanningAsync(default, "target");
            Check(TestPilotRunner.ValidateForExecution(detached.Plans.Single(), detached).Count == 0,
                "删除来源后独立副本无法执行");
            using var db = store.Settings.Database.Open();
            Check(db.Queryable<ProfileRow>().Count() == 2 && db.Queryable<AttachmentRow>().Count(x => x.Kind == "profile") == 2, "历史版本未保留");
            Console.WriteLine("PASS: versioned profiles, preview conflict, setup refresh, group inheritance, role isolation, request chaining and escaped evidence.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous);
            Directory.Delete(root, true);
        }
    }
}
