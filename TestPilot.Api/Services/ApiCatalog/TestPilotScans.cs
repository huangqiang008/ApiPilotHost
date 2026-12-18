using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.ApiCatalog;

/// <summary>源码身份和扫描预览；提交时检查原项目版本，避免覆盖预览期间的编辑。</summary>
public sealed class TestPilotScans(TestPilotStore store)
{
    private sealed record Entry(string Source, string? ProjectId, string Revision, TestPilotWorkspace Catalog,
        TestPilotScanChanges Changes, int Added, int Updated, string?[] References, string[] ControllerFiles);
    private sealed record Preview(DateTimeOffset Created, List<Entry> Entries, List<object> Failures);
    private readonly ConcurrentDictionary<string, Preview> previews = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>把目录或项目文件转换为用于匹配工作区的绝对路径。目录是否能归一到文件取决于当前可发现的 Web 项目数。</summary>
    internal static string SourceKey(string source)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.Trim()));
        if (File.Exists(path)) return path;
        if (Directory.Exists(path))
        {
            var projects = TestPilotProjectScanner.FindWebProjects(path);
            // 只有一个 Web 项目时，目录和项目文件指向同一来源。多项目目录无法唯一确定目标。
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
    internal static TestPilotProject? FindTarget(IEnumerable<TestPilotProject> projects, string source) => projects.FirstOrDefault(p => SameSource(p.SourcePath, source));
    /// <summary>预览版本涵盖来源绑定、接口、模型和计划。切换执行环境或增加历史报告不影响待应用的扫描差异。</summary>
    private static string Revision(TestPilotProject? project) => project is null ? "new" :
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { project.SourcePath, project.Workspace.Apis, project.Workspace.Schemas, project.Workspace.Plans }, Json)));

    private static JsonNode Contract(TestPilotOperation api, JsonElement schemas)
    {
        var definition = JsonSerializer.SerializeToNode(new
        {
            api.Method, api.Path, api.RequestBodyRequired, api.RequestContentType, api.RequestSchema,
            parameters = api.Parameters.OrderBy(p => p.In, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal),
            api.Responses, api.Security, models = TestPilotSchemaReferences.Collect([api], schemas)
        }, Json)!;
        // 模型名和属性名可以是 description、example 等。默认值和枚举里的对象也属于真实业务数据。
        static void Normalize(JsonNode? node, bool map = false)
        {
            if (node is JsonArray array)
                foreach (var child in array) Normalize(child);
            if (node is not JsonObject obj) return;
            foreach (var (key, value) in obj.ToArray())
            {
                if (map) { Normalize(value); continue; }
                if (key is "description" or "summary" or "title" or "example" or "examples" ||
                    key.StartsWith("x-apiverify-", StringComparison.OrdinalIgnoreCase)) { obj.Remove(key); continue; }
                if (key is "default" or "const" or "security") continue;
                if (key is "required" or "enum" && value is JsonArray items)
                {
                    obj[key] = new JsonArray(items.OrderBy(v => v?.ToJsonString(), StringComparer.Ordinal).Select(v => v?.DeepClone()).ToArray());
                    continue;
                }
                Normalize(value, key is "models" or "properties" or "headers" or "patternProperties" or "$defs" or "mapping" or "content" or "encoding");
            }
        }
        Normalize(definition);
        return definition;
    }

    /// <summary>按接口 ID 区分新增、删除和契约变动。只有引用已变更或移除接口的计划进入复查清单。</summary>
    internal static TestPilotScanChanges Compare(TestPilotWorkspace current, TestPilotWorkspace next)
    {
        var old = current.Apis.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        var incoming = next.Apis.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        var result = new TestPilotScanChanges {
            Added = next.Apis.Where(a => !old.ContainsKey(a.Id)).Select(a => a.Id).ToList(),
            Removed = current.Apis.Where(a => !incoming.ContainsKey(a.Id)).Select(a => a.Id).ToList(),
            Changed = next.Apis.Where(a => old.TryGetValue(a.Id, out var previous) && !JsonNode.DeepEquals(Contract(previous, current.Schemas), Contract(a, next.Schemas))).Select(a => a.Id).ToList() };
        var touched = result.Changed.Concat(result.Removed).ToHashSet(StringComparer.OrdinalIgnoreCase);
        result.AffectedPlans = current.Plans.Where(p => p.Steps.Any(s => touched.Contains(s.ApiId))).Select(p => p.Id).ToList();
        return result;
    }

    internal static void MarkForReview(TestPilotWorkspace workspace, TestPilotScanChanges changes)
    {
        var affected = changes.Changed.Concat(changes.Removed).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var plan in workspace.Plans)
        {
            var reasons = plan.Steps.Select(s => s.ApiId).Where(affected.Contains).ToArray();
            if (reasons.Length == 0) continue;
            plan.NeedsReview = true;
            plan.ReviewReasons = plan.ReviewReasons.Concat(reasons).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    /// <summary>逐个扫描 Web 项目并暂存成功项的文档和差异。失败项单独返回，生成预览不更新工作区。</summary>
    /// <remarks>预览仅保存在当前进程。服务重启或预览超时后需要重新扫描。测试可通过 scan 委托提供本地文档。</remarks>
    internal async Task<object> PrepareAsync(string source, CancellationToken ct,
        Func<string, string, CancellationToken, Task<JsonDocument>>? scan = null, string? projectId = null)
    {
        foreach (var pair in previews.Where(p => p.Value.Created < DateTimeOffset.UtcNow.AddMinutes(-15))) previews.TryRemove(pair.Key, out _);
        if (previews.Count >= 16) throw new InvalidOperationException("待确认扫描过多，请先应用已有预览或稍后重试。");
        scan ??= TestPilotProjectScanner.ScanSourceAsync;
        var entries = new List<Entry>(); var failures = new List<object>();
        var files = TestPilotProjectScanner.FindWebProjects(source);
        if (projectId != null && files.Count != 1)
            throw new ArgumentException("指定项目扫描需要唯一的 Web 项目，请检查源码绑定。");
        foreach (var file in files)
        {
            try
            {
                using var doc = await scan(source, file, ct);
                var target = (await store.ProjectSummariesAsync(ct)).FirstOrDefault(p => SameSource(p.SourcePath, file));
                var existing = target is null ? null : await store.ReadProjectAsync(target.Id, ct);
                var previous = existing?.Workspace ?? new();
                var incoming = new TestPilotWorkspace { Apis = previous.Apis, Schemas = previous.Schemas };
                var imported = TestPilotOpenApiImporter.Import(incoming, doc.RootElement, replaceCatalog: true);
                var references = System.Xml.Linq.XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "ProjectReference")
                    .Select(e => (string?)e.Attribute("Include")).Where(v => v is not null).ToArray();
                var directory = Path.GetDirectoryName(file)!;
                var controllers = TestPilotProjectScanner.SourceFiles(directory, "*Controller.cs")
                    .Select(p => Path.GetRelativePath(directory, p)).ToArray();
                entries.Add(new Entry(file, existing?.Id, Revision(existing), incoming, Compare(previous, incoming),
                    imported.Added, imported.Updated, references, controllers));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { failures.Add(new { projectFile = file, error = e.Message, success = false }); }
        }
        if (projectId != null && entries.Any(entry => entry.ProjectId != projectId))
            throw new InvalidOperationException("项目绑定已变化，请重新预览。");
        var id = Guid.NewGuid().ToString("N"); previews[id] = new Preview(DateTimeOffset.UtcNow, entries, failures);
        return new { previewId = id, expiresInSeconds = 900, projects = entries.Select(e => new { projectFile = e.Source, projectId = e.ProjectId, changes = e.Changes, success = true }), failures };
    }

    /// <summary>按预览 ID 提交已扫描的文档。任一成功项的目标项目或版本变化都会中止整批写入。</summary>
    internal async Task<object> ApplyAsync(string previewId, CancellationToken ct, string? expectedProjectId = null)
    {
        if (!previews.TryGetValue(previewId, out var preview) || preview.Created < DateTimeOffset.UtcNow.AddMinutes(-15))
            throw new InvalidOperationException("扫描预览不存在或已过期，请重新扫描。");
        if (expectedProjectId != null && (preview.Entries.Count != 1 || preview.Entries[0].ProjectId != expectedProjectId))
            throw new ArgumentException("扫描预览与指定项目不一致。");
        // 在锁外解析目录别名。提交时复核所有绑定，防止解析期间绑定被添加、修改或删除。
        var bindings = await store.ProjectSummariesAsync(ct);
        var targets = preview.Entries.Select(e => bindings.FirstOrDefault(p => SameSource(p.SourcePath, e.Source))?.Id).ToArray();
        var results = await store.WriteAsync(state =>
        {
            if (!bindings.Select(p => (p.Id, p.SourcePath)).SequenceEqual(state.Projects.Select(p => (p.Id, p.SourcePath))))
                throw new InvalidOperationException("项目绑定已变化，请重新扫描确认。");
            var projects = state.Projects.ToDictionary(p => p.Id, StringComparer.Ordinal);
            foreach (var (entry, projectId) in preview.Entries.Zip(targets))
            {
                var current = projectId is null ? null : projects[projectId];
                if (current?.Id != entry.ProjectId || Revision(current) != entry.Revision) throw new InvalidOperationException("预览后项目数据已变化，请重新扫描确认。");
            }
            var results = new List<object>();
            foreach (var entry in preview.Entries)
            {
                var target = entry.ProjectId is null ? null : projects[entry.ProjectId];
                if (target is null)
                {
                    var id = "project_" + Guid.NewGuid().ToString("N");
                    target = new TestPilotProject { Id = id, Name = Path.GetFileNameWithoutExtension(entry.Source), SourcePath = entry.Source,
                        Workspace = new TestPilotWorkspace { ProjectId = id, Environments = new() { store.Settings.CreateDefaultEnvironment() } } };
                    state.Projects.Add(target);
                }
                // 在替换目录前补齐旧计划的快照，确保复查时仍能看到原先使用的接口定义。
                foreach (var plan in target.Workspace.Plans) TestPilotPlanSnapshot.Ensure(plan, target.Workspace);
                target.Workspace.Apis = entry.Catalog.Apis;
                target.Workspace.Schemas = entry.Catalog.Schemas;
                target.Workspace.ApiCatalogInitialized = true;
                MarkForReview(target.Workspace, entry.Changes);
                target.SourcePath = entry.Source; target.UpdatedAt = DateTimeOffset.UtcNow;
                target.Workspace.LastScan = entry.Changes;
                target.Workspace.UpdatedAt = target.UpdatedAt;
                results.Add(new { success = true, projectId = target.Id, projectName = target.Name, projectFile = entry.Source,
                    references = entry.References, controllerFiles = entry.ControllerFiles,
                    operations = entry.Added + entry.Updated, entry.Added, entry.Updated, changes = entry.Changes });
            }
            return results;
        }, ct, shouldCommit: applied => applied.Count > 0, touchWorkspace: false);
        previews.TryRemove(previewId, out _);
        return new { projects = results, failures = preview.Failures };
    }
}
