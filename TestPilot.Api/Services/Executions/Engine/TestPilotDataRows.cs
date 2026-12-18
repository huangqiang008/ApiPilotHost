using System.Text.Json;

namespace TestPilot.Api.Services.Executions.Engine;

/// <summary>数据行只替换已声明参数，不改变接口和步骤结构。</summary>
internal static class TestPilotDataRows
{
    internal const int MaxRows = 50;
    internal const int MaxExpandedSteps = 1000;

    /// <summary>检查旧计划的数据行引用和展开规模。行 ID 不区分大小写，参数名按原始大小写匹配。</summary>
    internal static List<string> CheckStructure(TestPilotPlan plan)
    {
        var errors = new List<string>();
        if (plan.DataRows is null || plan.DataRows.Any(r => r is null || r.Values is null || r.AllowInvalidInputSteps is null))
            return new() { "数据行、values 和 allowInvalidInputSteps 不能为 null。" };
        if (plan.DataRows.Count > MaxRows) errors.Add("每条计划最多50行测试数据。");
        if (plan.DataRows.Count(r => r.Enabled) * (plan.Steps?.Count ?? 0) > MaxExpandedSteps) errors.Add("数据行展开后最多1000步，请拆分计划或停用部分行。");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parameters = (plan.Parameters ?? new()).Where(p => p is not null).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var row in plan.DataRows)
        {
            if (string.IsNullOrWhiteSpace(row.Id) || row.Id.Length > 100 || !ids.Add(row.Id)) errors.Add("数据行ID为空、重复或超过100字：" + row.Id);
            if (string.IsNullOrWhiteSpace(row.Name) || row.Name.Length > 120) errors.Add("数据行名称须为1–120字：" + row.Id);
            if (string.IsNullOrWhiteSpace(row.Evidence) || row.Evidence.Length > 2000) errors.Add("数据行必须填写源码、测例或人工设计依据，最多2000字：" + row.Name);
            foreach (var key in row.Values.Select(p => p.Key))
                if (!parameters.Contains(key)) errors.Add($"数据行 {row.Name} 引用未声明参数 {key}，名称大小写须与参数定义一致。");
            foreach (var id in row.AllowInvalidInputSteps)
                if (!(plan.Steps ?? new()).Any(s => s is not null && s.Id == id && s.Kind != "manual")) errors.Add($"数据行 {row.Name} 的非法输入步骤不存在：{id}");
        }
        return errors;
    }

    /// <summary>构造一行输入对应的校验副本。未列出的参数继承模板，显式 null 清空该值。共享的步骤和选项按只读使用。</summary>
    internal static TestPilotPlan Materialize(TestPilotPlan plan, TestPilotDataRow row)
    {
        var copy = new TestPilotPlan
        {
            Id = plan.Id,
            Name = plan.Name,
            Category = plan.Category,
            Description = plan.Description,
            EnvironmentId = plan.EnvironmentId,
            Source = plan.Source,
            CreatedAt = plan.CreatedAt,
            UpdatedAt = plan.UpdatedAt,
            NeedsReview = plan.NeedsReview,
            ReviewReasons = plan.ReviewReasons,
            Coverage = plan.Coverage,
            SchemasSnapshot = plan.SchemasSnapshot,
            Parameters = plan.Parameters.Select(p => new TestPilotPlanParameter
            {
                Name = p.Name,
                Description = p.Description,
                Type = p.Type,
                Value = p.Value?.DeepClone(),
                Choices = p.Choices
            }).ToList(),
            // 仅负例行需修改步骤标记，避免为每行复制整张数据表和所有文件。
            Steps = row.AllowInvalidInputSteps.Count == 0 ? plan.Steps : JsonSerializer.Deserialize<List<TestPilotStep>>(JsonSerializer.Serialize(plan.Steps))!
        };
        foreach (var parameter in copy.Parameters)
            if (row.Values.TryGetPropertyValue(parameter.Name, out var value)) parameter.Value = value?.DeepClone();
        foreach (var step in copy.Steps)
            if (row.AllowInvalidInputSteps.Contains(step.Id)) step.AllowInvalidInput = true;
        return copy;
    }

    internal static int StepCount(TestPilotPlan plan) => plan.Steps.Count * (plan.DataRows.Count == 0 ? 1 : plan.DataRows.Count(r => r.Enabled));
}
