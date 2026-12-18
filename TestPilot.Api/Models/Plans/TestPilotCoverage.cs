namespace TestPilot.Api.Models.Plans;

/// <summary>一个有代码或测例依据的覆盖项；Scenario 留空表示未覆盖。</summary>
public sealed class TestPilotCoverage
{
    public string ApiId { get; set; } = "";
    public string Category { get; set; } = "";
    public string Scenario { get; set; } = "";
    public string Evidence { get; set; } = "";
    public string Reason { get; set; } = "";
}
