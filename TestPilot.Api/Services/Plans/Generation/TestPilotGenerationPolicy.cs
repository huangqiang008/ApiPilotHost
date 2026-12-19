namespace TestPilot.Api.Services.Plans.Generation;

internal static partial class TestPilotGenerationPolicy
{
    /// <summary>自动模式根据是否提供测例选择入口。明确要求已有用例模式却没有测例时拒绝生成。</summary>
    internal static string ResolveMode(string? mode, bool hasCases)
    {
        if (mode is null or "auto") return hasCases ? "testCases" : "selfTest";
        if (mode is not ("selfTest" or "testCases")) throw new ArgumentException("generation_mode须为auto/selfTest/testCases。");
        if (mode == "testCases" && !hasCases) throw new ArgumentException("已有用例模式需要test_cases或test_case_files；没有正式用例请选择selfTest。");
        return mode;
    }

    /// <summary>校验本轮生成的目标、来源和覆盖缺口。已有用例模式还需要能追溯到原测例的来源。</summary>
    internal static void Validate(TestPilotGeneration generation)
    {
        if (generation.Mode is not ("selfTest" or "testCases")) throw new ArgumentException("生成记录mode须为selfTest/testCases。");
        Text(generation.Goal, "生成目标", 4000); Text(generation.Summary, "范围摘要", 8000);
        if (generation.Sources is null || generation.Sources.Count is < 1 or > 100 || generation.Sources.Any(s => s is null) ||
            generation.Gaps is null || generation.Gaps.Count > 200 || generation.Gaps.Any(g => g is null)) throw new ArgumentException("生成依据须为1–100条，缺口最多200条。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in generation.Sources)
        {
            Text(source.Id, "来源ID", 100); Text(source.Location, "来源位置", 2000); Text(source.Excerpt, "依据摘录", 4000);
            if (source.Version is null || source.Version.Length > 200) throw new ArgumentException("来源版本最长200字。");
            if (!ids.Add(source.Id) || source.Kind is not ("requirement" or "design" or "testCase" or "contract" or "sourceCode")) throw new ArgumentException("来源ID重复或kind无效。");
        }
        if (generation.Mode == "testCases" && !generation.Sources.Any(s => s.Kind == "testCase")) throw new ArgumentException("已有用例模式须保留testCase来源（用例编号/位置及版本）。");
        var points = new HashSet<string>();
        if (generation.Points == null || generation.Points.Count > 300) throw new ArgumentException("每次最多生成 300 个测试点。");
        foreach (var point in generation.Points)
        {
            if (point == null || !points.Add(point.Id) || point.SourceIds is not { Count: > 0 } || point.SourceIds.Any(id => !ids.Contains(id)))
                throw new ArgumentException("测试点重复或未关联有效来源。");
            Text(point.Id, "测试点 ID", 100);
            Text(point.Title, "测试点", 500);
            Text(point.Expected, "可观察预期", 2000);
        }
        foreach (var gap in generation.Gaps) { Text(gap.Scenario, "缺口场景", 500); Text(gap.Reason, "缺口原因", 2000); Text(gap.Impact, "缺口影响", 2000); }
    }

    /// <summary>核对单条计划的设计依据与本轮来源。未确认的业务规则允许保留，但由执行预检阻止启动。</summary>
    internal static void ValidateDesign(TestPilotPlan plan, TestPilotGeneration? generation)
    {
        if (plan.Checks == null || plan.Checks.Count > 500 || plan.Checks.Any(c => c == null ||
            generation?.Points.Any(p => p.Id == c.PointId) != true))
            throw new ArgumentException("计划的检查项须关联本轮测试点，最多 500 条。");
        var design = plan.Design;
        if (design is null)
        {
            if (generation is not null) throw new ArgumentException("本轮生成的每条计划须提供design业务摘要。");
            return; // 旧计划仍可维护和执行。
        }
        if (generation is null) throw new ArgumentException("design需要关联有效的生成记录。");
        Text(design.Scenario, "场景", 500); Text(design.Preconditions, "前置条件", 4000);
        Text(design.Operations, "关键业务操作", 8000); Text(design.ExpectedResult, "预期结果", 4000);
        if (design.Basis is not ("requirement" or "design" or "testCase" or "contract" or "implementation")) throw new ArgumentException("design.basis无效。");
        if (design.SourceIds is null || design.SourceIds.Count is < 1 or > 100 || design.SourceIds.Distinct().Count() != design.SourceIds.Count ||
            design.SourceIds.Any(id => !generation.Sources.Any(s => s.Id == id))) throw new ArgumentException("design.sourceIds须关联本轮有效且不重复的来源ID。");
        var sources = generation.Sources.Where(s => design.SourceIds.Contains(s.Id)).ToList();
        if (generation.Mode == "testCases" && !sources.Any(s => s.Kind == "testCase")) throw new ArgumentException("已有用例模式的每条计划须关联原始testCase来源。");
        // 计划用 implementation 表示预期取自实现，来源清单中对应的类型名是 sourceCode。
        var kind = design.Basis == "implementation" ? "sourceCode" : design.Basis;
        if (!sources.Any(s => s.Kind == kind)) throw new ArgumentException("预期依据类型与所关联来源不一致。");
        if (design.PendingConfirmations is null || design.PendingConfirmations.Count > 30) throw new ArgumentException("待确认事项最多30条。");
        foreach (var pending in design.PendingConfirmations) Text(pending, "待确认事项", 1000);
    }

    private static void Text(string? text, string label, int max)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > max) throw new ArgumentException($"{label}须为1–{max}字。");
    }
}
