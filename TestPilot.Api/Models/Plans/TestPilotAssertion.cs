using System.Text.Json;

namespace TestPilot.Api.Models.Plans;

/// <summary>
/// HTTP 或 JSON 响应断言。
/// </summary>
public sealed class TestPilotAssertion
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? GroupName { get; set => field = value?.Trim(); }

    /// <summary>httpStatus、jsonPath 或 contains。</summary>
    public string Kind { get; set; } = "jsonPath";
    /// <summary>断言路径，jsonPath 断言使用 JSON 点路径。</summary>
    public string? Path { get; set; }
    /// <summary>equals、notEquals、contains、exists、greaterThan 或 arrayLength。</summary>
    public string Operator { get; set; } = "equals";
    /// <summary>断言期望值。</summary>
    public JsonElement Expected { get; set; } = JsonSerializer.SerializeToElement<object?>(null);
    /// <summary>断言说明。</summary>
    public string Message { get; set; } = "";
}
