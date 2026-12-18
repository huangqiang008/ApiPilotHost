namespace TestPilot.Api.Models.Plans;

/// <summary>执行计划的业务摘要及依据；未确定的业务预期阻止执行。</summary>
public sealed class TestPilotPlanDesign
{
    public string Scenario { get; set; } = "";
    public string Preconditions { get; set; } = "";
    public string Operations { get; set; } = "";
    public string ExpectedResult { get; set; } = "";
    public string Basis { get; set; } = "";
    public List<string> SourceIds { get; set; } = new();
    public List<string> PendingConfirmations { get; set; } = new();
}
