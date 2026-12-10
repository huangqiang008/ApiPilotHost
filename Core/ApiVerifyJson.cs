using System.Text.Json;
using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

internal static class ApiVerifyJson
{
    public static JsonNode DeepClone(this JsonNode node) => JsonNode.Parse(node.ToJsonString())!;
    public static JsonElement AsJsonElement(this JsonNode node) => JsonSerializer.SerializeToElement(node);
    public static bool DeepEquals(JsonNode? a, JsonNode? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a is JsonObject ao && b is JsonObject bo)
            return ao.Count == bo.Count && ao.All(p => bo.ContainsKey(p.Key) && DeepEquals(p.Value, bo[p.Key]));
        if (a is JsonArray aa && b is JsonArray ba)
            return aa.Count == ba.Count && aa.Zip(ba).All(p => DeepEquals(p.First, p.Second));
        var ae = a.AsJsonElement();
        var be = b.AsJsonElement();
        if (ae.ValueKind != be.ValueKind) return false;
        if (ae.ValueKind == JsonValueKind.Number && ae.TryGetDecimal(out var x) && be.TryGetDecimal(out var y)) return x == y;
        return ae.ValueKind == JsonValueKind.String ? ae.GetString() == be.GetString() : ae.GetRawText() == be.GetRawText();
    }
}
