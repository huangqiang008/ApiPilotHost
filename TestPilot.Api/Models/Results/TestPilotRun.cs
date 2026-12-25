namespace TestPilot.Api.Models.Results;

/// <summary>
/// 一次完整的执行计划运行记录。
/// </summary>
public sealed class TestPilotRun
{
    public string DetailState { get; set; } = "ready";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SummaryOnly { get; set; }

    internal TestPilotRun Summary()
    {
        var view = (TestPilotRun)MemberwiseClone();
        view.Resources = new(Resources);
        view.SummaryOnly = true;
        view.Steps = new();
        view.Unexecuted = null;
        view.DataRows = DataRows.Select(r => r.Snapshot(true)).ToList();
        view.Variables = new();
        return view;
    }

    // 发布时复制列表，已完成并脱敏的步骤不再改变。
    internal TestPilotRun Progress()
    {
        var view = (TestPilotRun)MemberwiseClone();
        view.Resources = new(Resources);
        view.Steps = new(Steps);
        view.DataRows = DataRows.Select(r => r.Snapshot()).ToList();
        view.ElapsedMs = (long)(DateTimeOffset.UtcNow - StartedAt).TotalMilliseconds;
        return view;
    }

    // 取消或中断时未产生步骤结果的检查单独保留，不改变完成数和历史统计。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<PendingStep>? Unexecuted { get; set; }
    public sealed record PendingStep(string? RowId, string StepId, List<CheckSnapshot> Checklist);

    public List<CreatedResource> Resources { get; set; } = [];
    public Diagnosis? Diagnosis { get; set; }
    public RunScope? Scope { get; set; }
    public Dictionary<string, int> RowCounts => DataRows.GroupBy(r => r.Status).ToDictionary(g => g.Key, g => g.Count());
    public List<TestPilotDataRowResult> DataRows { get; set; } = new();
    /// <summary>运行标识。</summary>
    public string Id { get; set; } = "";
    /// <summary>执行计划标识。</summary>
    public string PlanId { get; set; } = "";
    /// <summary>计划名称。</summary>
    public string PlanName { get; set; } = "";
    /// <summary>执行时的计划分类；null 表示旧记录未保存此信息。</summary>
    public string? PlanCategory { get; set; }
    /// <summary>执行时的环境标识及名称，不包含凭据。</summary>
    public string? EnvironmentId { get; set; }
    public string? EnvironmentName { get; set; }
    /// <summary>开始时间。</summary>
    public DateTimeOffset StartedAt { get; set; }
    /// <summary>结束时间。</summary>
    public DateTimeOffset FinishedAt { get; set; }
    /// <summary>总耗时毫秒。</summary>
    public long ElapsedMs { get; set; }
    /// <summary>所有步骤和断言是否通过。</summary>
    public bool Passed { get; set; }
    /// <summary>新记录使用 running、passed、failed 或 cancelled。旧记录缺失该字段时按 completed 和 Passed 还原结果。</summary>
    public string Status { get; set; } = "completed";
    public string? CurrentStepId { get; set; }
    public string? CurrentStepName { get; set; }
    /// <summary>计划预计执行的步骤总数。轮询重试不增加步骤数，取消时还可能追加一条错误说明。</summary>
    public int TotalSteps { get; set; }
    /// <summary>逐步骤结果。</summary>
    public List<TestPilotStepResult> Steps { get; set; } = new List<TestPilotStepResult>();
    /// <summary>执行中产生的变量（敏感变量已遮盖）。</summary>
    public Dictionary<string, string> Variables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
