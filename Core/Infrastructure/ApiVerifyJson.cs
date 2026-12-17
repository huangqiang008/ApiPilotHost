using System.Text.Json;
using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

internal static class ApiVerifyJson
{
    /// <summary>通过 JSON 往返构造独立节点树，保留为兼容扩展方法。</summary>
    public static JsonNode DeepClone(this JsonNode node) => JsonNode.Parse(node.ToJsonString())!;
    /// <summary>将可变节点转换为可保存在断言和报告中的独立 JSON 值。</summary>
    public static JsonElement AsJsonElement(this JsonNode node) => JsonSerializer.SerializeToElement(node);
    /// <summary>断言、轮询和参数选项共用的 JSON 比较规则。对象忽略属性顺序，数组逐项比较，字符串和数字保持类型区别。</summary>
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
        // 可转换为 decimal 的数值按数值比较，例如 1 和 1.0 相等。超出表示范围时退回原始文本比较。
        if (ae.ValueKind == JsonValueKind.Number && ae.TryGetDecimal(out var x) && be.TryGetDecimal(out var y)) return x == y;
        return ae.ValueKind == JsonValueKind.String ? ae.GetString() == be.GetString() : ae.GetRawText() == be.GetRawText();
    }
}
