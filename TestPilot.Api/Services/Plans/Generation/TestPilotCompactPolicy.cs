namespace TestPilot.Api.Services.Plans.Generation;

internal static partial class TestPilotCompactPolicy
{
    /// <summary>识别当前工作台不能执行的旧计划结构。返回原因供页面展示，读取历史数据时不改写原计划。</summary>
    internal static List<string> Unsupported(TestPilotPlan plan)
    {
        var errors = new List<string>();
        if (plan.DataRowsVersion is not (null or 1) || plan.DataRows?.Count > 0 && plan.DataRowsVersion is null)
            errors.Add("数据组版本不受支持。旧数据已保留，请预览并确认转换后再运行。");
        if (plan.Steps is null || plan.Steps.Any(s => s is null)) return errors;
        if (plan.Steps.Any(s => s.Kind == "manual")) errors.Add("此旧计划包含人工衔接，不能自动执行。请让智能体将无法自动完成的场景列为待补测试项，并保留原计划。");
        if (plan.Steps.Select(s => s.Scenario ?? "").Distinct(StringComparer.Ordinal).Count() > 1)
            errors.Add("此旧计划包含多个步骤场景，请让智能体拆分成一条计划一个场景；不会按场景文字切换变量范围。");
        if (plan.Steps.Any(s => !string.IsNullOrWhiteSpace(s.PreScript) || !string.IsNullOrWhiteSpace(s.PostScript))) errors.Add("当前版本不支持脚本，请让智能体改为结构化步骤。");
        return errors;
    }

    /// <summary>保存前确认计划只有一个变量作用域，再统一兼容字段。必须先检查原始场景，避免归一化掩盖多个场景。</summary>
    internal static void Prepare(TestPilotPlan plan)
    {
        var errors = Unsupported(plan);
        if (errors.Count > 0) throw new ArgumentException(string.Join("；", errors));
        // 同一计划内只用一个固定作用域，展示文字不参与变量隔离。
        foreach (var step in plan.Steps) step.Scenario = "plan";
        foreach (var coverage in plan.Coverage.Where(c => c is not null && !string.IsNullOrEmpty(c.Scenario))) coverage.Scenario = "plan";
    }
}
