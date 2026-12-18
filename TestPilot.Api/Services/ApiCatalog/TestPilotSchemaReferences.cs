using System.Text.Json;

namespace TestPilot.Api.Services.ApiCatalog;

/// <summary>收集接口实际引用的模型。队列按名称去重，引用链长度不占用调用栈。</summary>
internal static class TestPilotSchemaReferences
{
    internal static string Decode(string token) => token.Replace("~1", "/").Replace("~0", "~");

    internal static JsonElement Collect(IEnumerable<TestPilotOperation> apis, JsonElement catalog, JsonElement retained = default)
    {
        const string prefix = "#/components/schemas/";
        var models = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (retained.ValueKind == JsonValueKind.Object)
            foreach (var property in retained.EnumerateObject()) models[property.Name] = property.Value;
        var queue = new Queue<JsonElement>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        void Visit(JsonElement node, bool map = false)
        {
            if (node.ValueKind == JsonValueKind.Array)
                foreach (var item in node.EnumerateArray()) Visit(item);
            if (node.ValueKind != JsonValueKind.Object) return;
            foreach (var p in node.EnumerateObject())
            {
                if (!map && p.Name is "example" or "examples" or "default" or "enum" or "const") continue;
                if (!map && p.Name == "$ref" && p.Value.ValueKind == JsonValueKind.String &&
                    p.Value.GetString() is { } reference && reference.StartsWith(prefix, StringComparison.Ordinal))
                {
                    var key = Decode(reference[prefix.Length..].Split('/')[0]);
                    if (!visited.Add(key)) continue;
                    if (models.TryGetValue(key, out var model)) queue.Enqueue(model);
                    else if (catalog.ValueKind == JsonValueKind.Object && catalog.TryGetProperty(key, out model))
                    {
                        models.Add(key, model);
                        queue.Enqueue(model);
                    }
                }
                else Visit(p.Value, !map && p.Name is "properties" or "patternProperties" or "$defs" or "headers");
            }
        }
        foreach (var api in apis)
        {
            foreach (var parameter in api.Parameters)
                if (parameter.Schema is { } schema) Visit(schema);
            if (api.RequestSchema is { } request) Visit(request);
            Visit(api.Responses);
        }
        while (queue.TryDequeue(out var model)) Visit(model);
        return JsonSerializer.SerializeToElement(models);
    }
}
