using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

public sealed class ApiVerifyScanChanges
{
    public DateTimeOffset ScannedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<string> Added { get; set; } = new();
    public List<string> Changed { get; set; } = new();
    public List<string> Removed { get; set; } = new();
    public List<string> AffectedPlans { get; set; } = new();
}

/// <summary>源码身份和扫描预览；提交时检查原项目版本，避免覆盖预览期间的编辑。</summary>
public sealed class ApiVerifyScans(ApiVerifyStore store)
{
    private sealed record Entry(string Source, string? ProjectId, string Revision, JsonElement Document, ApiVerifyScanChanges Changes);
    private sealed record Preview(DateTimeOffset Created, List<Entry> Entries, List<object> Failures);
    private readonly ConcurrentDictionary<string, Preview> previews = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string SourceKey(string source)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.Trim()));
        if (File.Exists(path)) return path;
        if (Directory.Exists(path))
        {
            var projects = ApiVerifyController.FindWebProjects(path);
            if (projects.Count == 1) return Path.GetFullPath(projects[0]);
        }
        return path;
    }
    internal static bool SameSource(string? left, string right)
    {
        if (string.IsNullOrWhiteSpace(left)) return false;
        try { return string.Equals(SourceKey(left), SourceKey(right), StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }
    internal static ApiVerifyProject? FindTarget(IEnumerable<ApiVerifyProject> projects, string source) => projects.FirstOrDefault(p => SameSource(p.SourcePath, source));
    private static string Revision(ApiVerifyProject? project) => project is null ? "new" :
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { project.SourcePath, project.Workspace.Apis, project.Workspace.Schemas, project.Workspace.Plans }, Json))));

    private static string Contract(ApiVerifyOperation api, JsonElement schemas)
    {
        var refs = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        void Visit(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Array) { foreach (var item in node.EnumerateArray()) Visit(item); return; }
            if (node.ValueKind != JsonValueKind.Object) return;
            if (node.TryGetProperty("$ref", out var r) && r.ValueKind == JsonValueKind.String && r.GetString()!.StartsWith("#/components/schemas/"))
            {
                var key = r.GetString()!["#/components/schemas/".Length..].Replace("~1", "/").Replace("~0", "~");
                if (!refs.ContainsKey(key) && schemas.ValueKind == JsonValueKind.Object && schemas.TryGetProperty(key, out var model)) { refs[key] = model; Visit(model); }
            }
            foreach (var property in node.EnumerateObject()) Visit(property.Value);
        }
        var definition = JsonSerializer.SerializeToElement(new { api.Method, api.Path, api.Parameters, api.RequestContentType, api.RequestSchema, api.Responses, api.Security }, Json);
        Visit(definition);
        return JsonSerializer.Serialize(new { definition, refs }, Json);
    }

    internal static ApiVerifyScanChanges Compare(ApiVerifyWorkspace current, ApiVerifyWorkspace next)
    {
        var old = current.Apis.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        var incoming = next.Apis.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        var result = new ApiVerifyScanChanges {
            Added = next.Apis.Where(a => !old.ContainsKey(a.Id)).Select(a => a.Id).ToList(),
            Removed = current.Apis.Where(a => !incoming.ContainsKey(a.Id)).Select(a => a.Id).ToList(),
            Changed = next.Apis.Where(a => old.TryGetValue(a.Id, out var previous) && Contract(previous, current.Schemas) != Contract(a, next.Schemas)).Select(a => a.Id).ToList() };
        var touched = result.Changed.Concat(result.Removed).ToHashSet(StringComparer.OrdinalIgnoreCase);
        result.AffectedPlans = current.Plans.Where(p => p.Steps.Any(s => touched.Contains(s.ApiId))).Select(p => p.Id).ToList();
        return result;
    }

    internal async Task<object> PrepareAsync(string source, CancellationToken ct,
        Func<string, string, CancellationToken, Task<JsonDocument>>? scan = null)
    {
        foreach (var pair in previews.Where(p => p.Value.Created < DateTimeOffset.UtcNow.AddMinutes(-15))) previews.TryRemove(pair.Key, out _);
        if (previews.Count >= 16) throw new InvalidOperationException("待确认扫描过多，请先应用已有预览或稍后重试。");
        scan ??= ApiVerifyController.ScanSourceAsync;
        var entries = new List<Entry>(); var failures = new List<object>();
        foreach (var file in ApiVerifyController.FindWebProjects(source))
        {
            try
            {
                using var doc = await scan(source, file, ct);
                var incoming = new ApiVerifyWorkspace(); ApiVerifyOpenApiImporter.Import(incoming, doc.RootElement);
                var existing = await store.ReadAsync(s => FindTarget(s.Projects, file), ct);
                entries.Add(new Entry(file, existing?.Id, Revision(existing), doc.RootElement.Clone(), Compare(existing?.Workspace ?? new(), incoming)));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { failures.Add(new { projectFile = file, error = e.Message, success = false }); }
        }
        var id = Guid.NewGuid().ToString("N"); previews[id] = new Preview(DateTimeOffset.UtcNow, entries, failures);
        return new { previewId = id, expiresInSeconds = 900, projects = entries.Select(e => new { projectFile = e.Source, projectId = e.ProjectId, changes = e.Changes, success = true }), failures };
    }

    internal async Task<object> ApplyAsync(string previewId, CancellationToken ct)
    {
        if (!previews.TryGetValue(previewId, out var preview) || preview.Created < DateTimeOffset.UtcNow.AddMinutes(-15))
            throw new InvalidOperationException("扫描预览不存在或已过期，请重新扫描。");
        var results = await store.WriteAsync(state =>
        {
            foreach (var entry in preview.Entries)
            {
                var current = FindTarget(state.Projects, entry.Source);
                if (current?.Id != entry.ProjectId || Revision(current) != entry.Revision) throw new InvalidOperationException("预览后项目数据已变化，请重新扫描确认。");
            }
            var results = new List<object>();
            foreach (var entry in preview.Entries)
            {
                var target = FindTarget(state.Projects, entry.Source);
                if (target is null)
                {
                    var id = "project_" + Guid.NewGuid().ToString("N");
                    target = new ApiVerifyProject { Id = id, Name = Path.GetFileNameWithoutExtension(entry.Source), SourcePath = entry.Source,
                        Workspace = new ApiVerifyWorkspace { ProjectId = id, Environments = new() { new() { Id = "local", Name = "本机开发", BaseUrl = "http://localhost:8001" } } } };
                    state.Projects.Add(target);
                }
                foreach (var plan in target.Workspace.Plans) ApiVerifyPlanSnapshot.Ensure(plan, target.Workspace);
                var imported = ApiVerifyOpenApiImporter.Import(target.Workspace, entry.Document);
                target.Workspace.Apis.RemoveAll(a => entry.Changes.Removed.Contains(a.Id));
                foreach (var plan in target.Workspace.Plans.Where(p => entry.Changes.AffectedPlans.Contains(p.Id)))
                { plan.NeedsReview = true; plan.ReviewReasons = entry.Changes.Changed.Concat(entry.Changes.Removed).Where(id => plan.Steps.Any(s => s.ApiId == id)).ToList(); }
                target.SourcePath = entry.Source; target.UpdatedAt = DateTimeOffset.UtcNow;
                target.Workspace.LastScan = entry.Changes;
                state.ActiveProjectId = target.Id;
                var references = System.Xml.Linq.XDocument.Load(entry.Source).Descendants().Where(e => e.Name.LocalName == "ProjectReference")
                    .Select(e => (string?)e.Attribute("Include")).Where(v => v is not null).ToArray();
                var directory = Path.GetDirectoryName(entry.Source)!;
                var controllerFiles = Directory.EnumerateFiles(directory, "*Controller.cs", SearchOption.AllDirectories)
                    .Where(p => !p.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
                    .Select(p => Path.GetRelativePath(directory, p)).ToArray();
                results.Add(new { success = true, projectId = target.Id, projectName = target.Name, projectFile = entry.Source,
                    references, controllerFiles, operations = imported.Added + imported.Updated, imported.Added, imported.Updated, changes = entry.Changes });
            }
            return results;
        }, ct);
        previews.TryRemove(previewId, out _);
        return new { projects = results, failures = preview.Failures };
    }
}
