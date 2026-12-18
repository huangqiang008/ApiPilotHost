namespace TestPilot.Api.Models.Plans;

/// <summary>一次生成并分别保存到同一项目的多条场景计划。</summary>
public sealed class TestPilotPlanBatch
{
    public string ProjectId { get; set; } = "";
    public List<TestPilotPlan> Plans { get; set; } = new();
    /// <summary>整批计划的覆盖检查，包括无执行条件的场景。</summary>
    public List<TestPilotCoverage> Coverage { get; set; } = new();
}
