namespace TestPilot.Api.Models.Executions;

/// <summary>保留每条计划的预检错误和独立状态。尚未运行或报告已清理时 RunId 为空。</summary>
public sealed class TestPilotSuiteItem
{
    public RunScope? Scope { get; set; }
    public List<TestPilotDataRowResult> DataRows { get; set; } = [];
    public string PlanId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "queued";
    public string? RunId { get; set; }
    public List<string> Errors { get; set; } = new();
}
