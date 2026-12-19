using System.Text.Json.Nodes;

namespace TestPilot.Api.Models.Plans;

/// <summary>一组差异参数和按步骤 ID 追加的断言。</summary>
public sealed class TestPilotDataRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Goal { get; set; } = "";
    public List<string> PendingConfirmations { get; set; } = [];
    public Dictionary<string, List<TestPilotAssertion>> Assertions { get; set; } = new();
    public string Evidence { get; set; } = "";
    public JsonObject Values { get; set; } = new();
    /// <summary>本行明确作为非法输入负例的步骤，仍须提供确定的失败断言。</summary>
    public List<string> AllowInvalidInputSteps { get; set; } = new();
}
