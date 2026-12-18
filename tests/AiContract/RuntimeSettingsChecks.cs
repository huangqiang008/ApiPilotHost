using TestPilot.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

internal static class RuntimeSettingsChecks
{
    internal static async Task RunAsync()
    {
        static void Check(bool value, string error) { if (!value) throw new Exception(error); }
        var defaults = new TestPilotRuntimeSettings(new ConfigurationBuilder().Build());
        Check(defaults.RequestTimeoutSeconds == 60 && defaults.MaxConcurrentTasks == 4 && defaults.HistoryRetentionCount == 100 &&
            defaults.SessionHours == 8 && defaults.LoginAttemptsPerMinute == 5 && defaults.DefaultEnvironmentBaseUrl == "http://localhost:8001", "默认运行配置改变");
        var values = new Dictionary<string, string?> {
            ["DefaultEnvironmentBaseUrl"] = "https://fixture.invalid/api",
            ["Execution:RequestTimeoutSeconds"] = "2", ["Execution:MaxConcurrentTasks"] = "1", ["Execution:HistoryRetentionCount"] = "2",
            ["Access:SessionHours"] = "3", ["Access:LoginAttemptsPerMinute"] = "2"
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var settings = new TestPilotRuntimeSettings(configuration);
        var options = new CookieAuthenticationOptions();
        new TestPilotAccess(configuration, settings).ConfigureCookie(options);
        Check(options.ExpireTimeSpan == TimeSpan.FromHours(3), "登录会话时长未使用配置");
        var sessions = (LoginSessions)options.TicketDataFormat!;
        var ticket = new AuthenticationTicket(new System.Security.Claims.ClaimsPrincipal(),
            new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddHours(3) }, TestPilotAccess.Scheme);
        var sessionId = sessions.Protect(ticket);
        Check(sessionId.Length == 64 && sessions.Unprotect(sessionId) != null &&
            new LoginSessions().Unprotect(sessionId) == null, "会话号未绑定当前实例");
        sessions.Remove(sessionId);
        Check(sessions.Unprotect(sessionId) == null, "退出后会话未失效");
        ticket.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        Check(sessions.Unprotect(sessions.Protect(ticket)) == null, "过期会话仍有效");
        var executions = new List<TestPilotExecution> { new() { Id = "new", Status = "passed" }, new() { Id = "recent", Status = "passed" }, new() { Id = "active", Status = "running" }, new() { Id = "old", Status = "passed" } };
        settings.TrimExecutions(executions);
        Check(executions.Select(e => e.Id).SequenceEqual(new[] { "new", "recent", "active" }), "保留条数清理删除了正在运行的任务");
        executions[^1].Status = "passed";
        settings.TrimExecutions(executions);
        Check(executions.Count == 2, "任务完成后未按配置清理");
        foreach (var pair in new Dictionary<string, string?> {
            ["DefaultEnvironmentBaseUrl"] = "file:///C:/temp", ["Execution:RequestTimeoutSeconds"] = "0",
            ["Execution:MaxConcurrentTasks"] = "-1", ["Execution:HistoryRetentionCount"] = "bad",
            ["Access:SessionHours"] = "169", ["Access:LoginAttemptsPerMinute"] = "0"
        })
        {
            var invalid = new Dictionary<string, string?>(values) { [pair.Key] = pair.Value };
            try { _ = new TestPilotRuntimeSettings(new ConfigurationBuilder().AddInMemoryCollection(invalid).Build()); throw new Exception("无效配置未拒绝：" + pair.Key); }
            catch (ArgumentException exception) { Check(exception.Message.Contains(pair.Key), "无效配置未指出键名"); }
        }

        var root = Path.Combine(Path.GetTempPath(), "testpilot-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        TestPilotStore store;
        try
        {
            var defaultRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ApiVerify");
            foreach (var value in new string?[] { null, "  " })
            {
                Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", value);
                var normal = new TestPilotRuntimeSettings(configuration, root);
                Check(normal.DataRoot == defaultRoot && normal.ProjectDataRoot == Path.Combine(root, "data"),
                    "工作区未使用工作台内容根目录");
            }
            Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
            var isolated = new TestPilotRuntimeSettings(configuration);
            Check(isolated.DataRoot == root && isolated.ProjectDataRoot == Path.Combine(root, "data"), "未使用自定义工作区目录");
            store = new TestPilotStore(isolated);
        }
        finally { Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous); }
        try
        {
            var source = Path.Combine(root, "Fixture.csproj");
            await File.WriteAllTextAsync(source, "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
            var scans = new TestPilotScans(store);
            var preview = await scans.PrepareAsync(source, default, (_, _, _) => Task.FromResult(System.Text.Json.JsonDocument.Parse("""{"openapi":"3.0.1","paths":{"/ok":{"get":{"responses":{"200":{"description":"OK"}}}}}}""")));
            var id = System.Text.Json.JsonSerializer.SerializeToElement(preview).GetProperty("previewId").GetString()!;
            var applied = System.Text.Json.JsonSerializer.SerializeToElement(await scans.ApplyAsync(id, default));
            var projectId = applied.GetProperty("projects")[0].GetProperty("projectId").GetString()!;
            Check(await store.ActiveProjectIdAsync(default) == "local", "扫描修改了共享默认项目");
            Check((await store.ReadPlanningAsync(default, projectId: projectId)).Environments.Single().BaseUrl == settings.DefaultEnvironmentBaseUrl, "源码扫描新建项目未使用默认业务地址");
            await store.WriteWorkspaceAsync(projectId, w =>
            {
                w.Plans.Add(new() { Id = "configured", Name = "configured", EnvironmentId = "local", Steps = new() {
                    new() { Id = "ok", ApiId = "GET:/ok", Assertions = new() { new() { Kind = "httpStatus", Expected = System.Text.Json.JsonSerializer.SerializeToElement(200) } } }
                } });
                return true;
            }, default);
            Check(File.Exists(Path.Combine(root, "data", "apiverify.db")), "数据库未写入启动时指定的目录");
            var runner = new TestPilotRunner(new HttpClient(new FixtureHandler()), store);
            var suites = new TestPilotSuites(store, runner);
            for (var index = 0; index < 3; index++)
                await suites.RunAsync(new() { PlanIds = new() { "configured" } }, await store.ReadPlanningAsync(default, projectId: projectId), default);
            var results = await store.ReadResultsAsync(default, projectId);
            Check(results.Runs.Count == 2 && results.LatestResults.Count == 1 &&
                await store.ReadAsync(s => s.Projects.Single(p => p.Id == projectId).Workspace.SuiteRuns.Count == 2), "计划或批次报告未使用配置保留条数，或删除了最近结果摘要");
        }
        finally { Directory.Delete(root, recursive: true); }
        Console.WriteLine("PASS: runtime defaults/validation, cookie expiry, running-task/report/batch retention and scan-created environment default. No business requests.");
    }

    private sealed class FixtureHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{}") });
    }
}
