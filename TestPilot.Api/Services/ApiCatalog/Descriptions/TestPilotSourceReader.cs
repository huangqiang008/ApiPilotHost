using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TestPilot.Api.Services.ApiCatalog.Descriptions;

public sealed partial class TestPilotDescriptionService
{
    /// <summary>遍历绑定项目和引用项目，按主要检索词命中数排序，截取预算内的源码片段。</summary>
    /// <remarks>用于计划设计时扩大上下文并加入相关方法名。名称匹配只能提供线索，无法证明方法在某次请求中实际执行。</remarks>
    internal static List<SourceExcerpt> ReadSources(string sourcePath, HashSet<string> terms, HashSet<string> primaryTerms, bool includeBusinessFlow = false)
    {
        var candidates = TestPilotProjectScanner.FindWebProjects(sourcePath);
        if (candidates.Count != 1) throw new InvalidOperationException("无法唯一确定绑定的 Web 项目，请重新扫描具体 Web 项目。");
        var start = candidates[0];
        var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string path)
        {
            path = Path.GetFullPath(path);
            if (!File.Exists(path) || !projects.Add(path)) return;
            foreach (var reference in XDocument.Load(path).Descendants().Where(e => e.Name.LocalName == "ProjectReference"))
                if ((string?)reference.Attribute("Include") is { } include) Visit(Path.Combine(Path.GetDirectoryName(path)!, include));
        }
        Visit(start);
        var excerpts = new List<(SourceExcerpt Source, int Score)>();
        var files = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in projects.Select(p => Path.GetDirectoryName(p)!).Distinct(StringComparer.OrdinalIgnoreCase))
        foreach (var path in TestPilotProjectScanner.SourceFiles(directory, "*.cs").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (files.ContainsKey(path) || new FileInfo(path).Length > 500_000) continue;
            files.TryAdd(path, File.ReadAllLines(path));
        }
        var relatedTerms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (includeBusinessFlow)
            foreach (var lines in files.Values.Where(lines => lines.Any(line => primaryTerms.Any(t => line.Contains(t, StringComparison.OrdinalIgnoreCase)))))
                foreach (Match match in Regex.Matches(string.Join('\n', lines), @"\b([A-Za-z_]\w{3,})\s*\("))
                    relatedTerms.Add(match.Groups[1].Value);
        foreach (var (path, lines) in files)
        {
            var selected = new SortedSet<int>();
            for (var i = 0; i < lines.Length; i++)
                if (terms.Any(t => lines[i].Contains(t, StringComparison.OrdinalIgnoreCase)) ||
                    (includeBusinessFlow && relatedTerms.Any(t => lines[i].Contains(t, StringComparison.Ordinal))))
                    for (var j = Math.Max(0, i - (includeBusinessFlow ? 80 : 5)); j <= Math.Min(lines.Length - 1, i + (includeBusinessFlow ? 80 : 5)); j++) selected.Add(j);
            if (selected.Count == 0) continue;
            if (includeBusinessFlow && lines.Sum(line => line.Length + 1) <= 24_000)
                selected.UnionWith(Enumerable.Range(0, lines.Length));
            var excerptBuilder = new StringBuilder();
            var last = -2;
            foreach (var i in selected)
            {
                if (i > last + 1 && last >= 0) excerptBuilder.AppendLine("...");
                excerptBuilder.AppendLine(lines[i]);
                last = i;
            }
            var excerpt = excerptBuilder.ToString();
            var limit = includeBusinessFlow ? 24_000 : 12_000;
            if (excerpt.Length > limit) excerpt = excerpt[..limit] + "\n... [源码片段已截断]";
            excerpts.Add((new SourceExcerpt(path, excerpt), primaryTerms.Count(t => excerpt.Contains(t, StringComparison.OrdinalIgnoreCase))));
        }
        var result = new List<SourceExcerpt>();
        var total = 0;
        foreach (var entry in excerpts.OrderByDescending(e => e.Score))
        {
            if (total + entry.Source.Text.Length > (includeBusinessFlow ? 160_000 : 80_000)) continue;
            result.Add(entry.Source);
            total += entry.Source.Text.Length;
        }
        return result;
    }
    internal sealed record SourceExcerpt(string Path, string Text);
}
