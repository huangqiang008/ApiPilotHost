using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TestPilot.Api.Services.ApiCatalog;

/// <summary>扫描导出和历史目录读取共用的字段说明处理。</summary>
internal static class TestPilotDescriptionText
{
    // 只翻译能完整识别的字段名。保留未知字段供后续按源码补充。
    internal static string? FieldLabel(string? field, bool list = false)
    {
        if (string.IsNullOrWhiteSpace(field)) return null;
        var words = Regex.Replace(field, @"(?<=[a-z0-9])(?=[A-Z])", "_").ToLowerInvariant()
            .Split(['_', '-'], StringSplitOptions.RemoveEmptyEntries);
        var label = "";
        foreach (var word in words)
        {
            var part = word switch
            {
                "product" => "产品", "item" => "条目", "user" => "用户", "file" => "文件",
                "data" => "数据", "param" or "params" or "parameter" => "参数",
                "id" => "编号", "code" => "编码", "name" => "名称", "type" => "类型",
                "status" => "状态", "message" or "msg" => "消息", "url" => "链接",
                "total" => "总数", "count" => "数量", "rows" or "items" or "list" => "列表",
                "detail" => "详情", "ok" or "success" => "是否成功", "enabled" => "是否启用",
                _ => null
            };
            if (part is null) return null;
            label += part;
        }
        if (label.Length == 0) return null;
        return list && !label.EndsWith("列表", StringComparison.Ordinal)
            ? label + "列表" : label;
    }

    internal static string ResponseDescription(string? text, bool partial)
    {
        var description = string.IsNullOrWhiteSpace(text) ? "返回数据，可能为空。" : text.Trim();
        return partial ? description + " 部分返回字段可能未列出。" : description;
    }

    internal static bool ContainsSource(string text) =>
        text.Contains("```") || text.Contains("取值自代码表达式") ||
        Regex.IsMatch(text, @"=>|\.[A-Za-z_]\w*\s*\(|\bnew\s+[\w.<>]*\s*\{");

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

    /// <summary>识别旧版赋值摘要和纯引用，保留来源、正式说明及示例。</summary>
    internal static void Clean(JsonNode? node, string? field = null)
    {
        if (node is JsonArray array) { foreach (var item in array) Clean(item); return; }
        if (node is not JsonObject obj) return;
        field ??= obj["name"] is JsonValue name && name.TryGetValue<string>(out var nameText) ? nameText : null;
        var text = obj["description"] is JsonValue value && value.TryGetValue<string>(out var description) ? description : null;
        var envelope = text?.IndexOf("[代码推断] 根据返回值及 data 赋值展开", StringComparison.Ordinal) ?? -1;
        if (text?.StartsWith("[代码推断] 取值自", StringComparison.Ordinal) == true)
        {
            if (FieldLabel(field, obj["type"]?.ToString() == "array") is { } label) obj["description"] = label;
            else obj.Remove("description");
        }
        else if (envelope >= 0)
        {
            obj["description"] = ResponseDescription(text![..envelope], obj["x-apiverify-inference-partial"]?.ToString() == "true");
        }
        else if (text is not null && obj["additionalProperties"] is JsonObject values && values["type"]?.ToString() == "array" &&
            Regex.Match(text, """^\s*\{\s*"\{(\w+)\}"\s*:\s*\[\s*\{[\w.]+\}\s*\]\s*\}\s*$""") is { Success: true } template &&
            FieldLabel(template.Groups[1].Value) is { } key)
        {
            obj["description"] = $"以{key}为键，每个键对应一个数据列表。";
        }
        else if (IsReference(text, field))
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
