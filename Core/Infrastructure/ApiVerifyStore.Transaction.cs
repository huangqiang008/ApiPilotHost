using System.Text.Json;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyStore
{
    private sealed record Edit(string Key, bool Existed, string? NewHash);
    private sealed record Pending(Guid Id, string IndexHash, List<Edit> Edits);
    private string Journal => Path.Combine(Settings.ProjectDataRoot, ".pending.json");

    private FileStream LockStorage()
    {
        RejectLink(Settings.ProjectDataRoot);
        if (File.Exists(statePath)) RejectLink(statePath);
        if (File.Exists(Journal)) RejectLink(Journal);
        return new FileStream(statePath + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    // 日志和附件引用都只能访问当前工作台项目内已知的文件，不能指定任意本地路径。
    private string DataPath(string key, bool create = false)
    {
        var parts = key.Split('/', 2);
        if (parts.Length != 2 || !ValidFolder(parts[0]) ||
            (parts[1] is not ("project.json" or "apis.json" or "schemas.json" or "environments.json" or
            "plans.json" or "generations.json" or "suites.json" or "reports/runs.json" or
            "reports/executions.json" or "reports/suite-runs.json" or "reports/latest.json") && !IsAttachment(parts[1])))
            throw new InvalidDataException("工作区文件路径无效。");
        var folder = Path.Combine(Settings.ProjectDataRoot, parts[0]);
        if (create) Directory.CreateDirectory(folder);
        RejectLink(folder);
        var path = Path.Combine(folder, parts[1]);
        if (parts[1].Contains('/'))
        {
            var parent = Path.GetDirectoryName(path)!;
            if (create) Directory.CreateDirectory(parent);
            RejectLink(parent);
        }
        if (File.Exists(path)) RejectLink(path);
        return path;
    }

    private async Task CommitFilesAsync(Dictionary<string, byte[]?> changes, byte[] index, CancellationToken ct)
    {
        var pending = new Pending(Guid.NewGuid(), Hash(index), new());
        var suffix = "." + pending.Id.ToString("N");
        var staged = new List<string>();
        try
        {
            // 所有改动先写临时文件。只覆盖上次读取后未被外部修改的工作台文件。
            foreach (var (key, content) in changes)
            {
                var path = DataPath(key, create: true);
                var oldHash = File.Exists(path) ? Hash(await File.ReadAllBytesAsync(path, ct)) : null;
                if (fileHashes.GetValueOrDefault(key) != oldHash)
                    throw new IOException($"项目文件已被外部修改，请重新加载工作台：{key}");
                pending.Edits.Add(new Edit(key, oldHash is not null, content is null ? null : Hash(content)));
                if (content is not null) await Stage(path + suffix + ".new", content);
            }
            await Stage(Journal + suffix, JsonSerializer.SerializeToUtf8Bytes(pending));
            File.Move(Journal + suffix, Journal);
            foreach (var edit in pending.Edits)
            {
                ct.ThrowIfCancellationRequested();
                var path = DataPath(edit.Key);
                var previous = path + suffix + ".old";
                if (edit.NewHash is null) File.Move(path, previous);
                else if (edit.Existed) File.Replace(path + suffix + ".new", path, previous);
                else File.Move(path + suffix + ".new", path);
            }
            await CommitIndexAsync(index, ct);
        }
        catch
        {
            if (File.Exists(Journal)) RecoverPending();
            throw;
        }
        finally
        {
            foreach (var path in staged) TryDelete(path);
        }
        // 索引已经提交，清理失败时由下次打开工作台继续清理。
        try { RecoverPending(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        async Task Stage(string path, byte[] bytes)
        {
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true);
            staged.Add(path);
            await file.WriteAsync(bytes, ct);
        }
    }

    private void RecoverPending()
    {
        if (!File.Exists(Journal)) return;
        var pending = JsonSerializer.Deserialize<Pending>(File.ReadAllBytes(Journal))
            ?? throw new InvalidDataException("工作区写入日志损坏。");
        var committed = File.Exists(statePath) && Hash(File.ReadAllBytes(statePath)) == pending.IndexHash;
        foreach (var edit in pending.Edits)
        {
            var path = DataPath(edit.Key);
            var prefix = path + "." + pending.Id.ToString("N");
            var previous = prefix + ".old";
            if (committed) File.Delete(previous);
            else if (edit.Existed)
            {
                if (File.Exists(previous)) File.Move(previous, path, overwrite: true);
            }
            else if (!File.Exists(prefix + ".new") && File.Exists(path) && Hash(File.ReadAllBytes(path)) == edit.NewHash)
                File.Delete(path);
            File.Delete(prefix + ".new");
        }
        File.Delete(Journal);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
