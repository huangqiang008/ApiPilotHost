using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace FarmPaperlessService.ApiVerify;

/// <summary>补说明前刷新已入库接口的响应结构；不增删接口或切换项目。</summary>
public sealed class ApiVerifyDescriptionSchemas(ApiVerifyStore store)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, (string Revision, JsonElement Document)> cache = new(StringComparer.OrdinalIgnoreCase);
    internal Func<string, string, CancellationToken, Task<JsonDocument>> Scan { get; init; } = ApiVerifyController.ScanSourceAsync;

    internal sealed record Result(string Status, int UpdatedApis = 0, int ExpandedApis = 0,
        IReadOnlyList<string>? UnresolvedApis = null, string? Error = null);

    internal async Task<Result> RefreshAsync(string projectId, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var project = await ReadProjectAsync(projectId, ct);
            if (!project.Workspace.Apis.Any(a => DataSchemas(a.Responses, project.Workspace.Schemas).Any()))
                return new("not_needed");
            if (string.IsNullOrWhiteSpace(project.SourcePath))
                return new("unavailable", Error: "项目未绑定源码，无法展开 data；请绑定源码后重试。");
            try
            {
                var projects = ApiVerifyController.FindWebProjects(project.SourcePath);
                if (projects.Count != 1) throw new InvalidOperationException("无法唯一确定绑定的 Web 项目，请绑定具体 Web 项目。");
                var source = projects[0];
                var revision = SourceRevision(source);
                if (!cache.TryGetValue(source, out var cached) || cached.Revision != revision)
                {
                    using var document = await Scan(project.SourcePath, source, ct);
                    if (SourceRevision(source) != revision) throw new InvalidOperationException("扫描期间源码已变化，请重新获取上下文。");
                    cached = (revision, document.RootElement.Clone());
                }
                var incoming = new ApiVerifyWorkspace();
                ApiVerifyOpenApiImporter.Import(incoming, cached.Document);
                cache[source] = cached;
                return await store.WriteAsync(state =>
                {
                    var current = state.Projects.FirstOrDefault(p => p.Id == projectId)
                        ?? throw new InvalidOperationException("项目已删除，请重新获取上下文。");
                    if (current.SourcePath != project.SourcePath) throw new InvalidOperationException("项目源码绑定已变化，请重新获取上下文。");
                    if (SourceRevision(source) != revision) throw new InvalidOperationException("扫描期间源码已变化，请重新获取上下文。");
                    var workspace = current.Workspace;
                    var next = new ApiVerifyWorkspace {
                        Apis = workspace.Apis.Select(ApiVerifyPlanSnapshot.Clone).ToList(),
                        Schemas = workspace.Schemas, Plans = workspace.Plans
                    };
                    var oldSchemas = JsonNode.Parse(workspace.Schemas.GetRawText())!.AsObject();
                    var newSchemas = JsonNode.Parse(incoming.Schemas.GetRawText())!.AsObject();
                    var schemas = oldSchemas.DeepClone().AsObject();
                    var imported = incoming.Apis.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
                    var refs = new HashSet<string>(StringComparer.Ordinal);
                    void References(JsonNode? node)
                    {
                        if (node is JsonObject obj)
                        {
                            if (ReferenceName(obj) is { } name && refs.Add(name)) References(newSchemas[name]);
                            foreach (var property in obj) References(property.Value);
                        }
                        else if (node is JsonArray array) foreach (var item in array) References(item);
                    }
                    var expanded = 0;
                    foreach (var api in next.Apis)
                    {
                        if (!imported.TryGetValue(api.Id, out var scanned)) continue;
                        var response = JsonNode.Parse(scanned.Responses.GetRawText());
                        References(response);
                        MergeDescriptions(response, JsonNode.Parse(api.Responses.GetRawText()), oldSchemas);
                        if (DataSchemas(api.Responses, workspace.Schemas).Any(IsUnknown) &&
                            DataSchemas(scanned.Responses, incoming.Schemas).Any(s => !IsUnknown(s))) expanded++;
                        api.Responses = JsonSerializer.SerializeToElement(response);
                    }
                    foreach (var name in refs)
                    {
                        if (newSchemas[name] is not { } schema) continue;
                        var copy = schema.DeepClone();
                        MergeDescriptions(copy, oldSchemas[name], oldSchemas);
                        schemas[name] = copy;
                    }
                    next.Schemas = JsonSerializer.SerializeToElement(schemas);
                    var changes = ApiVerifyScans.Compare(workspace, next);
                    if (changes.Changed.Count > 0)
                    {
                        foreach (var plan in workspace.Plans) ApiVerifyPlanSnapshot.Ensure(plan, workspace);
                        workspace.Apis = next.Apis;
                        workspace.Schemas = next.Schemas;
                        foreach (var plan in workspace.Plans.Where(p => changes.AffectedPlans.Contains(p.Id)))
                        {
                            plan.NeedsReview = true;
                            plan.ReviewReasons = plan.ReviewReasons.Concat(changes.Changed.Where(id => plan.Steps.Any(s => s.ApiId == id))).Distinct().ToList();
                        }
                        current.UpdatedAt = DateTimeOffset.UtcNow;
                    }
                    var unresolved = workspace.Apis.Where(a => !imported.ContainsKey(a.Id) || DataSchemas(a.Responses, workspace.Schemas)
                        .Any(data => IsUnknown(data) || data["x-apiverify-inference-partial"]?.ToString() == "true")).Select(a => a.Id).ToArray();
                    return new Result(unresolved.Length == 0 ? "ready" : "partial", changes.Changed.Count, expanded, unresolved);
                }, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or JsonException or System.Xml.XmlException)
            {
                return new("failed", Error: e.Message);
            }
        }
        finally { gate.Release(); }
    }

    private Task<ApiVerifyProject> ReadProjectAsync(string id, CancellationToken ct) => store.ReadAsync(s =>
        s.Projects.FirstOrDefault(p => p.Id == id) ?? throw new InvalidOperationException("项目不存在，请重新获取上下文。"), ct);

    // 内容指纹不依赖时间戳；共享源码和项目引用变化后，下次 context 会重新扫描。
    internal static string SourceRevision(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "unbound";
        var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string path)
        {
            path = Path.GetFullPath(path);
            if (!projects.Add(path)) return;
            files.Add(path);
            var directory = Path.GetDirectoryName(path)!;
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                if (file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(p => p is "bin" or "obj" or ".git")) continue;
                if (Path.GetExtension(file) is ".cs" or ".csproj" or ".props" or ".targets") files.Add(file);
            }
            for (var parent = new DirectoryInfo(directory); parent is not null; parent = parent.Parent)
                foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json" })
                    if (File.Exists(Path.Combine(parent.FullName, name))) files.Add(Path.Combine(parent.FullName, name));
            foreach (var reference in XDocument.Load(path).Descendants().Where(e => e.Name.LocalName == "ProjectReference"))
                if ((string?)reference.Attribute("Include") is { } include) Visit(Path.Combine(directory, include));
        }
        foreach (var project in ApiVerifyController.FindWebProjects(source)) Visit(project);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase))
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(file));
            hash.AppendData(SHA256.HashData(File.ReadAllBytes(file)));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string? ReferenceName(JsonObject node) => node["$ref"]?.ToString() is { } reference && reference.StartsWith("#/components/schemas/", StringComparison.Ordinal)
        ? reference["#/components/schemas/".Length..].Replace("~1", "/").Replace("~0", "~") : null;

    private static void MergeDescriptions(JsonNode? next, JsonNode? previous, JsonObject oldSchemas, bool propertyMap = false)
    {
        if (next is JsonObject current && previous is JsonObject old)
        {
            if (propertyMap)
            {
                foreach (var property in current) MergeDescriptions(property.Value, old[property.Key], oldSchemas);
                return;
            }
            var seen = new HashSet<string>();
            while (current["$ref"] is null && ReferenceName(old) is { } name && seen.Add(name) && oldSchemas[name] is JsonObject resolved) old = resolved;
            foreach (var key in new[] { "type", "format", "$ref" })
                if (current[key] is { } value && old[key] is { } oldValue && !JsonNode.DeepEquals(value, oldValue)) return;
            var description = old["description"] is JsonValue text && text.TryGetValue<string>(out var valueText) ? valueText : null;
            if (!string.IsNullOrWhiteSpace(description) && old["x-apiverify-description-origin"]?.ToString() != "code-assignment" &&
                (string.IsNullOrWhiteSpace(current["description"]?.ToString()) || current["x-apiverify-description-origin"]?.ToString() == "code-assignment"))
            {
                current["description"] = description;
                current.Remove("x-apiverify-description-origin");
                current.Remove("x-apiverify-description-source");
            }
            foreach (var property in current.ToArray())
                if (property.Key is not ("description" or "example" or "examples" or "default" or "enum" or "const"))
                    MergeDescriptions(property.Value, old[property.Key], oldSchemas, property.Key == "properties");
        }
        else if (next is JsonArray array && previous is JsonArray oldArray && array.Count == oldArray.Count)
            for (var i = 0; i < array.Count; i++) MergeDescriptions(array[i], oldArray[i], oldSchemas);
    }

    private static bool IsUnknown(JsonObject data) => data["$ref"] is null && data["properties"] is null && data["items"] is null &&
        data["oneOf"] is null && data["anyOf"] is null && data["allOf"] is null && data["additionalProperties"] is not JsonObject &&
        (data["type"] is null || data["type"]!.ToString() == "object");

    private static IEnumerable<JsonObject> DataSchemas(JsonElement responses, JsonElement schemas)
    {
        var definitions = JsonNode.Parse(schemas.GetRawText()) as JsonObject ?? new();
        var visited = new HashSet<string>();
        IEnumerable<JsonObject> Walk(JsonNode? node)
        {
            if (node is not JsonObject obj) yield break;
            if (ReferenceName(obj) is { } name && visited.Add(name))
                foreach (var data in Walk(definitions[name])) yield return data;
            if (obj["properties"] is JsonObject props)
                foreach (var property in props)
                {
                    if (property.Key.Equals("data", StringComparison.OrdinalIgnoreCase) && property.Value is JsonObject data) yield return data;
                    foreach (var child in Walk(property.Value)) yield return child;
                }
            foreach (var key in new[] { "allOf", "oneOf", "anyOf" })
                if (obj[key] is JsonArray options) foreach (var option in options) foreach (var data in Walk(option)) yield return data;
            foreach (var data in Walk(obj["items"])) yield return data;
        }
        if (JsonNode.Parse(responses.GetRawText()) is JsonObject statuses)
            foreach (var status in statuses)
                if (status.Value?["content"] is JsonObject mediaTypes)
                    foreach (var media in mediaTypes)
                        foreach (var data in Walk(media.Value?["schema"])) yield return data;
    }
}
