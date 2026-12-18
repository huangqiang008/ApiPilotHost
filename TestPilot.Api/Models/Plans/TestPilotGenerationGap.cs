namespace TestPilot.Api.Models.Plans;

/// <summary>本轮范围内尚无法形成自动化计划的场景，保留原因与影响，不计入执行通过数量。</summary>
public sealed class TestPilotGenerationGap
{
    public string Scenario { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Impact { get; set; } = "";
}
