using System.Text.Json.Nodes;

namespace TestPilot.Api.Models.Plans;

/// <summary>旧计划中的一组参数覆盖值。保留来源和启用标记，便于将历史数据拆分为独立计划。</summary>
public sealed class TestPilotDataRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Evidence { get; set; } = "";
    public JsonObject Values { get; set; } = new();
    /// <summary>本行明确作为非法输入负例的步骤，仍须提供确定的失败断言。</summary>
    public List<string> AllowInvalidInputSteps { get; set; } = new();
}
