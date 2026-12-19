namespace TestPilot.Api.Services.Executions.Engine;

/// <summary>数据行只替换已声明参数，不改变接口和步骤结构。</summary>
internal static class TestPilotDataRows
{
    internal const int MaxRows = 50;
    internal const int MaxExpandedSteps = 1000;

    /// <summary>检查计划的数据行引用和展开规模。行 ID 不区分大小写，参数名按原始大小写匹配。</summary>
    internal static List<string> CheckStructure(TestPilotPlan plan)
    {
        var errors = new List<string>();
        if (plan.DataRows is null || plan.DataRows.Any(r => r is null || r.Values is null || r.AllowInvalidInputSteps is null ||
            r.PendingConfirmations is null || r.Assertions is null || r.Assertions.Any(p => p.Value is null || p.Value.Any(a => a is null))))
            return new() { "数据组、参数、组内断言、待确认项和负例步骤 不能为 null。" };
        if (plan.DataRowsVersion is not (null or 1) || plan.DataRows.Count != 0 && plan.DataRowsVersion is null)
            return ["数据组必须声明 dataRowsVersion=1，旧数据请先预览并确认转换。"];
        if (plan.DataRows.Count > MaxRows) errors.Add("每条计划最多50行测试数据。");
        if (plan.DataRows.Count(r => r.Enabled) * (plan.Steps?.Count ?? 0) > MaxExpandedSteps) errors.Add("数据行展开后最多1000步，请拆分计划或停用部分行。");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parameters = (plan.Parameters ?? new()).Where(p => p is not null).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var row in plan.DataRows)
        {
            if (string.IsNullOrWhiteSpace(row.Id) || row.Id.Length > 100 || !ids.Add(row.Id)) errors.Add("数据行ID为空、重复或超过100字：" + row.Id);
            if (string.IsNullOrWhiteSpace(row.Name) || row.Name.Length > 120) errors.Add("数据行名称须为1–120字：" + row.Id);
            if (string.IsNullOrWhiteSpace(row.Evidence) || row.Evidence.Length > 2000) errors.Add("数据行必须填写源码、测例或人工设计依据，最多2000字：" + row.Name);
            if (string.IsNullOrWhiteSpace(row.Goal) || row.Goal.Length > 1000) errors.Add($"数据组 {row.Name} 必须填写验证目标，最多1000字。");
            if (row.PendingConfirmations.Count > 30 || row.PendingConfirmations.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 1000)) errors.Add($"数据组 {row.Name} 待确认事项最多 30 条，每条 1–1000 字。");
            foreach (var id in row.Assertions.Keys)
                if (!(plan.Steps ?? []).Any(s => s?.Id == id && s.Kind != "manual")) errors.Add($"数据组 {row.Name} 引用不存在的断言步骤 {id}。");
            foreach (var key in row.Values.Select(p => p.Key))
                if (plan.Parameters?.Any(p => p?.Name == key && p.Type == "file") == true)
                    errors.Add($"数据组 {row.Name} 请复用公共文件参数 {key}。");
                else if (!parameters.Contains(key)) errors.Add($"数据行 {row.Name} 引用未声明参数 {key}，名称大小写须与参数定义一致。");
            foreach (var id in row.AllowInvalidInputSteps)
                if (!(plan.Steps ?? new()).Any(s => s is not null && s.Id == id && s.Kind != "manual")) errors.Add($"数据行 {row.Name} 的非法输入步骤不存在：{id}");
        }
        return errors;
    }

    /// <summary>构造一行输入对应的校验副本。未列出的参数继承模板，显式 null 清空该值。共享的步骤和选项按只读使用。</summary>
    internal static TestPilotPlan Materialize(TestPilotPlan plan, TestPilotDataRow row)
    {
        var copy = plan.WithParameters(plan.Parameters.Select(p =>
            p.Name != null && row.Values.TryGetPropertyValue(p.Name, out var value) ? p.WithValue(value) : p).ToList());
        copy.DataRows = [];
        copy.Steps = plan.Steps.Select(s => s.ForRow(row)).ToList();
        return copy;
    }
}
