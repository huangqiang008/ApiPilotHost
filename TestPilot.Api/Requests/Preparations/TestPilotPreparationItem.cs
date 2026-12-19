using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TestPilot.Api.Requests.Preparations;

/// <summary>集中准备的一条计划修改。使用该计划自身的版本，仅携带用户修改的参数。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TestPilotPreparationItem
{
    public string PlanId { get; set; } = "";
    public int? DataRowsVersion { get; set; }
    public List<TestPilotDataRow>? DataRows { get; set; }
    public bool ConfirmConversion { get; set; }
    public string Revision { get; set; } = "";
    public string EnvironmentId { get; set; } = "";
    public Dictionary<string, JsonNode?> Values { get; set; } = new();
}
