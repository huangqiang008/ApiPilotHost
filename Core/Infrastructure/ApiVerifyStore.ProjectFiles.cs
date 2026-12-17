using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyStore
{
    // 旧版合并文件和两种分项目索引仅供首次迁移读取。
    private const string IndexHeader = "ApiVerify.Index.3\n";
    private const string SourceIndexHeader = "ApiVerify.Index.2\n";
    private sealed record DiskIndex(ApiVerifyState State, Dictionary<string, Guid> Files,
        Dictionary<string, string>? Folders = null);
    private static string ProjectFolder(string name)
    {
        var folder = Regex.Replace(name, @"[<>:""/\\|?*\x00-\x1f]", "_").Trim().TrimEnd(' ', '.');
        if (folder.Length > 100)
            folder = folder[..(char.IsHighSurrogate(folder[99]) ? 99 : 100)].TrimEnd(' ', '.');
        if (folder.Length == 0) return "项目";
        if (folder.Equals("workspace.json", StringComparison.OrdinalIgnoreCase) ||
            folder.Equals("workspace.json.lock", StringComparison.OrdinalIgnoreCase) ||
            folder.Equals(".pending.json", StringComparison.OrdinalIgnoreCase)) return "_" + folder;
        if (Regex.IsMatch(folder, @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return "_" + folder;
        return folder;
    }

    // 仅用于读取之前随业务源码存放的第二版项目文件。
    private static string? LegacySourceDirectory(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        var path = Path.GetFullPath(source);
        var root = !Directory.Exists(path) && (File.Exists(path) ||
            path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) ? Path.GetDirectoryName(path)! : path;
        return Path.Combine(root, ".apiverify");
    }

    private static string ProjectPath(string directory, Guid version) =>
        Path.Combine(directory, $"workspace.{version:N}.protected");

    private IDataProtector ProjectProtector(string id, Guid version) =>
        protector.CreateProtector("Project").CreateProtector(id).CreateProtector(version.ToString("N"));

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private async Task<ApiVerifyState> ReadLegacyAsync(string legacyPath, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(legacyPath, ct);
        var text = Encoding.UTF8.GetString(bytes);

        var fromSource = text.StartsWith(SourceIndexHeader, StringComparison.Ordinal);
        if (!fromSource && !text.StartsWith(IndexHeader, StringComparison.Ordinal))
        {
            var legacy = JsonSerializer.Deserialize<ApiVerifyState>(protector.Unprotect(text), JsonOptions)
                ?? throw new InvalidDataException("本地 API 工作区数据格式无效。");
            MigrateProjects(legacy);

            return legacy;
        }

        var header = fromSource ? SourceIndexHeader : IndexHeader;
        var index = JsonSerializer.Deserialize<DiskIndex>(protector.Unprotect(text[header.Length..]), JsonOptions)
            ?? throw new InvalidDataException("工作区索引无效。");
        var loaded = new HashSet<string>();
        foreach (var project in index.State.Projects)
        {
            string directory;
            if (fromSource)
            {
                var legacyDirectory = LegacySourceDirectory(project.SourcePath);
                if (legacyDirectory is null) continue; // 旧版未绑定项目完整保存在索引里。
                directory = legacyDirectory;
            }
            else
            {
                if (index.Folders is null || !index.Folders.TryGetValue(project.Id, out var folder) ||
                    !ValidFolder(folder))
                    throw new InvalidDataException($"项目 {project.Name} 的数据目录无效。");
                directory = Path.Combine(Settings.ProjectDataRoot, folder);
                RejectLink(Settings.ProjectDataRoot);
                RejectLink(directory);
            }
            if (!index.Files.TryGetValue(project.Id, out var version))
                throw new InvalidDataException($"缺少项目 {project.Name} 的工作区索引。");
            var path = ProjectPath(directory, version);
            try
            {
                var payload = ProjectProtector(project.Id, version).Unprotect(await File.ReadAllBytesAsync(path, ct));
                var workspace = JsonSerializer.Deserialize<ApiVerifyWorkspace>(payload, JsonOptions);
                if (workspace is null || workspace.ProjectId != project.Id)
                    throw new InvalidDataException("工作区项目标识不匹配。");
                project.Workspace = workspace;
                if (!loaded.Add(project.Id)) throw new InvalidDataException("重复项目标识。");
            }
            catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException or JsonException)
            {
                throw new InvalidDataException($"无法打开项目 {project.Name} 的数据文件 {path}，请检查数据目录和本机密钥。", ex);
            }
        }
        if (loaded.Count != index.Files.Count) throw new InvalidDataException("工作区索引与项目数量不符。");
        MigrateProjects(index.State);
        return index.State;
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"工作区路径不能是重定向链接：{path}");
    }
}
