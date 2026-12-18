namespace TestPilot.Api.Models.Plans;

/// <summary>一条可追溯的设计依据。Id 在同一次生成中唯一，计划通过 SourceIds 引用它。</summary>
public sealed class TestPilotTestSource
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Location { get; set; } = "";
    public string Version { get; set; } = "";
    public string Excerpt { get; set; } = "";
}
