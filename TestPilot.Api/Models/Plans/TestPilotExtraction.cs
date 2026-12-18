namespace TestPilot.Api.Models.Plans;

/// <summary>
/// 响应值到流程变量的映射。
/// </summary>
public sealed class TestPilotExtraction
{
    /// <summary>流程变量名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>响应 JSON 点路径，例如 $.data.loginToken。</summary>
    public string JsonPath { get; set; } = "";
}
