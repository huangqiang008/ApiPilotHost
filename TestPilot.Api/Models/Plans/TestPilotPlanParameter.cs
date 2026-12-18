using System.Text.Json.Nodes;

namespace TestPilot.Api.Models.Plans;

/// <summary>已声明、可留待用户填写的场景输入。</summary>
public sealed class TestPilotPlanParameter
{
    internal TestPilotPlanParameter WithValue(JsonNode? value)
    {
        var copy = (TestPilotPlanParameter)MemberwiseClone();
        copy.Value = value;
        return copy;
    }

    internal TestPilotPlanParameter WithoutFileContents()
    {
        if (Value is not JsonObject file || !file.ContainsKey("base64") || !file.ContainsKey("fileName")) return this;
        var copy = (TestPilotPlanParameter)MemberwiseClone();
        copy.Value = new JsonObject { ["fileName"] = file["fileName"]?.DeepClone(),
            ["contentType"] = file["contentType"]?.DeepClone(), ["storedFile"] = true };
        return copy;
    }

    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>null 表示未填。空字符串是显式输入，不能把二者合并，否则会改变环境继承和负例行为。</summary>
    public JsonNode? Value { get; set; }
    public string Type { get; set; } = "auto";
    /// <summary>可选值按 JSON 类型和值匹配，空集合表示不限制选项。页面应提交选项原值而非显示文字。</summary>
    public List<JsonNode?> Choices { get; set; } = new();
}
