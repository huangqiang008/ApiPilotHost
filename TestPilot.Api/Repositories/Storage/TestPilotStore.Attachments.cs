using TestPilot.Database;
using Microsoft.AspNetCore.DataProtection;
using SqlSugar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Repositories.Storage;

public sealed partial class TestPilotStore
{
    private static string Key(byte[] id) => Convert.ToHexString(id);
    private static byte[] Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
    private static T Decode<T>(byte[] value) => JsonSerializer.Deserialize<T>(value, JsonOptions)
        ?? throw new InvalidDataException("附件内容为空。");

    private sealed record PlanDocument(TestPilotPlan Plan, byte[]? Models, byte[]?[] Snapshots,
        Dictionary<int, byte[]> Uploads);

    private sealed class Attachments(TestPilotStore store, SqlSugarClient db, long projectId, List<string>? published)
    {
        private readonly Dictionary<string, AttachmentRow> rows = db.Queryable<AttachmentRow>()
            .Where(x => x.ProjectId == projectId).ToList().ToDictionary(x => Key(x.AttachmentId));
        private readonly Dictionary<(string,string),byte[]> shared = new();
        private readonly IDataProtector protector = store.protector.CreateProtector($"files/{projectId}");
        private readonly HashSet<string> used = new();

        private string PathFor(AttachmentRow row)
        {
            var root = store.Settings.ProjectDataRoot;
            var parts = row.StorageKey.Split('/');
            if (parts.Length != 4 || parts[0] != "objects" || parts[1] != projectId.ToString() ||
                !parts[2].All(char.IsAsciiLetter) || parts[2].Length == 0 || parts[3] != Key(row.AttachmentId) + ".bin")
                throw new InvalidDataException("无效的附件路径。");
            foreach (var part in parts)
            {
                root = Path.Combine(root, part);
                if ((Directory.Exists(root) || File.Exists(root)) && File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("附件路径不能使用链接。");
            }
            return root;
        }

        public byte[] Read(byte[] id, string kind)
        {
            var row = rows[Key(id)];
            if (row.Kind != kind || row.FormatVersion != 1 || row.State != "ready")
                throw new InvalidDataException("附件版本、类型或状态不匹配。");
            var stored = File.ReadAllBytes(PathFor(row));
            if (!SHA256.HashData(stored).SequenceEqual(row.StoredHash)) throw new InvalidDataException("附件摘要不匹配。");
            using var input = new MemoryStream(protector.Unprotect(stored));
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            var content = output.ToArray();
            if (content.LongLength != row.RawBytes || !SHA256.HashData(content).SequenceEqual(row.ContentHash))
                throw new InvalidDataException("附件内容校验失败。");
            return content;
        }

        public T Get<T>(byte[] id, string kind) => Decode<T>(Read(id, kind));
        public long Size(byte[] id) => rows[Key(id)].StoredBytes;
        public void Release(byte[] id) => used.Remove(Key(id));
        public void Keep(byte[]? id)
        {
            if (id != null) used.Add(Key(id));
        }

        public byte[] Put(string kind, byte[] bytes, byte[]? previous = null, bool share = false)
        {
            var hash = SHA256.HashData(bytes);
            if (previous != null && rows[Key(previous)].ContentHash.SequenceEqual(hash))
            {
                Keep(previous);
                return previous;
            }
            if (share)
            {
                if (shared.Count == 0)
                    foreach (var file in rows.Values.Where(r => r.DedupHash != null))
                        shared.Add((file.Kind, Key(file.DedupHash!)), file.AttachmentId);
                if (shared.TryGetValue((kind, Key(hash)), out var existing))
                {
                    Keep(existing);
                    return existing;
                }
            }
            var id = Guid.NewGuid().ToByteArray(true);
            using var compressed = new MemoryStream();
            using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, true)) gzip.Write(bytes);
            var stored = protector.Protect(compressed.ToArray());
            var row = new AttachmentRow
            {
                ProjectId = projectId, AttachmentId = id, Kind = kind, FormatVersion = 1,
                StorageKey = $"objects/{projectId}/{kind}/{Key(id)}.bin", State = "ready",
                Codec = "gzip", KeyVersion = "dp-v1", RawBytes = bytes.LongLength, StoredBytes = stored.LongLength,
                ContentHash = hash, StoredHash = SHA256.HashData(stored), DedupHash = share ? hash : null,
                CreatedAt = DateTime.UtcNow
            };
            var path = PathFor(row);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                File.WriteAllBytes(path + ".tmp", stored);
                File.Move(path + ".tmp", path);
                published?.Add(path);
            }
            finally { File.Delete(path + ".tmp"); }
            db.Insertable(row).ExecuteCommand();
            rows.Add(Key(id), row);
            if (share) shared.Add((kind, Key(hash)), id);
            Keep(id);
            return id;
        }

        public TestPilotPlan ReadPlan(byte[] id)
        {
            var doc = Get<PlanDocument>(id, "plan");
            if (doc.Models != null) doc.Plan.SchemasSnapshot = Get<JsonElement>(doc.Models, "models");
            for (int i = 0; i < doc.Plan.Steps.Count; i++)
                if (doc.Snapshots[i] is { } file) doc.Plan.Steps[i].ApiSnapshot = Get<TestPilotOperation>(file, "snapshot");
            foreach (var (index, file) in doc.Uploads)
                doc.Plan.Parameters[index].Value!["base64"] = Convert.ToBase64String(Read(file, "upload"));
            return doc.Plan;
        }

        public byte[] WritePlan(TestPilotPlan source, byte[]? previous)
        {
            var plan = Clone(source);
            byte[]? models = null;
            if (plan.SchemasSnapshot.ValueKind == JsonValueKind.Object && plan.SchemasSnapshot.EnumerateObject().Any())
            {
                models = Put("models", Bytes(plan.SchemasSnapshot), share: true);
                plan.SchemasSnapshot = JsonSerializer.SerializeToElement(new { });
            }
            var snapshots = new byte[]?[plan.Steps.Count];
            for (int i = 0; i < plan.Steps.Count; i++)
            {
                if (plan.Steps[i].ApiSnapshot is not { } api) continue;
                snapshots[i] = Put("snapshot", Bytes(api), share: true);
                plan.Steps[i].ApiSnapshot = null;
            }
            var uploads = new Dictionary<int, byte[]>();
            for (int i = 0; i < plan.Parameters.Count; i++)
            {
                if (plan.Parameters[i] is not { Type: "file", Value: JsonObject file } ||
                    file["base64"] is not JsonValue value || !value.TryGetValue<string>(out var encoded)) continue;
                byte[] bytes;
                try { bytes = Convert.FromBase64String(encoded); }
                catch (FormatException) { continue; }
                if (Convert.ToBase64String(bytes) != encoded) continue;
                if (bytes.Length > TestPilotUploadLimits.MaxFileBytes) throw new InvalidDataException("上传附件超过大小限制。");
                uploads.Add(i, Put("upload", bytes, share: true));
                file.Remove("base64");
            }
            var id = Put("plan", Bytes(new PlanDocument(plan, models, snapshots, uploads)), previous);
            if (previous == null || !previous.SequenceEqual(id))
                foreach (var child in snapshots.Append(models).OfType<byte[]>().Concat(uploads.Values).DistinctBy(Key))
                    db.Insertable(new AttachmentDepRow { ProjectId = projectId, OwnerFile = id, ChildFile = child }).ExecuteCommand();
            return id;
        }

        // 仅清理本次明确解除引用的文件。物理删除发生在提交之后，避免回滚时丢失原件。
        public void Retire(List<string> afterCommit)
        {
            foreach (var dep in db.Queryable<AttachmentDepRow>().Where(x => x.ProjectId == projectId).ToList())
            {
                if (used.Contains(Key(dep.OwnerFile))) Keep(dep.ChildFile);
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
