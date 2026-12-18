namespace TestPilot.Api.Models.Executions;

/// <summary>有序的计划 ID 列表。既能承载历史测试集，也用于封装临时批次。</summary>
public sealed class TestPilotSuite
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> PlanIds { get; set; } = new();
}
