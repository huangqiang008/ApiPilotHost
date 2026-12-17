using System.Text.Json;
using FarmPaperlessService.ApiVerify;
using Microsoft.AspNetCore.DataProtection;

internal static class GenerationChecks
{
    internal static async Task RunAsync()
    {
        void Check(bool value, string message) { if (!value) throw new Exception(message); }
        void Invalid(Action action) { try { action(); } catch (ArgumentException) { return; } throw new Exception("无效生成数据被接受"); }
        Check(ApiVerifyCompactPolicy.Instructions.StartsWith(ApiVerifyCompactPolicy.IntegrationScope) && ApiVerifyPlanContext.Instructions.StartsWith(ApiVerifyCompactPolicy.IntegrationScope), "生成入口未统一集成测试边界");
        Check(ApiVerifyGenerationPolicy.ResolveMode(null, false) == "selfTest", "无用例未选择自测");
        Check(ApiVerifyGenerationPolicy.ResolveMode("auto", true) == "testCases", "已有用例未选择转换模式");
        Invalid(() => ApiVerifyGenerationPolicy.ResolveMode("testCases", false));
        var generation = new ApiVerifyGeneration { Id = "g", Mode = "selfTest", Goal = "读取数据开发自测", Summary = "仅验证接口契约，业务规则待确认",
            Sources = new() { new() { Id = "s", Kind = "sourceCode", Location = "ReadController.cs:Read", Version = "工作区", Excerpt = "return new { id };" } },
            Gaps = new() { new() { Scenario = "跨组织隔离", Reason = "缺少明确权限规则", Impact = "不能证明数据隔离正确" } } };
        ApiVerifyGenerationPolicy.Validate(generation);
        var plan = new ApiVerifyPlan { Id = "p", Name = "读取", EnvironmentId = "local", GenerationId = "g",
            Design = new() { Scenario = "读取已有数据", Preconditions = "资源已存在", Operations = "查询资源", ExpectedResult = "返回资源ID", Basis = "implementation", SourceIds = new() { "s" }, PendingConfirmations = new() { "资源是否允许跨组织查询" } },
            Steps = new() { new() { Id = "read", ApiId = "GET:/read", Scenario = "plan", Assertions = new() { new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) } } } } };
        ApiVerifyGenerationPolicy.ValidateDesign(plan, generation);
        plan.Design.SourceIds[0] = "foreign";
        Invalid(() => ApiVerifyGenerationPolicy.ValidateDesign(plan, generation));
        plan.Design.SourceIds[0] = "s"; plan.Design.Basis = "requirement";
        Invalid(() => ApiVerifyGenerationPolicy.ValidateDesign(plan, generation));
        plan.Design.Basis = "implementation";
        generation.Mode = "testCases";
        Invalid(() => ApiVerifyGenerationPolicy.Validate(generation));
        generation.Mode = "selfTest";
        var workspace = new ApiVerifyWorkspace { Environments = new() { new() { Id = "local", BaseUrl = "http://fixture.invalid" } },
            Apis = new() { new() { Id = "GET:/read", Path = "/read" } }, Plans = new() { plan }, Generations = new() { generation } };
        Check(ApiVerifyRunner.ValidateForStorage(plan, workspace).Count == 0, "待确认计划不能保存");
        Check(ApiVerifyRunner.ValidateForExecution(plan, workspace).Any(e => e.Contains("预期待确认")), "未知业务预期未阻止执行");
        plan.Design.PendingConfirmations.Clear();
        Check(ApiVerifyRunner.ValidateForExecution(plan, workspace).Count == 0, "明确预期计划仍被阻塞");
        var oldRoot = Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR");
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", Path.Combine(Path.GetTempPath(), "apiverify-generation-" + Guid.NewGuid().ToString("N")));
        var provider = new EphemeralDataProtectionProvider();
        try
        {
            var store = new ApiVerifyStore(provider);
            await store.WriteAsync(s => { s.Workspace = workspace; return true; });
            var reopened = new ApiVerifyStore(provider);
            Check(await reopened.ReadAsync(s => s.Workspace.Generations[0].Gaps[0].Scenario == "跨组织隔离" && s.Workspace.Plans[0].Design!.SourceIds[0] == "s"), "来源或缺口未持久化");
            // 模拟旧版逐条插到首位。批次顺序、无批次计划和已经正序的批次都应保持不变。
            ApiVerifyPlan Item(string id, string? batch, int tick) => new()
                { Id = id, Name = id, GenerationId = batch, CreatedAt = DateTimeOffset.UnixEpoch.AddTicks(tick) };
            await reopened.WriteAsync(s =>
            {
                s.Workspace.Plans = [Item("S10", "new", 10), Item("S02", "new", 2), Item("S01", "new", 1),
                    Item("manual2", null, 8), Item("manual1", null, 7), Item("Z", "old", 1), Item("A", "old", 2)];
                return true;
            });
            string[] expected = ["S01", "S02", "S10", "manual2", "manual1", "Z", "A"];
            var restored = new ApiVerifyStore(provider);
            Check((await restored.ReadDashboardAsync(default)).Plans.Select(p => p.Id).SequenceEqual(expected), "旧批次计划顺序未修复");
            await restored.WriteAsync(s => { s.Workspace.Plans[1].UpdatedAt = DateTimeOffset.UtcNow; return true; });
            var again = new ApiVerifyStore(provider);
            Check((await again.ReadPlanningAsync(default)).Plans.Select(p => p.Id).SequenceEqual(expected), "编辑重启后计划顺序改变");
        }
        finally { Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", oldRoot); }
        var source = Path.Combine(Path.GetTempPath(), "apiverify-generation-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "Fixture.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        File.WriteAllText(Path.Combine(source, "ReadController.cs"), "public class ReadController { public object Read() => new { id = 42 }; }");
        var request = new ApiVerifyGenerateRequest { EnvironmentId = "local", PreferSourceCode = true };
        var context = ApiVerifyPlanContext.Read(request, source, workspace.Apis, workspace.Schemas, true);
        Check(context.Basis == "sourceCode" && context.Sources.Count > 0 && context.TestCases.Count == 0, "无测例自测缺少源码上下文");
        request.TestCases = "TC-001 v2：查询后返回原资源ID；原文优先于实现";
        context = ApiVerifyPlanContext.Read(request, source, workspace.Apis, workspace.Schemas, true);
        Check(context.Basis == "testCases" && context.Sources.Count > 0 && context.TestCases[0].Text == request.TestCases, "用例转换缺少源码或用例预期被替换");
        context = ApiVerifyPlanContext.Read(request, source + "-missing", workspace.Apis, workspace.Schemas, true);
        Check(context.TestCases.Count == 1 && context.Summary.Contains("读取失败"), "源码不可读导致现有用例丢失");
        Console.WriteLine("PASS: no-case self-test, case-first context with source, unavailable source disclosure, source reference validation, pending expectation execution gate, JSON generation/gap persistence.");
    }
}
