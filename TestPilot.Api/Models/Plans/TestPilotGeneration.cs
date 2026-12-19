namespace TestPilot.Api.Models.Plans;

/// <summary>一次生成的范围及缺口快照，不维护正式测试用例。</summary>
public sealed class TestPilotGeneration
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? PlanCount { get; set; }
    public List<TestPoint> Points { get; set; } = [];
    public string Id { get; set; } = "";
    public string Mode { get; set; } = "selfTest";
    public string Goal { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<TestPilotTestSource> Sources { get; set; } = new();
    public List<TestPilotGenerationGap> Gaps { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; }
}
