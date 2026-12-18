using System.Diagnostics;
using System.Text.Json;

namespace TestPilot.Api.Services.ApiCatalog;

/// <summary>发现 Web 项目，构建目标程序集并调用独立的 OpenAPI 导出工具。</summary>
internal static class TestPilotProjectScanner
{
    internal static IEnumerable<string> SourceFiles(string directory, string pattern)
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.TryPop(out var current))
        {
            foreach (var file in Directory.EnumerateFiles(current, pattern)) yield return file;
            foreach (var child in new DirectoryInfo(current).EnumerateDirectories())
                if (child.Name is not ("bin" or "obj" or ".git" or "node_modules") && !child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    pending.Push(child.FullName);
        }
    }

    /// <summary>将输入目录或项目文件解析为待扫描的 Web 项目。目录下可能有多个项目，预览时逐个处理。</summary>
    internal static List<string> FindWebProjects(string sourcePath)
    {
        var fullPath = Path.GetFullPath(sourcePath);
        var files = System.IO.File.Exists(fullPath) && fullPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            ? new[] { fullPath }
            : Directory.Exists(fullPath) ? SourceFiles(fullPath, "*.csproj")
                .ToArray() : throw new InvalidOperationException("源码目录或项目文件不存在：" + fullPath);
        var projects = files.Where(path =>
        {
            var root = System.Xml.Linq.XDocument.Load(path).Root;
            return root?.Attribute("Sdk")?.Value.Split(';').Any(sdk => sdk.Trim().StartsWith("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase)) == true
                || root?.Elements().Any(e => e.Name.LocalName == "Sdk" && ((string?)e.Attribute("Name"))?.StartsWith("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase) == true) == true;
        }).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
        if (projects.Count == 0) throw new InvalidOperationException("未找到 Microsoft.NET.Sdk.Web 项目：" + fullPath + "。可提供具体 Web 项目路径或导入 OpenAPI 文档。");
        return projects;
    }

    /// <summary>先构建目标项目，再由独立进程导出 OpenAPI。构建会运行目标项目的自定义构建步骤。</summary>
    internal static async Task<JsonDocument> ScanSourceAsync(string sourcePath, string targetProject, CancellationToken cancellationToken)
    {
        var exporterDll = Path.Combine(AppContext.BaseDirectory, "tools", "TestPilot.Export", "TestPilot.Export.dll");
        if (!File.Exists(exporterDll))
        {
            var exporter = FindExporterProject();
            if (!File.Exists(exporter)) throw new InvalidOperationException("找不到工作台项目扫描器：" + exporter);
            exporterDll = await PrepareExporterAsync(exporter, cancellationToken);
        }
        var directory = Path.GetDirectoryName(targetProject)!;
        await RunDotnetAsync(directory, "源码项目构建", cancellationToken, "build", targetProject, "--no-restore", "-v:quiet");
        // 每次导出独立文档。扫描器可以同时输出诊断日志，工作台只从临时文件读取 OpenAPI，避免把日志解析为 JSON。
        var output = Path.Combine(Path.GetTempPath(), "testpilot-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await RunDotnetAsync(directory, "项目扫描", cancellationToken, exporterDll, output, directory, targetProject);
            await using var stream = System.IO.File.OpenRead(output);
            return await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 64 }, cancellationToken);
        }
        finally { if (System.IO.File.Exists(output)) System.IO.File.Delete(output); }
    }

    private static readonly SemaphoreSlim ExportBuild = new(1, 1);
    private static (string? Project, string? Path, string? Version) exporterBuild;

    private static async Task<string> PrepareExporterAsync(string project, CancellationToken ct)
    {
        await ExportBuild.WaitAsync(ct);
        try
        {
            var directory = Path.GetDirectoryName(project)!;
            var inputs = Directory.EnumerateFiles(directory, "*.cs").Append(project)
                .Append(Path.GetFullPath("../../TestPilot.Api/Services/ApiCatalog/TestPilotDescriptionText.cs", directory));
            var version = string.Join("|", inputs.Order().Select(f => f + File.GetLastWriteTimeUtc(f).Ticks));
            if (exporterBuild.Project == project && exporterBuild.Version == version && File.Exists(exporterBuild.Path))
                return exporterBuild.Path;
            // 运行中的导出进程可能锁定 DLL。独立构建目录允许开发者同时构建解决方案。
            var output = await RunDotnetAsync(directory, "导出工具构建", ct, "build", project,
                "--artifacts-path", Path.Combine(directory, "artifacts", "scanner"), "-v:q", "-target:Build", "-getProperty:TargetPath");
            var dll = output.Split('\n', StringSplitOptions.TrimEntries).LastOrDefault(File.Exists)
                ?? throw new InvalidOperationException("找不到导出工具的构建产物。" + output);
            exporterBuild = (project, dll, version);
            return dll;
        }
        finally { ExportBuild.Release(); }
    }

    private static async Task<string> RunDotnetAsync(string directory, string action, CancellationToken ct, params string[] arguments)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = directory, UseShellExecute = false,
            RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动" + action);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync();
            await Task.WhenAll(stdout, stderr);
            throw;
        }
        var output = await stdout;
        var error = await stderr;
        if (process.ExitCode != 0) throw new InvalidOperationException(action + "失败：" + output + " " + error);
        return output;
    }

    private static string FindExporterProject()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "tools", "TestPilot.Export", "TestPilot.Export.csproj");
            if (File.Exists(candidate)) return candidate;
        }
        throw new InvalidOperationException("未找到 TestPilot.Export，请检查工作台安装目录。");
    }
}
