using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace TestPilot.Api.Services.ApiCatalog.Descriptions;

/// <summary>补说明前刷新已入库接口的响应结构；不增删接口或切换项目。</summary>
public sealed class TestPilotDescriptionSchemas(TestPilotStore store)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, (string Revision, TestPilotWorkspace Catalog)> cache = new(StringComparer.OrdinalIgnoreCase);
    internal Func<string, string, CancellationToken, Task<JsonDocument>> Scan { get; init; } = TestPilotProjectScanner.ScanSourceAsync;

    internal sealed record Result(string Status, int UpdatedApis = 0, int ExpandedApis = 0,
        IReadOnlyList<string>? UnresolvedApis = null, string? Error = null);

    /// <summary>为已入库接口刷新响应模型，保留已有说明和原计划快照。返回更新数、展开数和仍无法确定的接口。</summary>
    /// <remarks>缓存按项目路径和源码版本复用。串行化刷新可避免多个补说明请求同时构建同一项目。</remarks>
    internal async Task<Result> RefreshAsync(string projectId, CancellationToken ct, string? apiId = null)
    {
        await gate.WaitAsync(ct);
        try
        {
            var project = await store.ReadCatalogAsync(projectId, ct);
            // 复用刷新前的项目快照，避免为确认单个接口存在而额外复制整个工作区。
            if (apiId is not null && !project.Workspace.Apis.Any(a => a.Id.Equals(apiId, StringComparison.OrdinalIgnoreCase)))
                throw new KeyNotFoundException("接口不存在。");
            var workspace = project.Workspace;
            var oldSchemas = JsonObject.Create(workspace.Schemas)!;
            if (ProjectSource.IsClient(project.SourcePath))
                return new("client", UnresolvedApis: workspace.Apis.Where(a => DataSchemas(a.Responses, oldSchemas)
                    .Any(data => IsUnknown(data) || data["x-apiverify-inference-partial"]?.ToString() == "true")).Select(a => a.Id).ToArray());
            if (!workspace.Apis.Any(a => DataSchemas(a.Responses, oldSchemas).Any()))
                return new("not_needed");
            if (string.IsNullOrWhiteSpace(project.SourcePath))
                return new("unavailable", Error: "项目未绑定源码，无法展开 data；请绑定源码后重试。");
            try
            {
                var projects = TestPilotProjectScanner.FindWebProjects(project.SourcePath);
                if (projects.Count != 1) throw new InvalidOperationException("无法唯一确定绑定的 Web 项目，请绑定具体 Web 项目。");
                var source = projects[0];
                // 缓存只复用源码扫描结果。每次仍需与当前目录合并，以保留扫描后补写的字段说明。
                var revision = SourceRevision(source);
                if (!cache.TryGetValue(source, out var cached) || cached.Revision != revision)
                {
                    using var document = await Scan(project.SourcePath, source, ct);
                    if (SourceRevision(source) != revision) throw new InvalidOperationException("扫描期间源码已变化，请重新获取上下文。");
                    var parsed = new TestPilotWorkspace();
                    TestPilotOpenApiImporter.Import(parsed, document.RootElement);
                    cached = (revision, parsed);
                    if (cache.Count >= 8 && !cache.ContainsKey(source)) cache.Remove(cache.Keys.First());
                    cache[source] = cached;
                }
                var incoming = cached.Catalog;
                // 说明变化也更新目录，只有契约变化才标记受影响的计划。
                var next = new TestPilotWorkspace {
                    Apis = workspace.Apis.Select(TestPilotPlanSnapshot.Clone).ToList(),
                    Schemas = workspace.Schemas, Plans = workspace.Plans
                };
                var newSchemas = JsonObject.Create(incoming.Schemas)!;
                var schemas = oldSchemas.DeepClone().AsObject();
                var imported = incoming.Apis.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
                // 只合并现有接口的响应所引用的模型，避免刷新说明时覆盖无关的模型。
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
                    if (DataSchemas(api.Responses, oldSchemas).Any(IsUnknown) &&
                        DataSchemas(scanned.Responses, newSchemas).Any(s => !IsUnknown(s))) expanded++;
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
                var unresolved = next.Apis.Where(a => !imported.ContainsKey(a.Id) || DataSchemas(a.Responses, schemas)
                    .Any(data => IsUnknown(data) || data["x-apiverify-inference-partial"]?.ToString() == "true")).Select(a => a.Id).ToArray();
                var previous = CatalogRevision(workspace);
                var changed = previous != CatalogRevision(next);
                var changes = changed ? TestPilotScans.Compare(workspace, next) : new TestPilotScanChanges();
                if (SourceRevision(source) != revision) throw new InvalidOperationException("分析期间源码已变化，请重新获取上下文。");
                if (changed)
                    await store.WriteAsync(state =>
                    {
                        var current = state.Projects.FirstOrDefault(p => p.Id == projectId);
                        if (current is null || current.SourcePath != project.SourcePath || CatalogRevision(current.Workspace) != previous)
                            throw new InvalidOperationException("项目或接口已变化，请重新获取上下文。");
                        var target = current.Workspace;
                        if (changes.Changed.Count > 0)
                            foreach (var plan in target.Plans) TestPilotPlanSnapshot.Ensure(plan, target);
                        target.Apis = next.Apis;
                        target.Schemas = next.Schemas;
                        TestPilotScans.MarkForReview(target, changes);
                        current.UpdatedAt = DateTimeOffset.UtcNow;
                        return true;
                    }, ct, projectId: projectId);
                return new Result(unresolved.Length == 0 ? "ready" : "partial", changes.Changed.Count, expanded, unresolved);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or JsonException or System.Xml.XmlException)
            {
                return new("failed", Error: e.Message);
            }
        }
        finally { gate.Release(); }
    }

    private static string CatalogRevision(TestPilotWorkspace workspace) => Convert.ToHexString(
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { workspace.Apis, workspace.Schemas })));

    // 内容指纹不依赖时间戳；共享源码和项目引用变化后，下次 context 会重新扫描。
    /// <summary>按稳定的文件顺序计算源码版本，包含项目引用和上级公共构建配置。路径和内容均参与计算。</summary>
    internal static string SourceRevision(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "unbound";
        if (ProjectSource.IsClient(source)) return source;
        var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string path)
        {
            path = Path.GetFullPath(path);
            if (!projects.Add(path)) return;
            files.Add(path);
            var directory = Path.GetDirectoryName(path)!;
            foreach (var file in TestPilotProjectScanner.SourceFiles(directory, "*"))
            {
                if (Path.GetExtension(file) is ".cs" or ".csproj" or ".props" or ".targets") files.Add(file);
            }
            for (var parent = new DirectoryInfo(directory); parent is not null; parent = parent.Parent)
                foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json" })
                    if (File.Exists(Path.Combine(parent.FullName, name))) files.Add(Path.Combine(parent.FullName, name));
            foreach (var reference in XDocument.Load(path).Descendants().Where(e => e.Name.LocalName == "ProjectReference"))
                if ((string?)reference.Attribute("Include") is { } include) Visit(Path.Combine(directory, include));
        }
        foreach (var project in TestPilotProjectScanner.FindWebProjects(source)) Visit(project);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase))
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(file));
            using var stream = File.OpenRead(file);
            hash.AppendData(SHA256.HashData(stream));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string? ReferenceName(JsonObject node) => node["$ref"]?.ToString() is { } reference && reference.StartsWith("#/components/schemas/", StringComparison.Ordinal)
        ? reference["#/components/schemas/".Length..].Replace("~1", "/").Replace("~0", "~") : null;

    /// <summary>沿新结构继承旧说明。允许旧引用模型展开为内联模型，发现类型、格式或引用目标不一致时停止继承。</summary>
    private static void MergeDescriptions(JsonNode? next, JsonNode? previous, JsonObject oldSchemas, bool propertyMap = false)
    {
        if (next is JsonObject current && previous is JsonObject old)
        {
            // properties 下的键是实际业务字段名。即使字段叫 type 或 description，也要按子模型处理。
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

    /// <summary>从各响应状态和媒体类型中查找 data 字段，沿本地引用、组合分支和数组元素继续递归。</summary>
    private static IEnumerable<JsonObject> DataSchemas(JsonElement responses, JsonObject definitions)
    {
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
