using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.ApiCatalog;

/// <summary>
/// 将 OpenAPI 3.0 / 3.1 JSON 转换为可检索、可执行的本地接口目录。
/// </summary>
public static class TestPilotOpenApiImporter
{
    private static readonly string[] HttpMethods = new[] { "get", "post", "put", "patch", "delete", "head", "options", "trace" };
    private static readonly string[] RequestContentPriority = new[] { "application/json", "application/problem+json", "application/x-www-form-urlencoded", "multipart/form-data", "text/plain" };

    /// <summary>
    /// 解析 OpenAPI 文档并合并接口。已有的用户备注和标签按 method + path 保留。
    /// </summary>
    public static (int Added, int Updated) Import(TestPilotWorkspace workspace, JsonElement document, bool replaceCatalog = false)
    {
        var cleaned = JsonNode.Parse(document.GetRawText());
        TestPilotDescriptionText.Clean(cleaned);
        document = JsonSerializer.SerializeToElement(cleaned);
        if (document.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("OpenAPI 内容必须是 JSON 对象。");
        if (!document.TryGetProperty("openapi", out var version) ||
            version.ValueKind != JsonValueKind.String ||
            version.GetString()?.StartsWith("3.", StringComparison.OrdinalIgnoreCase) != true)
            throw new ArgumentException("仅支持 OpenAPI 3.0 或 3.1 JSON 文档。");
        if (!document.TryGetProperty("paths", out var paths) || paths.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("OpenAPI 文档缺少 paths 对象。");

        var schemas = document.TryGetProperty("components", out var components) &&
                      components.ValueKind == JsonValueKind.Object &&
                      components.TryGetProperty("schemas", out var schemaElement)
            ? schemaElement
            : JsonSerializer.SerializeToElement(new Dictionary<string, object>());

        var existing = workspace.Apis.ToDictionary(api => api.Id, StringComparer.OrdinalIgnoreCase);
        var discovered = new List<TestPilotOperation>();

        foreach (var pathItem in paths.EnumerateObject())
        {
            if (!pathItem.Name.StartsWith('/')) continue;
            if (pathItem.Value.ValueKind != JsonValueKind.Object) continue;

            foreach (var method in HttpMethods)
            {
                if (!pathItem.Value.TryGetProperty(method, out var operation) || operation.ValueKind != JsonValueKind.Object)
                    continue;

                var methodName = method.ToUpperInvariant();
                // 接口身份由方法和路径确定。修改摘要或 operationId 可复用旧备注，修改路由则会形成新的接口 ID。
                var id = $"{methodName}:{pathItem.Name}";
                var tags = GetStringArray(operation, "tags");
                var parameters = new List<TestPilotParameter>();
                var pathParameters = GetParameters(pathItem.Value);
                var operationParameters = GetParameters(operation);

                // 先合并路径级参数，操作级参数仅覆盖位置和名称都相同的定义。
                foreach (var item in pathParameters.Concat(operationParameters))
                {
                    var parameter = ResolveComponent(item, components, "parameters", id);
                    var parameterName = GetString(parameter, "name");
                    var parameterIn = GetString(parameter, "in");
                    if (string.IsNullOrWhiteSpace(parameterName) ||
                        string.IsNullOrWhiteSpace(parameterIn)) continue;

                    parameters.RemoveAll(existingParameter =>
                        existingParameter.Name.Equals(parameterName, StringComparison.OrdinalIgnoreCase) &&
                        existingParameter.In.Equals(parameterIn, StringComparison.OrdinalIgnoreCase));
                    parameters.Add(new TestPilotParameter
                    {
                        Name = parameterName,
                        In = parameterIn,
                        Required = parameter.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.True,
                        Description = GetString(parameter, "description") ?? "",
                        Schema = CloneElement(parameter, "schema")
                    });
                }

                var body = operation.TryGetProperty("requestBody", out var requestBody)
                    ? ResolveComponent(requestBody, components, "requestBodies", id) : default;
                var contentType = GetContentType(body);
                discovered.Add(new TestPilotOperation
                {
                    Id = id,
                    Method = methodName,
                    Path = pathItem.Name,
                    Name = GetString(operation, "summary") ?? GetString(operation, "operationId") ?? id,
                    Group = tags.FirstOrDefault() ?? "未分组",
                    Description = JoinDescriptions(GetString(operation, "description"), GetString(operation, "summary")),
                    OperationId = GetString(operation, "operationId") ?? "",
                    Parameters = parameters,
                    RequestContentType = contentType,
                    RequestBodyRequired = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("required", out var bodyRequired) && bodyRequired.ValueKind == JsonValueKind.True,
                    RequestSchema = GetRequestSchema(body, contentType),
                    Responses = CloneElement(operation, "responses") ?? JsonSerializer.SerializeToElement(new Dictionary<string, object>()),
                    Security = CloneElement(operation, "security") ?? JsonSerializer.SerializeToElement(Array.Empty<object>()),
                    SyncedAt = DateTimeOffset.UtcNow
                });
            }
        }

        if (discovered.Count == 0)
            throw new ArgumentException("OpenAPI paths 中没有可导入的 HTTP operation。");

        var duplicate = discovered.GroupBy(api => api.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            throw new ArgumentException($"OpenAPI 文档包含重复接口标识：{duplicate.Key}。");

        var added = 0;
        var updated = 0;
        foreach (var api in discovered)
        {
            if (existing.TryGetValue(api.Id, out var previous))
            {
                api.Notes = previous.Notes;
                api.Tags = previous.Tags ?? new List<string>();
                if (string.IsNullOrWhiteSpace(api.Description) && previous.Description.StartsWith("[AI 推断] ", StringComparison.Ordinal))
                    api.Description = previous.Description;
                api.RequestSchema = PreserveAiDescriptions(api.RequestSchema, previous.RequestSchema);
                api.Responses = PreserveAiDescriptions(api.Responses, previous.Responses) ?? api.Responses;
                foreach (var parameter in api.Parameters)
                {
                    var old = previous.Parameters.FirstOrDefault(p => p.Name == parameter.Name && p.In == parameter.In);
                    if (old is null) continue;
                    if (string.IsNullOrWhiteSpace(parameter.Description) && old.Description.StartsWith("[AI 推断] ", StringComparison.Ordinal)) parameter.Description = old.Description;
                    parameter.Schema = PreserveAiDescriptions(parameter.Schema, old.Schema);
                }
                updated++;
            }
            else
            {
                added++;
            }
        }

        // 增量导入保留其他接口。完整扫描只保留本轮发现的接口和模型。
        var discoveredIds = discovered.Select(api => api.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        workspace.Apis = (replaceCatalog ? discovered : discovered.Concat(workspace.Apis.Where(api => !discoveredIds.Contains(api.Id))))
            .OrderBy(api => api.Group, StringComparer.OrdinalIgnoreCase)
            .ThenBy(api => api.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(api => api.Method, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var mergedSchemas = workspace.Schemas.ValueKind == JsonValueKind.Object
            ? JsonNode.Parse(workspace.Schemas.GetRawText())!.AsObject() : new JsonObject();
        if (schemas.ValueKind == JsonValueKind.Object)
            foreach (var schema in schemas.EnumerateObject())
            {
                var next = JsonNode.Parse(schema.Value.GetRawText());
                MergeAiDescriptions(next, mergedSchemas[schema.Name]);
                mergedSchemas[schema.Name] = next;
            }
        if (replaceCatalog)
            foreach (var key in mergedSchemas.Select(p => p.Key).ToArray())
                if (schemas.ValueKind != JsonValueKind.Object || !schemas.TryGetProperty(key, out _)) mergedSchemas.Remove(key);
        workspace.Schemas = JsonSerializer.SerializeToElement(mergedSchemas);
        CleanCatalog(workspace);
        workspace.ApiCatalogInitialized = true;
        return (added, updated);
    }

    private static JsonElement? PreserveAiDescriptions(JsonElement? next, JsonElement? previous)
    {
        if (next is null || previous is null) return next;
        var currentNode = JsonNode.Parse(next.Value.GetRawText());
        MergeAiDescriptions(currentNode, JsonNode.Parse(previous.Value.GetRawText()));
        return JsonSerializer.SerializeToElement(currentNode);
    }

    /// <summary>只在新节点缺说明或只有代码赋值摘要时继承旧的 AI 说明。结构标识改变后停止沿该分支复用。</summary>
    private static void MergeAiDescriptions(JsonNode? next, JsonNode? previous, bool propertyMap = false)
    {
        if (next is JsonObject current && previous is JsonObject old)
        {
            if (propertyMap)
            {
                foreach (var property in current) MergeAiDescriptions(property.Value, old[property.Key]);
                return;
            }
            foreach (var key in new[] { "type", "format", "$ref", "name", "in" })
                if (current[key] is not JsonObject && old[key] is not JsonObject && current[key] is not JsonArray && old[key] is not JsonArray &&
                    (current[key]?.ToJsonString() ?? "") != (old[key]?.ToJsonString() ?? "")) return;
            if ((string.IsNullOrWhiteSpace(current["description"]?.ToString()) || current["x-apiverify-description-origin"]?.ToString() == "code-assignment") &&
                old["description"]?.ToString().StartsWith("[AI 推断] ", StringComparison.Ordinal) == true)
            {
                current["description"] = old["description"]!.ToString();
                current.Remove("x-apiverify-description-origin");
                current.Remove("x-apiverify-description-source");
            }
            foreach (var property in current.ToArray())
                if (property.Key is not ("description" or "example" or "examples" or "default" or "enum" or "const"))
                    MergeAiDescriptions(property.Value, old[property.Key], property.Key is "properties" or "headers" or "patternProperties" or "$defs");
        }
        else if (next is JsonArray currentArray && previous is JsonArray oldArray && currentArray.Count == oldArray.Count)
            for (var i = 0; i < currentArray.Count; i++) MergeAiDescriptions(currentArray[i], oldArray[i]);
    }

    private static JsonElement ResolveComponent(JsonElement node, JsonElement components, string kind, string id)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var prefix = "#/components/" + kind + "/";
        while (node.ValueKind == JsonValueKind.Object)
        {
            if (!node.TryGetProperty("$ref", out var reference)) return node;
            if (reference.ValueKind != JsonValueKind.String || reference.GetString() is not { } path ||
                !path.StartsWith(prefix, StringComparison.Ordinal) || !seen.Add(path) ||
                components.ValueKind != JsonValueKind.Object || !components.TryGetProperty(kind, out var definitions) ||
                definitions.ValueKind != JsonValueKind.Object ||
                !definitions.TryGetProperty(TestPilotSchemaReferences.Decode(path[prefix.Length..]), out node))
                throw new ArgumentException($"{id} 无法解析 {kind} 引用或存在循环引用：{reference}。");
        }
        throw new ArgumentException($"{id} 的 {kind} 定义必须是对象。");
    }

    private static List<JsonElement> GetParameters(JsonElement value)
    {
        if (!value.TryGetProperty("parameters", out var parameters) || parameters.ValueKind != JsonValueKind.Array)
            return new List<JsonElement>();
        return parameters.EnumerateArray().ToList();
    }

    /// <summary>一个接口只保存一种请求媒体类型。优先取执行器支持的类型，没有命中时保留文档中的第一项。</summary>
    private static string? GetContentType(JsonElement requestBody)
    {
        if (requestBody.ValueKind != JsonValueKind.Object ||
            !requestBody.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.Object) return null;

        foreach (var preferred in RequestContentPriority)
        {
            foreach (var match in content.EnumerateObject())
                if (match.Name.Equals(preferred, StringComparison.OrdinalIgnoreCase)) return match.Name;
        }
        return content.EnumerateObject().Select(item => item.Name).FirstOrDefault();
    }

    /// <summary>按已选的媒体类型取配套模型，避免用另一种编码的字段结构校验当前请求。</summary>
    private static JsonElement? GetRequestSchema(JsonElement requestBody, string? contentType)
    {
        if (contentType is null ||
            !requestBody.TryGetProperty("content", out var content) ||
            !content.TryGetProperty(contentType, out var mediaType) ||
            !mediaType.TryGetProperty("schema", out var schema)) return null;
        return schema.Clone();
    }

    private static JsonElement? CloneElement(JsonElement value, string property) =>
        value.TryGetProperty(property, out var element) ? element.Clone() : null;

    private static string? GetString(JsonElement value, string property) =>
        value.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static string[] GetStringArray(JsonElement value, string property)
    {
        if (!value.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
            return new string[0];
        return array.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString() ?? "")
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .ToArray();
    }

    private static string JoinDescriptions(string? description, string? summary) =>
        string.Join("\n\n", new[] { description, summary }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal));
    /// <summary>整理新导入和旧工作区中的说明。以 schemas 包裹模型字典，让清理逻辑能用字段名识别纯符号引用。</summary>
    internal static void CleanCatalog(TestPilotWorkspace workspace)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var apis = System.Text.Json.JsonSerializer.SerializeToNode(workspace.Apis, options);
        TestPilotDescriptionText.Clean(apis);
        workspace.Apis = System.Text.Json.JsonSerializer.Deserialize<List<TestPilotOperation>>(apis!.ToJsonString(), options)!;
        var schemas = JsonNode.Parse(workspace.Schemas.GetRawText());
        // 只处理接口目录，不修改计划快照、请求样例或参数值。
        var wrapper = new JsonObject { ["schemas"] = schemas };
        TestPilotDescriptionText.Clean(wrapper);
        workspace.Schemas = System.Text.Json.JsonSerializer.SerializeToElement(wrapper["schemas"]);
    }
}
