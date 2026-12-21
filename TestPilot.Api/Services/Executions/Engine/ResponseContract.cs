using System.Text.Json;

namespace TestPilot.Api.Services.Executions.Engine;

/// <summary>检查实际返回的 JSON 结构。响应值是数据，不能把其中的模板字符串当成未解析的请求参数。</summary>
internal sealed class ResponseContract(JsonElement schemas)
{
    private int budget = 100_000;

    internal static TestPilotAssertionResult Check(JsonElement responses, JsonElement schemas, int status,
        string? media, string text)
    {
        var check = new TestPilotAssertionResult { Kind = "responseSchema", Message = "OpenAPI 响应结构", Path = "$" };
        try
        {
            if (!responses.TryGetProperty(status.ToString(), out var response) &&
                !responses.TryGetProperty($"{status / 100}XX", out response) &&
                !responses.TryGetProperty("default", out response))
                throw new InvalidDataException($"未声明 HTTP {status} 的响应。");
            JsonElement schema;
            if (response.TryGetProperty("content", out var content) && content.EnumerateObject().Any())
            {
                if (media == null || !(media.EndsWith("/json", StringComparison.OrdinalIgnoreCase) ||
                    media.EndsWith("+json", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("响应媒体类型不是 JSON。");
                var match = content.EnumerateObject().FirstOrDefault(p => p.Name.Split(';')[0].Trim().Equals(media, StringComparison.OrdinalIgnoreCase)).Value;
                if (match.ValueKind == JsonValueKind.Undefined &&
                    !content.TryGetProperty(media.Split('/')[0] + "/*", out match) && !content.TryGetProperty("*/*", out match))
                    throw new InvalidDataException("响应媒体类型与接口声明不符。");
                if (!match.TryGetProperty("schema", out schema)) throw new InvalidDataException("未定义 JSON 响应模型。");
            }
            else if (!response.TryGetProperty("schema", out schema))
            {
                if (status is not (204 or 205 or 304) || text.Length > 0) throw new InvalidDataException("缺少响应模型或预期空响应。");
                check.Passed = true;
                return check;
            }
            using var body = JsonDocument.Parse(text);
            new ResponseContract(schemas).Validate(schema, body.RootElement, "$", 0);
            check.Passed = true;
        }
        catch (InvalidDataException ex) { check.Error = ex.Message; }
        catch (JsonException) { check.Error = "响应不是有效的 JSON。"; }
        catch (InvalidOperationException) { check.Error = "OpenAPI 响应模型格式无效。"; }
        return check;
    }

    private void Validate(JsonElement schema, JsonElement value, string path, int depth)
    {
        if (--budget < 0 || depth > 64) throw new InvalidOperationException();
        if (value.ValueKind == JsonValueKind.Null && schema.TryGetProperty("nullable", out var nullable) && nullable.GetBoolean()) return;
        if (schema.TryGetProperty("$ref", out var reference))
        {
            const string prefix = "#/components/schemas/";
            var key = reference.GetString() ?? "";
            if (!key.StartsWith(prefix, StringComparison.Ordinal) || schemas.ValueKind != JsonValueKind.Object ||
                !schemas.TryGetProperty(TestPilotSchemaReferences.Decode(key[prefix.Length..]), out var target))
                throw new InvalidDataException($"{path} 无法解析模型引用。");
            Validate(target, value, path, depth + 1);
        }
        if (schema.TryGetProperty("allOf", out var all))
            foreach (var part in all.EnumerateArray()) Validate(part, value, path, depth + 1);
        foreach (var rule in new[] { "anyOf", "oneOf" })
        {
            if (!schema.TryGetProperty(rule, out var options)) continue;
            var count = 0;
            foreach (var option in options.EnumerateArray())
            {
                try { Validate(option, value, path, depth + 1); count++; }
                catch (InvalidDataException) { }
            }
            if (count == 0 || rule == "oneOf" && count != 1) throw new InvalidDataException($"{path} 不满足 {rule}。");
        }
        bool Matches(string? type) => type switch
        {
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array,
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "string" => value.ValueKind == JsonValueKind.String,
            "null" => value.ValueKind == JsonValueKind.Null,
            "number" => value.ValueKind == JsonValueKind.Number,
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var n) && decimal.Truncate(n) == n,
            _ => throw new InvalidOperationException()
        };
        if (schema.TryGetProperty("type", out var type))
        {
            if (!(type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Any(t => Matches(t.GetString())) : Matches(type.GetString())))
                throw new InvalidDataException($"{path} 期望 {type}，实际为 {value.ValueKind}。");
        }
        else if (schema.TryGetProperty("properties", out _) && !Matches("object") || schema.TryGetProperty("items", out _) && !Matches("array"))
            throw new InvalidDataException($"{path} 对象或数组类型不符。");
        if (schema.TryGetProperty("enum", out var allowed) && !allowed.EnumerateArray().Any(v => JsonElement.DeepEquals(value, v)))
            throw new InvalidDataException($"{path} 不在声明的枚举内。");
        if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out var items))
        {
            var index = 0;
            foreach (var item in value.EnumerateArray()) Validate(items, item, $"{path}[{index++}]", depth + 1);
        }
        if (value.ValueKind != JsonValueKind.Object) return;
        var known = schema.TryGetProperty("properties", out var properties);
        if (schema.TryGetProperty("required", out var required))
            foreach (var key in required.EnumerateArray())
            {
                var name = key.GetString() ?? "";
                if (known && properties.TryGetProperty(name, out var def) && def.TryGetProperty("writeOnly", out var hidden) && hidden.GetBoolean()) continue;
                if (!value.TryGetProperty(name, out _)) throw new InvalidDataException($"{path}.{name} 缺少必填字段。");
            }
        foreach (var field in value.EnumerateObject())
        {
            if (known && properties.TryGetProperty(field.Name, out var def))
                Validate(def, field.Value, path + "." + field.Name, depth + 1);
            else if (schema.TryGetProperty("additionalProperties", out var extra))
            {
                if (extra.ValueKind == JsonValueKind.False) throw new InvalidDataException($"{path} 存在未声明字段。");
                if (extra.ValueKind == JsonValueKind.Object) Validate(extra, field.Value, path + ".*", depth + 1);
            }
        }
    }
}
