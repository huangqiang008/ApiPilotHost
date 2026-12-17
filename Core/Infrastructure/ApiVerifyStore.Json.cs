using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyStore
{
    // 仅磁盘 JSON 使用中文可读的缩进格式，不改变 HTTP、MCP 和版本计算的序列化规则。
    private static readonly JsonSerializerOptions DiskJson = new(JsonOptions)
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private sealed record WorkspaceIndex(int Version, Guid Revision, string ActiveProjectId,
        ApiVerifyAiConfigurationRequest Ai, bool McpEnabled, string McpToken, Dictionary<string, string> Folders);
    private sealed record ProjectInfo(string Id, string Name, string? SourcePath,
        DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, int Version, DateTimeOffset WorkspaceUpdatedAt,
        bool ApiCatalogInitialized, ApiVerifyScanChanges? LastScan);
    private Dictionary<string, string> folders = new();
    private Dictionary<string, string> fileHashes = new(StringComparer.OrdinalIgnoreCase);
    private string? indexHash;

    private static bool ValidFolder(string name) => !string.IsNullOrWhiteSpace(name) &&
        name == Path.GetFileName(name) && name.TrimEnd(' ', '.') == name && !Regex.IsMatch(name, @"[<>:""/\\|?*\x00-\x1f]");

    private async Task<ApiVerifyState> ReadStorageAsync(CancellationToken ct)
    {
        using var writer = LockStorage();
        RecoverPending();
        if (!File.Exists(statePath))
        {
            if (Directory.EnumerateDirectories(Settings.ProjectDataRoot).Any(d => File.Exists(Path.Combine(d, "project.json"))))
                throw new InvalidDataException("已有项目数据，但缺少 data/workspace.json，请恢复索引。");
            var legacyPath = Path.Combine(Settings.DataRoot, "workspace.v1.protected");
            if (!File.Exists(legacyPath))
            {
                var empty = new ApiVerifyState();
                MigrateProjects(empty);
                return empty;
            }

            // 旧文件保留作为回退副本，写入新索引前先确认源文件没有变化。
            using var legacyLock = new FileStream(legacyPath + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            var before = Hash(await File.ReadAllBytesAsync(legacyPath, ct));
            var legacy = await ReadLegacyAsync(legacyPath, ct);
            var backup = Path.Combine(Settings.DataRoot, $"before-json-{before}.protected");
            if (!File.Exists(backup)) File.Copy(legacyPath, backup);
            if (Hash(await File.ReadAllBytesAsync(backup, ct)) != before || Hash(await File.ReadAllBytesAsync(legacyPath, ct)) != before)
                throw new IOException("旧版数据已变化或备份校验失败，停止迁移。");
            await SaveLockedAsync(legacy, ct);
            return legacy;
        }

        var bytes = await File.ReadAllBytesAsync(statePath, ct);
        var index = JsonSerializer.Deserialize<WorkspaceIndex>(bytes, DiskJson);
        if (index is not { Version: 1, Folders.Count: > 0, Ai: not null } ||
            !index.Folders.ContainsKey(index.ActiveProjectId) ||
            index.Folders.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != index.Folders.Count)
            throw new InvalidDataException("工作台 data/workspace.json 的项目索引无效。");
        var result = new ApiVerifyState
        {
            ActiveProjectId = index.ActiveProjectId, Ai = index.Ai, McpEnabled = index.McpEnabled, McpToken = index.McpToken
        };
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, folder) in index.Folders)
        {
            if (!ValidFolder(folder)) throw new InvalidDataException("项目目录无效。");
            async Task<byte[]> Read(string name)
            {
                var key = $"{folder}/{name}";
                var path = DataPath(key);
                var content = await File.ReadAllBytesAsync(path, ct);
                hashes[key] = Hash(content);
                return content;
            }
            async Task<T> Json<T>(string name) => JsonSerializer.Deserialize<T>(await Read(name), DiskJson)
                ?? throw new InvalidDataException($"文件内容为空：{folder}/{name}");

            var info = await Json<ProjectInfo>("project.json");
            if (info.Id != id) throw new InvalidDataException($"项目标识与工作台索引不一致：{folder}");
            var w = new ApiVerifyWorkspace
            {
                ProjectId = id, Version = info.Version, UpdatedAt = info.WorkspaceUpdatedAt,
                ApiCatalogInitialized = info.ApiCatalogInitialized, LastScan = info.LastScan,
                Apis = await Json<List<ApiVerifyOperation>>("apis.json"),
                Schemas = await Json<JsonElement>("schemas.json"),
                Environments = await Json<List<ApiVerifyEnvironment>>("environments.json"),
                Plans = await Json<List<ApiVerifyPlan>>("plans.json"),
                Generations = await Json<List<ApiVerifyGeneration>>("generations.json"),
                Suites = await Json<List<ApiVerifySuite>>("suites.json"),
                Runs = await Json<List<ApiVerifyRun>>("reports/runs.json"),
                Executions = await Json<List<ApiVerifyExecution>>("reports/executions.json"),
                SuiteRuns = await Json<List<ApiVerifySuiteRun>>("reports/suite-runs.json"),
                LatestResults = await Json<List<ApiVerifyLatestResult>>("reports/latest.json")
            };
            foreach (var parameter in w.Plans.SelectMany(plan => plan.Parameters))
            {
                if (parameter.Type != "file" || parameter.Value is not JsonObject file ||
                    file["base64"] is not JsonObject reference || reference["attachment"] is null) continue;
                var name = reference["attachment"]!.GetValue<string>();
                if (!IsAttachment(name)) throw new InvalidDataException($"项目 {folder} 的附件路径无效。");
                var content = await Read(name);
                if (AttachmentName(content) != name) throw new InvalidDataException($"项目 {folder} 附件校验失败。");
                file["base64"] = Convert.ToBase64String(content);
            }
            result.Projects.Add(new ApiVerifyProject
            {
                Id = id, Name = info.Name, SourcePath = info.SourcePath, CreatedAt = info.CreatedAt,
                UpdatedAt = info.UpdatedAt, Workspace = w
            });
        }
        folders = index.Folders;
        indexHash = Hash(bytes);
        fileHashes = hashes;
        return result;
    }

    // 文件名只使用内容摘要，原上传文件名留在计划元数据中。重复附件在单个项目内共用一份。
    private static string AttachmentName(byte[] bytes) => $"attachments/{Hash(bytes)}.bin";
    private static bool IsAttachment(string name) => Regex.IsMatch(name, @"\Aattachments/[A-F0-9]{64}\.bin\z");

    private static void WriteProject(ApiVerifyProject project, Action<string, byte[]> write)
    {
        var w = project.Workspace;
        w.ProjectId = project.Id;
        void Json<T>(string name, T value) => write(name, JsonSerializer.SerializeToUtf8Bytes(value, DiskJson));
        ApiVerifyPlanParameter StoreFile(ApiVerifyPlanParameter parameter)
        {
            if (parameter.Type != "file" || parameter.Value is not JsonObject file ||
                file["base64"] is not JsonValue value || !value.TryGetValue<string>(out var encoded)) return parameter;
            // 旧计划的无效或非规范输入也要原样保留，交给原有执行校验处理。
            byte[] bytes;
            try { bytes = Convert.FromBase64String(encoded); }
            catch (FormatException) { return parameter; }
            if (Convert.ToBase64String(bytes) != encoded) return parameter;
            var name = AttachmentName(bytes);
            write(name, bytes);
            var copy = file.DeepClone().AsObject();
            copy["base64"] = new JsonObject { ["attachment"] = name };
            return parameter.WithValue(copy);
        }
        Json("project.json", new ProjectInfo(project.Id, project.Name, project.SourcePath, project.CreatedAt,
            project.UpdatedAt, w.Version, w.UpdatedAt, w.ApiCatalogInitialized, w.LastScan));
        Json("apis.json", w.Apis);
        Json("schemas.json", w.Schemas);
        Json("environments.json", w.Environments);
        Json("plans.json", w.Plans.Select(p => p.WithParameters(p.Parameters.Select(StoreFile).ToList())).ToList());
        Json("generations.json", w.Generations);
        Json("suites.json", w.Suites);
        Json("reports/runs.json", w.Runs);
        Json("reports/executions.json", w.Executions);
        Json("reports/suite-runs.json", w.SuiteRuns);
        Json("reports/latest.json", w.LatestResults);
    }

    private async Task SaveAsync(ApiVerifyState value, CancellationToken ct)
    {
        using var writer = LockStorage();
        RecoverPending();
        await SaveLockedAsync(value, ct);
    }

    private async Task SaveLockedAsync(ApiVerifyState value, CancellationToken ct)
    {
        var diskHash = File.Exists(statePath) ? Hash(await File.ReadAllBytesAsync(statePath, ct)) : null;
        if (diskHash != indexHash) throw new IOException("工作区已被其他实例修改，请重新启动当前工作台。");
        var next = new Dictionary<string, string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var changes = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in value.Projects)
        {
            ct.ThrowIfCancellationRequested();
            var stem = ProjectFolder(p.Name);
            var folder = stem;
            for (var suffix = 2; !used.Add(folder); suffix++) folder = $"{stem}-{suffix}";
            next.Add(p.Id, folder);
            WriteProject(p, (name, content) =>
            {
                var key = $"{folder}/{name}";
                var hash = Hash(content);
                if (hashes.TryAdd(key, hash) && fileHashes.GetValueOrDefault(key) != hash)
                    changes.Add(key, content);
            });
        }
        foreach (var key in fileHashes.Keys)
            if (!hashes.ContainsKey(key)) changes.Add(key, null);
        var index = new WorkspaceIndex(1, Guid.NewGuid(), value.ActiveProjectId, value.Ai, value.McpEnabled, value.McpToken, next);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(index, DiskJson);
        await CommitFilesAsync(changes, bytes, ct);
        folders = next;
        fileHashes = hashes;
        indexHash = Hash(bytes);
    }
}
