using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace TestPilot.Api.Services.Results;

internal static class CoverageReader
{
    internal static Dictionary<string, string> Documents(string dll)
    {
        using var image = new PEReader(File.OpenRead(dll));
        using var provider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(Path.ChangeExtension(dll, ".pdb")));
        var pdb = provider.GetMetadataReader();
        var signature = new BlobContentId(pdb.DebugMetadataHeader!.Id);
        if (!image.ReadDebugDirectory().Any(d => d.Type == DebugDirectoryEntryType.CodeView &&
            image.ReadCodeViewDebugDirectoryData(d).Guid == signature.Guid && d.Stamp == signature.Stamp))
            throw new InvalidDataException($"符号不匹配：{Path.GetFileName(dll)}");
        return pdb.Documents.Select(pdb.GetDocument).Where(d => !d.Hash.IsNil)
            .ToDictionary(d => pdb.GetString(d.Name), d => Convert.ToHexString(pdb.GetBlobBytes(d.Hash)));
    }

    internal static CoverageDetails Parse(string raw, Dictionary<string, Dictionary<string,string>> modules,
        string root, BatchCoverage summary)
    {
        using var doc = JsonDocument.Parse(raw);
        var lines = new List<CoverageLine>();
        foreach (var (module, symbols) in modules)
        {
            var count = lines.Count;
            foreach (var file in doc.RootElement.GetProperty(module).EnumerateObject())
            {
                string[]? source = null;
                if (symbols.TryGetValue(file.Name, out var checksum) && Path.IsPathFullyQualified(file.Name))
                {
                    var relative = Path.GetRelativePath(root, file.Name);
                    if (!relative.StartsWith("..") && !Path.IsPathRooted(relative) && File.Exists(file.Name))
                    {
                        try
                        {
                            var bytes = File.ReadAllBytes(file.Name);
                            if (Convert.ToHexString(SHA256.HashData(bytes)) == checksum)
                                source = System.Text.Encoding.UTF8.GetString(bytes).Split('\n');
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    }
                }
                foreach (var type in file.Value.EnumerateObject())
                foreach (var method in type.Value.EnumerateObject())
                {
                    var body = method.Value;
                    var points = body.GetProperty("Branches").EnumerateArray().ToLookup(b => b.GetProperty("Line").GetInt32());
                    var hits = body.GetProperty("Lines").EnumerateObject().ToDictionary(p => int.Parse(p.Name), p => p.Value.GetInt32());
                    foreach (var n in hits.Keys.Union(points.Select(g => g.Key)).Order())
                    {
                        var paths = points[n].Select(b =>
                        {
                            int Value(string key) => b.GetProperty(key).GetInt32();
                            var key = JsonSerializer.Serialize(new object[] { module, type.Name, method.Name, Value("Offset"), Value("EndOffset"), Value("Path") });
                            return new CoverageBranch(key, Value("Path"), Value("Hits"));
                        }).ToList();
                        if (n <= 0 || hits.GetValueOrDefault(n) < 0 || paths.Any(b => b.Hits < 0))
                            throw new InvalidDataException("报告行号或命中次数无效。");
                        var text = source?.ElementAtOrDefault(n - 1)?.TrimEnd();
                        lines.Add(new(module, type.Name, method.Name, file.Name, n, hits.GetValueOrDefault(n), paths,
                            text, text == null ? "源码缺失、超出源码目录或与 PDB 校验值不符" : null));
                    }
                }
            }
            if (lines.Count == count) throw new InvalidDataException($"目标模块缺少可计量方法：{module}");
        }
        static CoverageMetric Metric(IEnumerable<bool> states)
        {
            int hit = 0, total = 0;
            foreach (var state in states) { total++; if (state) hit++; }
            return new(hit, total);
        }
        summary.Branches = Metric(lines.SelectMany(l => l.Branches).GroupBy(b => b.Id).Select(g => g.Any(b => b.Hits > 0)));
        summary.Lines = Metric(lines.GroupBy(l => (l.Module,l.File,l.Line)).Select(g => g.Any(l => l.Hits > 0)));
        summary.Methods = Metric(lines.GroupBy(l => (l.Module,l.Class,l.Method)).Select(g => g.Any(l => l.Hits > 0)));
        return new(raw, lines);
    }
}
