using System.Text;
using System.Text.Json;

namespace TestPilot.Api.Services.Plans.Generation;

/// <summary>读取测例；没有测例时为计划提供相关源码证据。</summary>
internal static partial class TestPilotPlanContext
{
    internal const string DefaultGoal = "基于当前项目代码分析主要业务及关键风险，按适用的大分类生成完整的HTTP接口冒烟集成测试计划；缺失参数留待用户填写，不能删除必要业务步骤，不能用缺参负例替代成功链路。";

    private const int MaxCaseBytes = 100_000;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".md", ".json", ".csv", ".tsv", ".feature", ".cs", ".http" };

    internal sealed record Document(string Path, string Text);
    internal sealed record Context(string Basis, IReadOnlyList<Document> TestCases,
        IReadOnlyList<TestPilotDescriptionService.SourceExcerpt> Sources, string Summary);

    /// <summary>根据测例和接口定义收集计划设计资料。返回依据类型、测例原文、相关源码片段以及读取范围说明。</summary>
    internal static Context Read(TestPilotGenerateRequest request, string? sourcePath,
        IReadOnlyList<TestPilotOperation> apis, JsonElement schemas, bool includeSourceWithCases = false)
    {
        var cases = new List<Document>();
        var bytes = 0;
        void Add(string path, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("测例内容为空：" + path);
            bytes += Encoding.UTF8.GetByteCount(text);
            if (bytes > MaxCaseBytes) throw new ArgumentException("测例总内容超过 100 KB，请指定相关测例文件或拆分生成。");
            cases.Add(new Document(path, text));
        }
        if (!string.IsNullOrWhiteSpace(request.TestCases)) Add("用户提供的测例文本", request.TestCases);
        var files = request.TestCaseFiles ?? throw new ArgumentException("testCaseFiles 不能为 null。");
        if (ProjectSource.IsClient(sourcePath))
        {
            if (files.Count > 0) throw new ArgumentException("请由智能体在本地读取测例文件，将内容通过 test_cases 提交。");
            return new Context(cases.Count > 0 ? "testCases" : "client", cases, [],
                "由智能体在本地读取 sourcePath，结合接口定义和用户需求设计计划。平台未读取源码。优先保留测例预期，无法核实的内容列为缺口。");
        }
        var directory = string.IsNullOrWhiteSpace(sourcePath) ? null : File.Exists(sourcePath) ? Path.GetDirectoryName(sourcePath)! : sourcePath;
        // 显式提供测例时不再自动发现其他文件。当前 MCP 入口指定 PreferSourceCode，未提交测例时走源码检索。
        var explicitCases = cases.Count > 0 || files.Count > 0;
        if (files.Count > 30) throw new ArgumentException("一次最多读取 30 个测例文件。");
        var paths = new List<string>();
        foreach (var file in files)
        {
            if (string.IsNullOrWhiteSpace(file)) throw new ArgumentException("测例文件路径不能为空。");
            if (!Path.IsPathRooted(file) && directory is null) throw new ArgumentException("相对测例路径需要先绑定源码项目。");
            paths.Add(Path.GetFullPath(Path.IsPathRooted(file) ? file : Path.Combine(directory!, file)));
        }
        if (!explicitCases && !request.PreferSourceCode && directory is not null)
        {
            paths.AddRange(EnumerateFiles(directory).Where(IsTestCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Take(31));
            if (paths.Count > 30) throw new ArgumentException("自动发现超过 30 个测例文件，请通过 testCaseFiles 指定相关测例。");
        }
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Extensions.Contains(Path.GetExtension(path))) throw new ArgumentException("暂不支持该测例格式，请转换为文本、Markdown、JSON、CSV、TSV、Feature、HTTP 或 C# 文件：" + path);
            if (!File.Exists(path)) throw new FileNotFoundException("测例文件不存在。", path);
            if (new FileInfo(path).Length > MaxCaseBytes) throw new ArgumentException("测例文件超过 100 KB，请拆分：" + path);
            var text = File.ReadAllText(path, new UTF8Encoding(false, true));
            if (text.Contains('\0')) throw new ArgumentException("测例文件包含二进制内容：" + path);
            Add(path, text);
        }
        if (cases.Count > 0 && (!includeSourceWithCases || directory is null))
            return new Context("testCases", cases, Array.Empty<TestPilotDescriptionService.SourceExcerpt>(),
                "生成依据：" + (explicitCases ? "用户提供的测例" : "项目自动发现的测例") + "（" + string.Join("、", cases.Select(c => c.Path)) + "）。");
        if (directory is null) throw new InvalidOperationException("未提供测例且当前项目未绑定源码，请提供测例或先扫描源码项目。");

        // 路由、操作名和模型名作为主要检索词参与排序，属性名等普通词仅用于补充候选源码。
        var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var primary = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>();
        void Schema(JsonElement node, int depth = 0)
        {
            if (depth > 32) return;
            if (node.ValueKind == JsonValueKind.Array) { foreach (var child in node.EnumerateArray()) Schema(child, depth + 1); return; }
            if (node.ValueKind != JsonValueKind.Object) return;
            if (node.TryGetProperty("$ref", out var reference) && reference.ValueKind == JsonValueKind.String &&
                reference.GetString()!.StartsWith("#/components/schemas/", StringComparison.Ordinal))
            {
                var name = reference.GetString()!["#/components/schemas/".Length..].Replace("~1", "/").Replace("~0", "~");
                terms.Add(name); primary.Add(name);
                if (seen.Add(name) && schemas.ValueKind == JsonValueKind.Object && schemas.TryGetProperty(name, out var model)) Schema(model, depth + 1);
            }
            if (node.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
                foreach (var prop in properties.EnumerateObject()) terms.Add(prop.Name);
            foreach (var prop in node.EnumerateObject()) Schema(prop.Value, depth + 1);
        }
        foreach (var api in apis)
        {
            var action = api.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
            terms.Add(action); primary.Add(action);
            foreach (var segment in api.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(s => !s.Contains('{') && s.Length >= 3 && !s.Equals("api", StringComparison.OrdinalIgnoreCase)))
            { terms.Add(segment); primary.Add(segment); }
            if (!string.IsNullOrWhiteSpace(api.OperationId)) { terms.Add(api.OperationId); primary.Add(api.OperationId); }
            foreach (var parameter in api.Parameters) terms.Add(parameter.Name);
            if (api.RequestSchema is { } schema) Schema(schema);
            Schema(api.Responses);
        }
        terms.RemoveWhere(t => t.Length < 3); primary.RemoveWhere(t => t.Length < 3);
        List<TestPilotDescriptionService.SourceExcerpt> sources;
        try { sources = TestPilotDescriptionService.ReadSources(sourcePath!, terms, primary, includeBusinessFlow: true); }
        // 已有测例仍能提供业务预期。附加源码读取失败时保留测例并明确记录缺失的证据。
        catch (Exception ex) when (cases.Count > 0 && includeSourceWithCases && ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Xml.XmlException)
        {
            return new Context("testCases", cases, Array.Empty<TestPilotDescriptionService.SourceExcerpt>(),
                "生成依据：用户提供的测例。相关源码读取失败：" + ex.Message + "；无法核实的接口编排需保留缺口，不能声称已分析实现。");
        }
        if (sources.Count == 0 && cases.Count == 0) throw new InvalidOperationException("未发现测例，也没有找到所选接口的相关源码，无法按代码生成计划。");
        if (cases.Count > 0) return new Context("testCases", cases, sources,
            "生成依据：用户提供的测例优先，附带相关源码用于接口编排；源码不能替换测例预期。源码为有限静态检索，不代表完整代码覆盖。");
        return new Context("sourceCode", cases, sources,
            "生成依据：源码优先，使用接口文档及控制器/业务相关源码片段（" + string.Join("、", sources.Select(s => s.Path)) + "）。源码为有限静态检索，可能截断或遗漏，覆盖清单须列出证据不足的场景，不代表完整代码覆盖。");
    }

    private static IEnumerable<string> EnumerateFiles(string directory)
    {
        foreach (var path in Directory.EnumerateFiles(directory)) yield return path;
        foreach (var child in Directory.EnumerateDirectories(directory))
        {
            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0 ||
                new[] { "bin", "obj", ".git", ".vs", "node_modules", "packages", "test-output" }.Contains(Path.GetFileName(child), StringComparer.OrdinalIgnoreCase)) continue;
            foreach (var path in EnumerateFiles(child)) yield return path;
        }
    }

    private static bool IsTestCase(string path)
    {
        if (!Extensions.Contains(Path.GetExtension(path)) &&
            !new[] { ".xlsx", ".xls", ".docx", ".doc", ".pdf" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) return false;
        var name = Path.GetFileNameWithoutExtension(path);
        var testName = name.Contains("测例", StringComparison.Ordinal) || name.Contains("测试用例", StringComparison.Ordinal) ||
            name.Contains("testcase", StringComparison.OrdinalIgnoreCase) || name.EndsWith("Tests", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("Test", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".test", StringComparison.OrdinalIgnoreCase);
        var testFolder = Path.GetDirectoryName(path)!.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(p => new[] { "tests", "testcases", "测例", "测试用例" }.Contains(p, StringComparer.OrdinalIgnoreCase));
        return testName || testFolder || Path.GetExtension(path).Equals(".feature", StringComparison.OrdinalIgnoreCase);
    }
}
