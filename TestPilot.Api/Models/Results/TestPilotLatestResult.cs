namespace TestPilot.Api.Models.Results;

/// <summary>保留每条计划最近一次执行的摘要。即使历史报告被自动裁剪，仍可展示状态和执行环境。</summary>
public sealed class TestPilotLatestResult
{
    public RunScope? Scope { get; set; }
    public List<TestPilotDataRowResult> DataRows { get; set; } = [];
    public string PlanId { get; set; } = "";
    public string? RunId { get; set; }
    public string Status { get; set; } = "not_run";
    public DateTimeOffset StartedAt { get; set; }
    public string? EnvironmentName { get; set; }
    public string? EnvironmentId { get; set; }
}
