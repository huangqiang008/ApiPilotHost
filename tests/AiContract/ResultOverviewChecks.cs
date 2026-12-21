using System.Text.Json;
using TestPilot.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

internal static class ResultOverviewChecks
{
    internal static async Task RunAsync()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var now = DateTimeOffset.UtcNow;
        void Check(bool value, string message) { if (!value) throw new Exception(message); }
        var workspace = new TestPilotWorkspace { ProjectId = "local",
            Environments = new() { new() { Id = "local", BaseUrl = "http://fixture.invalid" } },
            Apis = new() { new() { Id = "GET:/test", Path = "/test" } },
            Plans = new[] { "fixed", "failed", "cancel", "new", "running", "interrupted", "legacy", "queued" }.Select(id => new TestPilotPlan {
                Id = id, Name = id, Category = "业务", EnvironmentId = "local", UpdatedAt = now.AddDays(1), Steps = new() { new() {
                    Id = "s", ApiId = "GET:/test", Assertions = new() { new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) } }
                } }
            }).ToList() };
        TestPilotRun Run(string id, string status, int minutes) => new() { Id = id + minutes, PlanId = id, Status = status, Passed = status is "passed" or "cancelled", StartedAt = now.AddMinutes(minutes) };
        workspace.Runs.AddRange(new[] { Run("fixed", "failed", -20), Run("failed", "passed", -19), Run("fixed", "passed", -10),
            Run("cancel", "passed", -20), Run("cancel", "cancelled", -10), Run("failed", "failed", -10), Run("legacy", "completed", -10), Run("deleted", "failed", -1), Run("queued", "passed", -1) });
        workspace.Runs.First(r => r.PlanId == "legacy").Passed = true;
        var executions = new List<TestPilotExecution> {
            new() { ProjectId = "local", TargetId = "running", StartedAt = now, Status = "running" },
            new() { ProjectId = "other", TargetId = "fixed", StartedAt = now, Status = "failed" },
            new() { ProjectId = "local", TargetId = "interrupted", StartedAt = now, Status = "interrupted" },
            new() { ProjectId = "local", Kind = "batch", StartedAt = now, Status = "cancelled", SuiteRun = new() { Items = new() { new() { PlanId = "queued", Status = "cancelled" } } } }
        };
        JsonElement View() => JsonSerializer.SerializeToElement(TestPilotResultOverview.Build(workspace, executions), options);
        string Status(string id) => View().GetProperty("items").EnumerateArray().First(i => i.GetProperty("planId").GetString() == id).GetProperty("status").GetString()!;
        Check(Status("fixed") == "passed", "第一次失败后通过未更新，或计划修改清除了结果");
        Check(Status("failed") == "failed" && Status("cancel") == "cancelled", "最新失败/取消回退到了旧通过");
        Check(Status("new") == "not_run" && Status("running") == "running" && Status("interrupted") == "interrupted", "未执行/执行中/中断状态不正确");
        Check(Status("legacy") == "passed" && Status("queued") == "passed", "旧状态或未启动队列覆盖了真实结果");
        Check(View().GetProperty("total").GetInt32() == 8 && View().GetProperty("counts").EnumerateObject().Sum(p => p.Value.GetInt32()) == 8, "历史执行重复计数或删除计划进入总数");
        TestPilotResultOverview.Remember(workspace, Run("fixed", "passed", -10));
        workspace.Runs.Clear();executions.Clear();
        Check(Status("fixed") == "passed" && Status("cancel") == "cancelled", "历史报告裁剪丢失最近状态");
        TestPilotResultOverview.Remember(workspace, Run("fixed", "failed", -15));
        Check(Status("fixed") == "passed", "较早启动且较晚完成的执行覆盖了较新的结果");
        var item = View().GetProperty("items").EnumerateArray().First(i => i.GetProperty("planId").GetString() == "fixed");
        Check(!item.GetProperty("reportAvailable").GetBoolean(), "被裁剪报告仍提供打开入口");
        var old = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", Path.Combine(Path.GetTempPath(), "testpilot-results-" + Guid.NewGuid().ToString("N")));
        try
        {
            var store = new TestPilotStore();
            await store.WriteAsync(s => { s.Workspace = workspace; return true; });
            Check(await new TestPilotStore().ReadAsync(s => s.Workspace.LatestResults.Any(r => r.PlanId == "fixed" && r.Status == "passed")), "最近状态未持久化");
            // 第 51 份仍是该计划的最近报告，工作区截断不得影响按 ID 读取。
            var retained = Run("fixed", "failed", 0);
            retained.PlanName = "登录 <冒烟>";
            var token = JsonSerializer.SerializeToElement("fixture-private-token");
            retained.Steps = [
                new() { Name = "准备", Passed = true },
                new() {
                    Name = "登录", DataRowName = "第一组", AuthRole = "anonymous", StatusCode = 200,
                    ResponseBody = JsonSerializer.SerializeToElement(new {
                        data = new[] { new { jwToken = token } }, msg = "响应</pre><script>坏数据</script>"
                    }),
                    Assertions = [new() {
                        Kind = "jsonPath", Path = "$.data[0].jwToken", Operator = "notEquals",
                        Message = "会话令牌应刷新", Actual = token, Expected = token, Error = "检查失败 <详情>"
                    }]
                },
                new() { Name = "退出", Skipped = true }
            ];
            await store.WriteAsync(s =>
            {
                s.Workspace.Runs = Enumerable.Range(1, 50).Reverse().Select(i => Run("failed", "passed", i)).Append(retained).ToList();
                return true;
            });
            using var hostFixture = ControllerFixture.Create(store);
            using var requestScope = hostFixture.Services.CreateScope();
            var servicesForTest = requestScope.ServiceProvider;
            var projectController = ActivatorUtilities.CreateInstance<ProjectController>(servicesForTest);
            var controller = ActivatorUtilities.CreateInstance<ResultController>(servicesForTest);
            var recent = await projectController.GetWorkspace(default);
            Check(recent.Runs.Count == 50 && recent.Runs.All(r => r.Id != retained.Id), "工作区历史窗口不正确");
            var detail = (RunDto)((OkObjectResult)await controller.GetRun(retained.Id, default, "local")).Value!;
            Check(detail.Id == retained.Id, "不能按 ID 获取第 51 份报告");
            detail = detail with { PlanName = "客户端修改" };
            Check((await store.ReadRunAsync(retained.Id, default, "local"))!.PlanName != detail.PlanName, "详情修改污染了缓存");
            Check(await controller.GetRun(retained.Id, default, "other") is NotFoundResult, "报告查询忽略了项目变化");
            Check(await controller.GetRun("missing", default, "local") is NotFoundResult, "报告不存在时错误回退到其他记录");
            var report = (FileContentResult)await controller.Report(retained.Id, "html", default, "local");
            var html = System.Text.Encoding.UTF8.GetString(report.FileContents);
            Check(html.Contains("登录 &lt;冒烟&gt;") && html.Contains("第一组 / 登录") && html.Contains("执行角色：未登录"), "导出丢失快照上下文");
            Check(html.Contains("仅看失败") && html.Contains("class=\"step fail\" open") &&
                html.Contains("class=\"step pass\">") && html.Contains("class=\"step skip\">"), "步骤展开状态不正确");
            Check(html.Contains("会话令牌应刷新") && html.Contains("检查失败 &lt;详情&gt;") && html.Contains("响应正文") &&
                html.Contains("响应&lt;/pre&gt;&lt;script&gt;") && !html.Contains("<script>"), "断言或响应展示、转义异常");
            Check(!html.Contains("fixture-private-token") && html.Contains("***") &&
                (await store.ReadRunAsync(retained.Id, default, "local"))!.Steps[1].Assertions[0].Actual?.GetString() == token.GetString(),
                "HTML 导出泄露令牌或改写了历史值");
        }
        finally { Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", old); }
        Console.WriteLine("PASS: latest result per plan, fail-to-pass, latest cancellation/failure, unordered history, edits ignored, running/interrupted and batch queues, project isolation, retained summaries and database persistence.");
    }
}
