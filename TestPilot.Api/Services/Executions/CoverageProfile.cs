using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace TestPilot.Api.Services.Executions;

// 仅由宿主机管理员配置。网页只能选择当前项目已核准的配置。
internal sealed record CoverageProfile(string ProjectId, string EnvironmentId, string BaseUrl, string Directory,
    string Entry, string[] Modules, string Tool, string SourceRoot, string SourceRevision, string DataBaseline,
    string ReadyPath, string StopPath, bool IsolatedDatabase, bool IsolatedStorage, bool BackgroundJobsDisabled,
    bool ExternalServicesIsolated)
{
    public static CoverageProfile? Load(string projectId)
    {
        var path = Environment.GetEnvironmentVariable("TESTPILOT_COVERAGE_PROFILE");
        if (string.IsNullOrWhiteSpace(path)) return null;
        var profile = JsonSerializer.Deserialize<CoverageProfile>(File.ReadAllText(path), ContractJson.Options);
        return profile?.ProjectId == projectId ? profile : null;
    }

    public CoverageBuild Inspect()
    {
        if (!IsolatedDatabase || !IsolatedStorage || !BackgroundJobsDisabled || !ExternalServicesIsolated)
            throw new InvalidOperationException("未确认数据库、存储、后台任务及外部服务隔离。");
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var origin) || origin.Host != "127.0.0.1" ||
            origin.Scheme != "http" || origin.IsDefaultPort || origin.GetLeftPart(UriPartial.Authority) != BaseUrl ||
            new[] { ReadyPath, StopPath }.Any(p => string.IsNullOrWhiteSpace(p) || !p.StartsWith('/') ||
                new Uri(origin, p).GetLeftPart(UriPartial.Authority) != BaseUrl))
            throw new InvalidOperationException("必须指定独占的本机 HTTP 端口、探活和正常退出路径。");
        if (new[] { Directory, SourceRoot, Tool }.Any(p => string.IsNullOrWhiteSpace(p) || !Path.IsPathFullyQualified(p)) ||
            !File.Exists(Tool) || !System.IO.Directory.Exists(SourceRoot) || !System.IO.Directory.Exists(Directory) ||
            string.IsNullOrWhiteSpace(DataBaseline) || string.IsNullOrWhiteSpace(SourceRevision) ||
            Modules is not { Length: > 0 } || Modules.Append(Entry).Any(m => string.IsNullOrEmpty(m) ||
            !System.Text.RegularExpressions.Regex.IsMatch(m, @"^[A-Za-z0-9_.-]+\.dll$") ||
            m.StartsWith("TestPilot.", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("请核对目标程序集、源码、基线及工具的本机路径。");
        var root = Path.GetFullPath(Directory);
        if (!Path.GetRelativePath(root, Path.GetTempPath()).StartsWith("..") &&
            !Path.IsPathRooted(Path.GetRelativePath(root, Path.GetTempPath())))
            throw new InvalidOperationException("运行产物目录不能包含系统临时目录。");
        var hashes = new Dictionary<string,string>();
        foreach (var dll in Modules.Append(Entry).Distinct())
        {
            var path = Path.Combine(Directory, dll);
            hashes[dll] = Hash(path);
            if (!Modules.Contains(dll)) continue;
            hashes[Path.ChangeExtension(dll, ".pdb")] = Hash(Path.ChangeExtension(path, ".pdb"));
            _ = CoverageReader.Documents(path);
        }
        var rules = string.Join(",", Modules.Distinct().Order().Select(m => $"[{Path.GetFileNameWithoutExtension(m)}]*"));
        var version = FileVersionInfo.GetVersionInfo(Tool).ProductVersion;
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Profile = this, hashes, tool = Hash(Tool) })));
        return new(BaseUrl, SourceRevision, DataBaseline, "Coverlet " + version, rules, hashes, fingerprint);
    }

    internal static string Hash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }
}
