using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TestPilot.Api.Services.Results;

// 仅分析项目绑定目录。历史版本从 Git 对象读取，不切换分支或执行构建脚本。
internal static class GitImpact
{
    private static BusinessException Invalid(string message) => new(FailureKind.Invalid, message);
    private sealed record TypeInfo(string File, string Name, string[] References, string[] Methods, string[] Bases);
    internal static async Task<object> ReadAsync(TestPilotProject project, RegressionRequest q, CancellationToken ct, TestPilotStore? store = null)
    {
        if (ProjectSource.IsClient(project.SourcePath)) throw Invalid("源码位于智能体本机，请由智能体在本地分析 Git 变更，并结合接口和计划清单评估影响。");
        var root = File.Exists(project.SourcePath) ? Path.GetDirectoryName(project.SourcePath) : project.SourcePath;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) throw Invalid("项目尚未绑定可用的本机源码。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        async Task<byte[]> Git(params string[] args)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = root,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            info.ArgumentList.Add("--no-optional-locks");
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw Invalid("无法启动 Git。");
            try
            {
                var error = process.StandardError.ReadToEndAsync(token);
                using var output = new MemoryStream();
                var buffer = new byte[65536];
                int read;
                while ((read = await process.StandardOutput.BaseStream.ReadAsync(buffer, token)) != 0)
                {
                    if (output.Length + read > 64 * 1024 * 1024) throw Invalid("Git 结果过大，请缩小项目范围。");
                    output.Write(buffer, 0, read);
                }
                await process.WaitForExitAsync(token);
                await error;
                if (process.ExitCode != 0) throw Invalid("Git 读取失败，请检查源码仓库、提交或分支名称。");
                return output.ToArray();
            }
            finally { if (!process.HasExited) process.Kill(true); }
        }
        async Task<string> Text(params string[] args) => Encoding.UTF8.GetString(await Git(args)).TrimEnd('\r', '\n');
        async Task<string> Resolve(string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 160 || !Regex.IsMatch(name, @"\A[\p{L}\p{N}_][\p{L}\p{N}_./-]*\z"))
                throw Invalid("请使用本地分支、标签或提交哈希。");
            return await Text("rev-parse", "--verify", "--end-of-options", name + "^{commit}");
        }
        try
        {
            var mode = q.Mode ?? "worktree";
            if (mode is not ("worktree" or "commit" or "range")) throw Invalid("Git 比较模式无效。");
            var head = await Resolve(mode == "worktree" ? "HEAD" : q.To);
            string? from = mode switch
            {
                "range" => await Resolve(q.From),
                "commit" => (await Text("rev-list", "--parents", "-n", "1", head)).Split(' ').ElementAtOrDefault(1),
                _ => head
            };
            string[] diff = mode == "worktree" ? ["diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--relative", "--name-only", "-z", head, "--", "."] :
                from == null ? ["ls-tree", "-r", "--name-only", "-z", head, "--", "."] :
                ["diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--relative", "--name-only", "-z", from, head, "--", "."];
            var changed = (await Text(diff)).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            if (mode == "worktree")
                changed.UnionWith((await Text("ls-files", "--others", "--exclude-standard", "-z", "--", ".")).Split('\0', StringSplitOptions.RemoveEmptyEntries));
            if (changed.Count > 3000) throw Invalid("变更超过 3000 个文件，请缩小范围。");
            var types = new List<TypeInfo>();
            var notes = new List<string>();
            long bytes = 0;
            void Parse(string path, Stream stream)
            {
                token.ThrowIfCancellationRequested();
                using var reader = new StreamReader(stream);
                var source = reader.ReadToEnd();
                bytes += source.Length;
                if (bytes > 60_000_000) throw Invalid("源码范围过大，请缩小项目。");
                var tree = CSharpSyntaxTree.ParseText(source, cancellationToken: token);
                foreach (var type in tree.GetRoot(token).DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
                    types.Add(new(path, type.Identifier.ValueText,
                        type.DescendantNodes().OfType<SimpleNameSyntax>().Select(n => n.Identifier.ValueText).Distinct().ToArray(),
                        type.DescendantNodes().OfType<MethodDeclarationSyntax>().Select(n => n.Identifier.ValueText).Distinct().ToArray(),
                        type.BaseList?.Types.SelectMany(b => b.Type.DescendantNodesAndSelf().OfType<SimpleNameSyntax>()).Select(n => n.Identifier.ValueText).ToArray() ?? []));
            }
            if (mode == "worktree")
            {
                var files = (await Text("ls-files", "--cached", "--others", "--exclude-standard", "-z", "--", "*.cs")).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
                foreach (var file in TestPilotProjectScanner.SourceFiles(root, "*.cs"))
                {
                    string path = Path.GetRelativePath(root, file).Replace('\\', '/');
                    if (!files.Contains(path)) continue;
                    var info = new FileInfo(file);
                    if (info.Length > 2_000_000 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    { notes.Add("跳过大文件或链接 " + path); continue; }
                    using var stream = File.OpenRead(file);
                    Parse(path, stream);
                }
            }
            else
            {
                using var zip = new ZipArchive(new MemoryStream(await Git("archive", "--format=zip", head, "--", "*.cs")), ZipArchiveMode.Read);
                foreach (var file in zip.Entries.Where(e => e.FullName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
                {
                    if (file.Length > 2_000_000) { notes.Add("跳过大文件 " + file.FullName); continue; }
                    using var stream = file.Open();
                    Parse(file.FullName, stream);
                }
            }
            var affected = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var t in types.Where(t => changed.Contains(t.File))) affected[t.Name] = t.File + " → " + t.Name;
            var unresolved = changed.Where(f => !types.Any(t => t.File == f)).ToArray();
            foreach (var file in unresolved.Where(f => f.EndsWith(".cs")))
                affected.TryAdd(Path.GetFileNameWithoutExtension(file), file + "（文件名推断）");
            var callers = types.SelectMany(t => t.References.Select(r => (r, t.Name))).ToLookup(x => x.r, x => x.Name);
            // 实现类型发生变化时，同时跟踪以接口类型注入的调用方。
            var interfaces = types.Select(t => t.Name).ToHashSet();
            var contracts = types.SelectMany(t => t.Bases.Where(interfaces.Contains).Select(i => (t.Name, i)))
                .ToLookup(x => x.Name, x => x.i);
            var queue = new Queue<string>(affected.Keys);
            while (queue.TryDequeue(out var name))
                foreach (var caller in callers[name].Concat(contracts[name]))
                    if (affected.TryAdd(caller, affected[name] + " → " + caller)) queue.Enqueue(caller);
            var w = project.Workspace;
            var coverage = new List<object>();
            if (store != null && changed.Count > 0)
            {
                var history = await store.ReadResultsAsync(token, project.Id);
                var batch = history.SuiteRuns.FirstOrDefault(b => b.Coverage is { Status: "complete", DetailState: "ready" });
                if (batch != null)
                {
                    try
                    {
                        var details = await store.ReadCoverageAsync(batch.Id, token, project.Id);
                        if (details != null)
                        {
                            var byFile = details.Lines.GroupBy(l => l.File).ToDictionary(g => Path.GetRelativePath(root, g.Key).Replace('\\', '/'), g => g);
                            foreach (var file in changed)
                            {
                                if (!byFile.TryGetValue(file, out var group)) continue;
                                var points = group.SelectMany(l => l.Branches).GroupBy(p => p.Id).ToArray();
                                coverage.Add(new
                                {
                                    file,
                                    batchId = batch.Id,
                                    batch.Coverage.Build?.SourceRevision,
                                    hit = points.Count(g => g.Any(p => p.Hits > 0)),
                                    total = points.Length
                                });
                            }
                        }
                    }
                    catch (Exception ex) when (ex is BusinessException or IOException or ArgumentException)
                    { notes.Add("历史采集详情不可用。"); }
                }
            }
            var matched = new Dictionary<string, string>();
            foreach (var api in w.Apis.Concat(w.Plans.SelectMany(p => p.Steps).Select(s => s.ApiSnapshot).OfType<TestPilotOperation>()).DistinctBy(a => a.Id))
            {
                var controller = affected.Keys.FirstOrDefault(k => k.EndsWith("Controller") &&
                    (api.Group.Equals(k[..^10], StringComparison.OrdinalIgnoreCase) ||
                     api.Path.Split('/').Contains(k[..^10], StringComparer.OrdinalIgnoreCase) ||
                     api.Tags.Contains(k[..^10], StringComparer.OrdinalIgnoreCase)));
                if (controller != null) matched[api.Id] = affected[controller];
            }
            var recommended = w.Plans.Where(p => p.Steps.Any(s => matched.ContainsKey(s.ApiId))).Select(p => new
            {
                p.Id,
                p.Name,
                apis = p.Steps.Select(s => s.ApiId).Distinct().Where(matched.ContainsKey),
                errors = TestPilotRunner.ValidateForExecution(p, w)
            }).ToList();
            var covered = recommended.SelectMany(p => p.apis).ToHashSet();
            notes.Add("按绑定目录中的 C# 类型引用反向追踪到控制器，推荐整个控制器。方法为受影响类型的候选方法。动态调用、依赖注入、同名类型、配置和跨目录引用可能漏报或多报。");
            if (unresolved.Length > 0 || changed.Count > 0 && matched.Count == 0) notes.Add("存在未映射变更，建议补充人工复核或全量回归。");
            return new
            {
                mode,
                from,
                to = head,
                coverage,
                files = changed.Order().ToList(),
                unresolved,
                notes,
                methods = types.Where(t => affected.ContainsKey(t.Name)).SelectMany(t => t.Methods.Select(m => t.Name + "." + m)).Distinct().Take(500),
                apis = matched.Select(m => new { id = m.Key, reason = m.Value, covered = covered.Contains(m.Key) }),
                plans = recommended
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Invalid("Git 分析超时，请缩小范围。"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidDataException)
        { throw Invalid("无法读取源码或 Git 对象，请核对本机 Git、目录权限和项目绑定。"); }
    }
}
