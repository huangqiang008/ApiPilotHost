using System.Text.Json;
using System.Text.Json.Serialization;

namespace TestPilot.Api.Dtos.Mcp;

public sealed record JsonRpcResponse(
    JsonElement? Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Result,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonRpcErrorDto? Error)
{
    [JsonPropertyName("jsonrpc")]
    public string Version => "2.0";
}
