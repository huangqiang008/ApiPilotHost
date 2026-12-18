using System.Text.Json;
using TestPilot.Api;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;

internal static class ApiCleanupChecks
{
    internal static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", Path.Combine(Path.GetTempPath(), "testpilot-api-cleanup-" + Guid.NewGuid().ToString("N")));
        var protection = new EphemeralDataProtectionProvider();
        try
        {
            var store = new TestPilotStore(protection);
            using var services = new ServiceCollection().BuildServiceProvider();
            var executions = new TestPilotExecutions(store, services.GetRequiredService<IServiceScopeFactory>(), new Lifetime());
            var workspace = new TestPilotWorkspace { ProjectId = "one", Environments = new() { new() { Id = "local", BaseUrl = "http://fixture.invalid" } } };
            using var document = JsonDocument.Parse("""
                {"openapi":"3.0.1","paths":{
                    "/first":{"get":{"responses":{"200":{"content":{"application/json":{"schema":{"$ref":"#/components/schemas/Result"}}}}}}},
                    "/second":{"get":{"responses":{"200":{"content":{"application/json":{"schema":{"$ref":"#/components/schemas/Result"}}}}}}},
                    "/third":{"get":{"responses":{"200":{"description":"ok"}}}}},
                 "components":{"schemas":{"Result":{"type":"object","properties":{"id":{"type":"integer"}}}}}}
                """);
            TestPilotOpenApiImporter.Import(workspace, document.RootElement);
            workspace.Plans.Add(new() { Id = "saved", Name = "已保存的接口读取计划", EnvironmentId = "local", Steps = new() {
                new() { Id = "read", ApiId = "GET:/first", Scenario = "plan", Assertions = new() {
                    new() { Kind = "httpStatus", Operator = "equals", Expected = JsonSerializer.SerializeToElement(200) }
                } }
            } });
            workspace.Runs.Add(new() { Id = "report", PlanId = "saved", StartedAt = DateTimeOffset.UtcNow, Status = "passed" });
            await store.WriteAsync(s => {
                s.Projects.Clear(); s.Projects.Add(new() { Id = "one", Workspace = workspace });
                s.Projects.Add(new() { Id = "two", Workspace = new() { ProjectId = "two", Apis = new() { new() { Id = "GET:/first", Path = "/first" } } } });
                s.ActiveProjectId = "one"; return true;
            });
            void Check(bool value, string message) { if (!value) throw new Exception(message); }
            TestPilotCleanupRequest Request(params string[] ids) => new() { ProjectId = "one", Kind = "apis", Ids = ids.ToList() };
            async Task Reject(TestPilotCleanupRequest request)
            {
                var before = await store.ReadAsync(s => JsonSerializer.Serialize(s));
                try { await executions.CleanupAsync(request, default); throw new Exception("接受了无效接口删除"); }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
                Check(before == await store.ReadAsync(s => JsonSerializer.Serialize(s)), "拒绝删除时仍修改了目录或快照");
            }
            await Reject(Request());
            await Reject(Request("GET:/first", "GET:/missing"));
            await Reject(new() { ProjectId = "two", Kind = "apis", All = true });
            await Reject(new() { ProjectId = "one", Kind = "apis", Ids = new() { "GET:/first" }, All = true });
            await Reject(new() { ProjectId = "one", Kind = "apis", Ids = new() { "GET:/first" }, GenerationIds = new() { "generation" } });
            var result = JsonSerializer.SerializeToElement(await executions.CleanupAsync(Request("GET:/first", "GET:/first"), default), JsonSerializerOptions.Web);
            Check(result.GetProperty("deleted").GetInt32() == 1, "重复ID导致删除计数错误");
            var after = await store.ReadAsync(s => s.Workspace);
            Check(after.Apis.Count == 2 && after.Schemas.TryGetProperty("Result", out _), "单个删除破坏剩余接口及共享模型");
            var plan = after.Plans.Single();
            Check(plan.Steps[0].ApiSnapshot?.Id == "GET:/first" && plan.SchemasSnapshot.TryGetProperty("Result", out _) && !plan.NeedsReview, "删除接口未保留计划快照或错误要求重建计划");
            var snapshots = JsonSerializer.Serialize(new { plan.Steps, plan.SchemasSnapshot });
            var busy = new List<TestPilotExecution> { new() { ProjectId = "one", Kind = "batch", SuiteRun = new() { Items = new() { new() { PlanId = "saved", Status = "queued" } } } } };
            TestPilotCleanup.Apply(after, new() { ProjectId = "one", Kind = "apis", All = true }, busy);
            Check(after.Apis.Count == 0 && after.Schemas.GetRawText() == "{}" && JsonSerializer.Serialize(new { plan.Steps, plan.SchemasSnapshot }) == snapshots, "清空目录改变了排队计划的快照");
            await executions.CleanupAsync(Request("GET:/second", "GET:/third"), default);
            await executions.CleanupAsync(new() { ProjectId = "one", Kind = "apis", All = true }, default);
            var reopened = await new TestPilotStore(protection).ReadAsync(s => s);
            Check(reopened.Workspace.ApiCatalogInitialized && reopened.Workspace.Apis.Count == 0 && reopened.Workspace.Schemas.GetRawText() == "{}", "清空后未持久化空目录标记");
            Check(reopened.Workspace.Runs.Single().Id == "report" && reopened.Workspace.Plans.Single().Id == "saved" && reopened.Projects[1].Workspace.Apis.Count == 1, "删除接口影响计划、报告或其他项目");
            var runner = new TestPilotRunner(new HttpClient(new NoRequests()), store);
            var errors = await runner.ValidateAsync(reopened.Workspace.Plans.Single());
            Check(errors.Count == 0, "删除目录接口后已有计划无法验证：" + string.Join("；", errors));
            Console.WriteLine("PASS: API single/batch/all deletion validates atomically, preserves shared schemas, saved/queued plan snapshots and reports, persists empty catalog, and isolates projects without HTTP requests.");
        }
        finally { Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous); }
    }

    private sealed class NoRequests : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new Exception("不得发送业务请求");
    }
    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() { }
    }
}
