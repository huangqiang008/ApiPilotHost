using System.Text.Json;

namespace TestPilot.Api.Models.Results;

/// <summary>
/// 一条断言的执行结果。
/// </summary>
public sealed class TestPilotAssertionResult
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? GroupName { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? AssertionIndex { get; set; }

    public string? Kind { get; set; }
    public string? Path { get; set; }
    public string? Operator { get; set; }
    public JsonElement? Expected { get; set; }
    /// <summary>断言说明。</summary>
    public string Message { get; set; } = "";
    /// <summary>断言是否通过。</summary>
    public bool Passed { get; set; }
    /// <summary>实际值（敏感字段已遮盖）。</summary>
    public JsonElement? Actual { get; set; }
    /// <summary>断言错误信息。</summary>
    public string? Error { get; set; }
}
