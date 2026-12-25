using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TestPilot.Api.Requests.Preparations;

/// <summary>单计划输入补丁。允许切换环境、按参数名赋值和按步骤 ID 调整角色，拒绝未声明字段以防误提交整份计划。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TestPilotPreparationRequest
{
    public string ProjectId { get; set; } = "";
    public int? DataRowsVersion { get; set; }
    public List<TestPilotDataRow>? DataRows { get; set; }
    public bool ConfirmConversion { get; set; }
    public string Revision { get; set; } = "";
    public string EnvironmentId { get; set; } = "";
    public Dictionary<string, JsonNode?> Values { get; set; } = new();
    public string[] InheritParameters { get; set; } = [];
    public string? EnvironmentRevision { get; set; }
    /// <summary>键为步骤 ID。省略的步骤保留角色，空字符串恢复默认认证，anonymous 明确排除公共认证。</summary>
    public Dictionary<string, string> AuthRoles { get; set; } = new();
}
