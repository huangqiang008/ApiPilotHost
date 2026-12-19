namespace TestPilot.Api.Requests.Executions;

/// <summary>启动时核对 ProjectId 和 Revision。单计划指定 TargetId，临时批次提供有序的 PlanIds。</summary>
public sealed class TestPilotExecutionRequest
{
    public string Kind { get; set; } = "plan";
    public string TargetId { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Revision { get; set; } = "";
    public List<string>? DataRowIds { get; set; }
    public Dictionary<string, List<string>>? Selections { get; set; }
    public string Mode { get; set; } = "normal";
    public List<string> PlanIds { get; set; } = new();
}
