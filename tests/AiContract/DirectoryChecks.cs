using TestPilot.Database;

internal static class DirectoryChecks
{
    internal static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        var root = Path.Combine(Path.GetTempPath(), "testpilot-directory-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
        try
        {
            var store = new TestPilotStore();
            await VerifyAsync(store);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    // 浏览器回归使用独立临时数据库。
    internal static async Task<string> CreateFixtureAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "testpilot-browser-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
        await VerifyAsync(new TestPilotStore());
        return root;
    }

    private static async Task VerifyAsync(TestPilotStore store)
    {
        var now = DateTimeOffset.UtcNow;
        const string main = "订单";
        await store.WriteAsync(state =>
        {
            var w = state.Workspace;
            w.ApiCatalogInitialized = true;
            w.Environments.Add(new() { Id = "local", Name = "本地", BaseUrl = "http://fixture.invalid" });
            w.Apis.Add(new() { Id = "GET:/sample", Name = "测试", Method = "GET", Path = "/sample" });
            for (var i = 0; i < 55; i++)
                w.Apis.Add(new() { Id = $"GET:/api/v1/Orders/{i}", Name = $"订单{i:D2}", Path = $"/api/v1/Orders/{i}",
                    Group = i == 0 ? "Controllers" : "Orders", Description = i == 52 ? "特殊_%说明" : "查询" });
            w.Generations.Add(new() { Id = "gen", Goal = "分页生成", CreatedAt = now });
            for (int i = 0; i < 90; i++)
            {
                var group = i < 55 ? main : i == 55 ? "" : $"分类{i}";
                var name = $"查询{i:D2}";
                w.Plans.Add(new()
                {
                    Id = $"p{i}", Name = name, Category = group, GenerationId = i < 55 ? "gen" : null,
                    Description = i == 52 ? "OnlyInDescription" : "", EnvironmentId = "local",
                    Steps = [new() { Id = "s", Name = "第一步", ApiId = "GET:/sample" }]
                });
                w.Runs.Add(new()
                {
                    Id = $"r{i:D2}", PlanId = $"p{i}", PlanName = i == 52 ? "历史_%52" : name, PlanCategory = group,
                    StartedAt = now.AddMinutes(-(i / 2)), Status = i % 3 == 0 ? "passed" : "failed",
                    Passed = i % 3 == 0, TotalSteps = 1
                });
            }
            return true;
        });
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        using var db = store.Settings.Database.Open();
        var unrelated = db.Queryable<PlanRow>().Where(p => p.PlanId == "p52").Single();
        Task<DirectoryDto> Query(string kind, string mode = "groups", int offset = 0, string? category = null,
            string? search = null, string? status = null, DateTimeOffset? from = null, DateTimeOffset? until = null) =>
            store.ReadDirectoryAsync(new() { ProjectId = "local", Kind = kind, Mode = mode, Offset = offset,
                Category = category, Search = search, Status = status, From = from, Until = until }, default);
        using (File.Open(Path.Combine(store.Settings.ProjectDataRoot, unrelated.PlanFile), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var dashboard = await store.ReadDashboardAsync(default, true);
            Check(dashboard.Plans.Count == 0 && dashboard.Runs.Count == 0 && dashboard.Generations.Single().PlanCount == 55,
                "轻量工作区展开了计划、报告或丢失生成关系");
            Check(dashboard.Apis.Count == 0, "轻量工作区仍然返回所有接口");
            var apiGroups = await Query("apis");
            Check(apiGroups.Total == 56 && apiGroups.Groups.Single(g => g.Name == "Orders").Total == 55, "接口目录分组错误");
            var apiIds = new List<string>();
            foreach (var offset in new[] { 0, 20, 40 })
            {
                var page = await Query("apis", "page", offset, "Orders");
                Check(page.Total == 55 && page.Items.Count == Math.Min(20, 55 - offset) && page.Api == null,
                    "接口分页大小或详情加载错误");
                apiIds.AddRange(page.Items.Select(a => a.Id));
            }
            Check(apiIds.SequenceEqual(Enumerable.Range(0, 55).Select(i => $"GET:/api/v1/Orders/{i}")) &&
                apiIds.SequenceEqual((await Query("apis", "ids", search: "orders")).Ids), "接口排序或跨页全选错误");
            var match = (await Query("apis", "page", search: "特殊_%")).Items.Single();
            Check(match.Id == apiIds[52] && match.Method == "GET" && match.Path == "/api/v1/Orders/52", "后续页说明搜索错误");
            var detail = await store.ReadDirectoryAsync(new() { ProjectId = "local", Kind = "apis", Mode = "detail", ApiId = match.Id }, default);
            Check(detail.Api?.Description == "特殊_%说明" && detail.Items.Count == 0, "单条接口详情错误");
            var groups = await Query("plans");
            Check(groups.Total == 90 && groups.Groups[0].Total == 55 && groups.Groups[1].Name == "未分类", "计划分类统计错误");
            var first = await Query("plans", "page", 0, main);
            Check(first.Items.Count == 20 && first.Items[19].Id == "p19", "计划首页越界");
            var preparation = await new PreparationService(new PlanningRepository(store)).PreparationAsync("p1", default, "local");
            Check(preparation?.Plan.Id == "p1" && preparation.ReferencedApis.Single().Id == "GET:/sample",
                "旧计划必须只补充当前步骤引用的接口，且不能读取其他计划");
        }
        foreach (var kind in new[] { "plans", "runs" })
        {
            var ids = new HashSet<string>();
            foreach (int offset in new[] { 0, 20, 40 })
            {
                var page = await Query(kind, "page", offset, main);
                Check(page.Total == 55 && page.Items.Count == Math.Min(20, 55 - offset) &&
                    page.Items.All(x => ids.Add(x.Id) && x.Category == main), "跨页重复或遗漏：" + kind);
            }
            Check(ids.SetEquals((await Query(kind, "ids", category: main)).Ids), "全选范围错误");
            Check((await Query(kind, "page", category: "未分类")).Items.Count == 1, "未分类不可展开");
        }
        Check((await Query("plans", "page", search: "onlyindescription")).Items.Single().Id == "p52", "描述搜索未覆盖后续页");
        Check((await Query("runs")).Groups.Single(g => g.Name == main).Failed == 36, "失败统计错误");
        Check((await Query("runs", "page", search: "_%", status: "failed")).Items.Single().Id == "r52", "历史搜索或通配符错误");
        Check((await Query("runs", "ids", status: "failed", from: now.AddMinutes(-1), until: now)).Ids.SequenceEqual(["r02"]),
            "时间筛选边界错误");
        Check((await store.ReadRunAsync("r52", default, "local"))?.SummaryOnly == false, "旧报告详情不可用");
        try
        {
            await store.ReadDirectoryAsync(new() { Kind = "plans", ProjectId = "other" }, default);
            throw new Exception("跨项目查询未拒绝");
        }
        catch (KeyNotFoundException) { }
        Console.WriteLine("PASS: compact workspace, paged directories, filtered selection, historical reports and isolated detail reads.");
    }
}
