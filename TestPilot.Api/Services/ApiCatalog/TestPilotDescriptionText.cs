using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TestPilot.Api.Services.ApiCatalog;

/// <summary>源码符号引用不是业务说明；仅识别完整占位引用，不过滤包含引用的正常解释。</summary>
internal static class TestPilotDescriptionText
{
    /// <summary>识别 XML 文档符号及单独出现的限定名。对于只有两段的普通文本，还需核对末段是否与字段名相同。</summary>
    internal static bool IsReference(string? text, string? field = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var value = text.Trim();
        const string marker = "[AI 推断] ";
        if (value.StartsWith(marker, StringComparison.Ordinal)) value = value[marker.Length..].Trim();
        var marked = Regex.IsMatch(value, @"^(?:!:|[TPMFEN]:)");
        if (marked) value = value[2..];
        if (!Regex.IsMatch(value, @"^(?:global::)?[A-Za-z_][A-Za-z0-9_`]*(?:\.[A-Za-z_][A-Za-z0-9_`]*)+$")) return false;
        return marked || value.Count(c => c == '.') >= 2 || field is not null && value[(value.LastIndexOf('.') + 1)..].Equals(field, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>将纯引用移到扩展字段，保留其来源，并将 description 留给真实的字段说明。</summary>
    internal static void Clean(JsonNode? node, string? field = null)
    {
        if (node is JsonArray array) { foreach (var item in array) Clean(item); return; }
        if (node is not JsonObject obj) return;
        field ??= obj["name"] is JsonValue name && name.TryGetValue<string>(out var nameText) ? nameText : null;
        if (IsReference(obj["description"]?.ToString(), field))
        {
            obj["x-apiverify-description-reference"] = obj["description"]!.ToString();
            obj.Remove("description");
            obj.Remove("x-apiverify-description-origin");
        }
        // 跳过示例、默认值、枚举等业务数据。即使示例中存在名为 description 的字段，也不应按文档说明处理。
        foreach (var property in obj.ToArray())
            if (property.Key is "properties" or "schemas" && property.Value is JsonObject fields)
                foreach (var item in fields) Clean(item.Value, item.Key);
            else if (property.Key is not ("example" or "examples" or "default" or "enum" or "const")) Clean(property.Value);
    }

}
