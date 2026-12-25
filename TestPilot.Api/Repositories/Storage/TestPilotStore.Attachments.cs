using TestPilot.Database;
using SqlSugar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;

namespace TestPilot.Api.Repositories.Storage;

internal sealed class MissingAttachmentException(string key, IOException cause)
    : IOException($"缺少工作区附件 data/{key}，请核对数据目录并从对应数据库的备份恢复 data/objects。", cause);

public sealed partial class TestPilotStore
{
    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
    private static T Decode<T>(byte[] value) => JsonSerializer.Deserialize<T>(value, JsonOptions)
        ?? throw new InvalidDataException("附件内容为空。");

    private static readonly JsonSerializerOptions FileJson = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 64,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    private sealed record PlanDocument(TestPilotPlan Plan, string? Models, string?[] Snapshots,
        Dictionary<int, string> Uploads);

    private sealed partial class Attachments(TestPilotStore store, SqlSugarClient db, long projectId, List<string>? published, bool onDemand = false)
    {
        private readonly Dictionary<string, AttachmentRow> rows = onDemand ? new() : db.Queryable<AttachmentRow>()
            .Where(x => x.ProjectId == projectId).ToList().ToDictionary(x => x.StorageKey);
        private readonly Dictionary<(string,string),string> shared = new();
        private readonly HashSet<string> used = new();

        private static string UploadExtension(string? name)
        {
            var ext = Path.GetExtension(name);
            return ext is { Length: >= 2 and <= 33 } && ext.Skip(1).All(char.IsAsciiLetterOrDigit)
                ? ext.ToLowerInvariant() : ".bin";
        }

        public string BackupSource(AttachmentRow row) => PathFor(row);

        private string PathFor(AttachmentRow row)
        {
            var root = store.Settings.ProjectDataRoot;
            var parts = row.StorageKey.Split('/');
            var extension = row.Kind == "upload" ? UploadExtension(parts[^1]) : row.Kind == "private" ? ".enc" : ".json";
            if (parts.Length != 4 || parts[0] != "objects" || parts[1] != projectId.ToString() ||
                parts[2] != row.Kind || !parts[2].All(char.IsAsciiLetter) || parts[2].Length == 0 ||
                parts[3].Length != 32 + extension.Length || !parts[3].EndsWith(extension, StringComparison.Ordinal) ||
                !Guid.TryParseExact(parts[3].AsSpan(0, 32), "N", out _))
                throw new InvalidDataException("无效的附件路径。");
            foreach (var part in parts)
            {
                root = Path.Combine(root, part);
                if ((Directory.Exists(root) || File.Exists(root)) && File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("附件路径不能使用链接。");
            }
            return root;
        }

        private byte[] Read(string file, string kind)
        {
            if (!rows.TryGetValue(file, out var row))
            {
                if (!onDemand) throw new KeyNotFoundException("附件未登记。");
                row = db.Queryable<AttachmentRow>().Where(x => x.ProjectId == projectId && x.StorageKey == file).First()
                    ?? throw new KeyNotFoundException("附件未登记。");
                rows.Add(file, row);
            }
            if (row.Kind != kind || row.FormatVersion != 1 || row.State != "ready")
                throw new InvalidDataException("附件版本、类型或状态不匹配。");
            byte[] content;
            try { content = File.ReadAllBytes(PathFor(row)); }
            catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new MissingAttachmentException(row.StorageKey, ex);
            }
            if (content.LongLength != row.RawBytes || Sha256Hex(content) != row.ContentHash)
                throw new InvalidDataException($"附件内容校验失败 {file}");
            return content;
        }

        private sealed record ScopeDocument<T>(string Key, string Type, T Data);

        public static string ScopeType(string key, Type type) =>
            type == typeof(TestPilotRun) ? "checkpoint" : type == typeof(BatchCoverage) ? "batch" :
            key.StartsWith("latest/", StringComparison.Ordinal) ? "latest" : key.Contains('/') ? "item" : "summary";

        public T ReadScope<T>(string file, string key)
        {
            var doc = Get<ScopeDocument<T>>(file, "scope");
            if (doc.Key != key || doc.Type != ScopeType(key, typeof(T)) || doc.Data == null)
                throw new InvalidDataException($"执行范围与文件不匹配 {key} · {file}");
            return doc.Data;
        }

        public string WriteScope<T>(string key, T data, string? previous) =>
            PutJson("scope", new ScopeDocument<T>(key, ScopeType(key, typeof(T)), data), previous);

        public string Migrate(string kind, string json, string? previous)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            var key = previous ?? Put(kind, bytes);
            if (!Read(key, kind).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException($"迁移校验不一致 {key}");
            return key;
        }

        public void Verify(string file, string kind) => _ = Read(file, kind);
        public T Get<T>(string file, string kind) => Decode<T>(Read(file, kind));
        public long Size(string file) => rows[file].RawBytes;
        public void Release(string file) => used.Remove(file);
        public void Keep(string? file)
        {
            if (file != null) used.Add(file);
        }

        public string PutJson<T>(string kind, T value, string? previous = null, bool share = false)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, FileJson);
            // v5 目录采用默认转义。与旧编码等价时也复用同一文件。
            if (previous != null && kind is "catalogmodels" or "apispec" or "scan" &&
                rows[previous].ContentHash != Sha256Hex(bytes) && rows[previous].ContentHash == Sha256Hex(Bytes(value)))
            {
                Keep(previous);
                return previous;
            }
            return Put(kind, bytes, previous, share);
        }

        private string Put(string kind, byte[] bytes, string? previous = null, bool share = false, string extension = ".json")
        {
            var hash = Sha256Hex(bytes);
            if (previous != null && rows[previous].ContentHash == hash)
            {
                Keep(previous);
                return previous;
            }
            // 上传内容相同但扩展名不同时，分别保留对应格式的文件。
            var dedup = kind == "upload" ? Sha256Hex(Encoding.ASCII.GetBytes(extension + hash)) : hash;
            if (share)
            {
                if (shared.Count == 0)
                    foreach (var file in rows.Values.Where(r => r.DedupHash != null))
                        shared.Add((file.Kind, file.DedupHash!), file.StorageKey);
                if (shared.TryGetValue((kind, dedup), out var existing))
                {
                    Keep(existing);
                    return existing;
                }
            }
            var fileId = Guid.NewGuid().ToString("N").ToUpperInvariant();
            var row = new AttachmentRow
            {
                ProjectId = projectId, Kind = kind, FormatVersion = 1,
                StorageKey = $"objects/{projectId}/{kind}/{fileId}{extension}", State = "ready",
                RawBytes = bytes.LongLength, ContentHash = hash, DedupHash = share ? dedup : null,
                CreatedAt = DateTime.UtcNow
            };
            var path = PathFor(row);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                using (var output = new FileStream(path + ".tmp", FileMode.CreateNew, FileAccess.Write))
                {
                    output.Write(bytes);
                    output.Flush(true);
                }
                if (Sha256Hex(File.ReadAllBytes(path + ".tmp")) != hash)
                    throw new IOException($"附件写入校验失败 {row.StorageKey}");

                File.Move(path + ".tmp", path);
                published?.Add(path);
            }
            finally { File.Delete(path + ".tmp"); }
            row.AttachmentId = db.Insertable(row).ExecuteReturnBigIdentity();
            rows.Add(row.StorageKey, row);
            if (share) shared.Add((kind, dedup), row.StorageKey);
            Keep(row.StorageKey);
            return row.StorageKey;
        }

        public TestPilotPlan ReadPlan(string path)
        {
            var doc = Get<PlanDocument>(path, "plan");
            if (doc.Models != null) doc.Plan.SchemasSnapshot = Get<JsonElement>(doc.Models, "models");
            for (int i = 0; i < doc.Plan.Steps.Count; i++)
                if (doc.Snapshots[i] is { } file) doc.Plan.Steps[i].ApiSnapshot = Get<TestPilotOperation>(file, "snapshot");
            foreach (var (index, file) in doc.Uploads)
                doc.Plan.Parameters[index].Value!["base64"] = Convert.ToBase64String(Read(file, "upload"));
            store.RememberHint(path, doc.Plan);
            return doc.Plan;
        }

        public string WritePlan(TestPilotPlan source, string? previous)
        {
            var plan = Clone(source);
            string? models = null;
            if (plan.SchemasSnapshot.ValueKind == JsonValueKind.Object && plan.SchemasSnapshot.EnumerateObject().Any())
            {
                models = PutJson("models", plan.SchemasSnapshot, share: true);
                plan.SchemasSnapshot = JsonSerializer.SerializeToElement(new { });
            }
            var snapshots = new string?[plan.Steps.Count];
            for (int i = 0; i < plan.Steps.Count; i++)
            {
                if (plan.Steps[i].ApiSnapshot is not { } api) continue;
                snapshots[i] = PutJson("snapshot", api, share: true);
                plan.Steps[i].ApiSnapshot = null;
            }
            var uploads = new Dictionary<int, string>();
            for (int i = 0; i < plan.Parameters.Count; i++)
            {
                if (plan.Parameters[i] is not { Type: "file", Value: JsonObject file } ||
                    file["base64"] is not JsonValue value || !value.TryGetValue<string>(out var encoded)) continue;
                byte[] bytes;
                try { bytes = Convert.FromBase64String(encoded); }
                catch (FormatException) { continue; }
                if (Convert.ToBase64String(bytes) != encoded) continue;
                if (bytes.Length > TestPilotUploadLimits.MaxFileBytes) throw new InvalidDataException("上传附件超过大小限制。");
                var extension = UploadExtension(file["fileName"]?.ToString());
                uploads.Add(i, Put("upload", bytes, share: true, extension: extension));
                file.Remove("base64");
            }
            var path = PutJson("plan", new PlanDocument(plan, models, snapshots, uploads), previous);
            if (previous != path)
                foreach (var child in snapshots.Append(models).OfType<string>().Concat(uploads.Values).Distinct())
                    db.Insertable(new AttachmentDepRow { ProjectId = projectId, OwnerFile = path, ChildFile = child }).ExecuteCommand();
            return path;
        }

        public void RetireCheckpoint(string key, List<string> afterCommit)
        {
            if (db.Queryable<ExecutionScopeRow>().Any(r => r.ProjectId == projectId && r.ScopeFile == key)) return;
            if (db.Deleteable<AttachmentRow>().Where(r => r.ProjectId == projectId && r.StorageKey == key && r.Kind == "scope").ExecuteCommand() != 1)
                throw new InvalidDataException("原检查点附件已变化。");
            afterCommit.Add(PathFor(rows[key]));
        }

        // 仅清理本次明确解除引用的文件。物理删除发生在提交之后，避免回滚时丢失原件。
        public void Retire(List<string> afterCommit)
        {
            foreach (var dep in db.Queryable<AttachmentDepRow>().Where(x => x.ProjectId == projectId).ToList())
            {
                if (used.Contains(dep.OwnerFile)) Keep(dep.ChildFile);
                else
                {
                    var owner = dep.OwnerFile;
                    var child = dep.ChildFile;
                    if (db.Deleteable<AttachmentDepRow>().Where(x => x.ProjectId == projectId && x.OwnerFile == owner && x.ChildFile == child).ExecuteCommand() != 1)
                        throw new InvalidDataException("附件依赖已变更。");
                }
            }
            foreach (var pair in rows.Where(p => !used.Contains(p.Key)))
            {
                var key = pair.Value.StorageKey;
                if (db.Deleteable<AttachmentRow>().Where(x => x.ProjectId == projectId && x.StorageKey == key).ExecuteCommand() != 1)
                    throw new InvalidDataException("附件已变更。");
                afterCommit.Add(PathFor(pair.Value));
            }
        }
    }
}
