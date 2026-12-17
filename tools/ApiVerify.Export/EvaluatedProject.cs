using System.Diagnostics;
using System.Text.Json;

/// <summary>读取构建使用的输出路径和编译项，支持自定义程序集名、链接源码及排除规则。</summary>
internal sealed record EvaluatedProject(string AssemblyPath, string Framework, string[] Files, string[] References)
{
    internal static EvaluatedProject Read(string project, string? preferred = null)
    {
        var directory = Path.GetDirectoryName(project)!;
        JsonElement Evaluate(string? framework)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var argument in new[] { "msbuild", project, "-nologo", "-verbosity:quiet",
                "-getProperty:TargetPath,TargetFramework,TargetFrameworks,GeneratedGlobalUsingsFile",
                "-getItem:Compile,ProjectReference" }) start.ArgumentList.Add(argument);
            if (framework is not null) start.ArgumentList.Add("-property:TargetFramework=" + framework);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("无法查询项目构建属性。");
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException($"无法读取 {project} 的构建属性。{error.GetAwaiter().GetResult()} {output}");
            return JsonSerializer.Deserialize<JsonElement>(output);
        }
        var result = Evaluate(null);
        string Property(string key) => result.GetProperty("Properties").GetProperty(key).GetString() ?? "";
        if (string.IsNullOrWhiteSpace(Property("TargetFramework")))
        {
            var frameworks = Property("TargetFrameworks").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var selected = frameworks.FirstOrDefault(f => f == preferred) ?? frameworks.FirstOrDefault(f => f == "net" + Environment.Version.Major + ".0")
                ?? frameworks.FirstOrDefault() ?? throw new InvalidOperationException("找不到目标框架：" + project);
            result = Evaluate(selected);
        }
        var path = Property("TargetPath");
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("未能确定 TargetPath：" + project);
        IEnumerable<string> Items(string key) => result.GetProperty("Items").GetProperty(key).EnumerateArray()
            .Select(item => item.GetProperty("FullPath").GetString()!).Where(File.Exists);
        var files = Items("Compile").ToList();
        var globalUsings = Property("GeneratedGlobalUsingsFile");
        if (globalUsings.Length > 0 && File.Exists(Path.GetFullPath(globalUsings, directory)))
            files.Add(Path.GetFullPath(globalUsings, directory));
        return new(Path.GetFullPath(path, directory), Property("TargetFramework"), files.ToArray(), Items("ProjectReference").ToArray());
    }
}
