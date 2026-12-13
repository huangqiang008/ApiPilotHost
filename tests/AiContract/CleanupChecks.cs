using System.Text.Json;
using FarmPaperlessService.ApiVerify;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;

internal static class CleanupChecks
{
    internal static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR");
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", Path.Combine(Path.GetTempPath(), "apiverify-cleanup-" + Guid.NewGuid().ToString("N")));
        var protection = new EphemeralDataProtectionProvider();
        try
        {
            var store = new ApiVerifyStore(protection);
            using var services = new ServiceCollection().BuildServiceProvider();
            var execution = new ApiVerifyExecutions(store, services.GetRequiredService<IServiceScopeFactory>(), new Lifetime());
            var older = new ApiVerifyRun { Id = "old", PlanId = "a", Status = "failed", StartedAt = DateTimeOffset.UtcNow.AddMinutes(-2) };
            var newer = new ApiVerifyRun { Id = "new", PlanId = "a", Status = "passed", Passed = true };
            var workspace = new ApiVerifyWorkspace { ProjectId = "one",
                Plans = new() { new() { Id = "a", Category = "历史分类", GenerationId = "generation" }, new() { Id = "b" } },
                Generations = new() { new() { Id = "generation" }, new() { Id = "orphan" } },
                Runs = new() { older, newer }, LatestResults = new() { ApiVerifyResultOverview.FromRun(newer) },
                Executions = new() { new() { Id = "completed", ProjectId = "one", TargetId = "a", Status = "passed", Run = newer },
                    new() { Id = "batch", ProjectId = "one", Kind = "batch", Status = "passed", Run = newer, SuiteRun = new() { Items = new() { new() { PlanId = "a", RunId = "new", Status = "passed" } } } } },
                Suites = new() { new() { Id = "suite", PlanIds = new() { "a", "b" } } },
                SuiteRuns = new() { new() { Items = new() { new() { PlanId = "a", RunId = "new" } } } }
            };
            await store.WriteAsync(s => { s.Projects.Clear(); s.Projects.Add(new() { Id = "one", Workspace = workspace }); s.Projects.Add(new() { Id = "two", Workspace = new() { ProjectId = "two", Plans = new() { new() { Id = "a" } } } }); s.ActiveProjectId = "one"; return true; });
            ApiVerifyCleanupRequest Request(string kind, params string[] ids) => new() { ProjectId = "one", Kind = kind, Ids = ids.ToList() };
            void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
            async Task Reject(ApiVerifyCleanupRequest request)
            {
                var before = await store.ReadAsync(s => JsonSerializer.Serialize(s));
                try { await execution.CleanupAsync(request, default); throw new Exception("接受无效删除"); }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
                Check(before == await store.ReadAsync(s => JsonSerializer.Serialize(s)), "拒绝删除时部分修改数据");
            }
            await Reject(Request("runs"));
            await Reject(Request("runs", "new", "missing"));
            await Reject(new() { ProjectId = "two", Kind = "plans", All = true });
            await Reject(new() { ProjectId = "one", Kind = "plans", GenerationIds = new() { "generation" } });
            await execution.CleanupAsync(Request("runs", "new"), default);
            var after = await store.ReadAsync(s => s.Workspace);
            Check(after.Runs.Count == 1 && after.LatestResults.Count == 0 && after.Executions.Count == 1 && after.Executions[0].Run is null && after.SuiteRuns[0].Items[0].RunId is null && after.Executions[0].SuiteRun!.Items[0].RunId is null, "删除报告后缓存或批次链接仍保留报告");
            var view = JsonSerializer.SerializeToElement(ApiVerifyResultOverview.Build(after, after.Executions), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Check(view.GetProperty("items")[0].GetProperty("status").GetString() == "failed", "删除最新报告后未回到剩余旧记录");
            var busy = new List<ApiVerifyExecution> { new() { ProjectId = "one", Kind = "batch", SuiteRun = new() { Items = new() { new() { PlanId = "a", Status = "queued" } } } } };
            try { ApiVerifyCleanup.Apply(after, Request("plans", "a"), busy); throw new Exception("删除排队计划"); } catch (InvalidOperationException) { }
            try { ApiVerifyCleanup.Apply(after, new() { ProjectId = "one", Kind = "runs", All = true }, busy); throw new Exception("运行中清空记录"); } catch (InvalidOperationException) { }
            await execution.CleanupAsync(new() { ProjectId = "one", Kind = "plans", Ids = new() { "a" }, GenerationIds = new() { "generation" } }, default);
            after = await store.ReadAsync(s => s.Workspace);
            Check(after.Plans.Single().Id == "b" && after.Runs.Single().PlanCategory == "历史分类" && after.Generations.Single().Id == "orphan" && after.Suites[0].PlanIds.SequenceEqual(new[] { "b" }), "删除计划破坏报告、生成来源或测试集引用");
            await execution.CleanupAsync(new() { ProjectId = "one", Kind = "runs", All = true }, default);
            await execution.CleanupAsync(new() { ProjectId = "one", Kind = "plans", All = true }, default);
            Check(await new ApiVerifyStore(protection).ReadAsync(s => s.Workspace.Plans.Count == 0 && s.Workspace.Runs.Count == 0 && s.Workspace.Executions.Count == 0 && s.Workspace.SuiteRuns.Count == 0 && s.Workspace.LatestResults.Count == 0 && s.Workspace.Generations.Count == 0 && s.Projects[1].Workspace.Plans.Count == 1), "清空未持久化或影响其他项目");
            Console.WriteLine("PASS: atomic cleanup, stale/project isolation, cached report removal and result fallback, queued task protection, retained historical categories, generation/suite links and encrypted reopen.");
        }
        finally { Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", previous); }
    }
    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() { }
    }
}
