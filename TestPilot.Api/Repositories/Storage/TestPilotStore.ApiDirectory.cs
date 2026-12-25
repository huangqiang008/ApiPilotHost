using SqlSugar;
using System.Text.Json;
using System.Text.RegularExpressions;
using TestPilot.Database;

namespace TestPilot.Api.Repositories.Storage;

public sealed partial class TestPilotStore
{
    // 分组索引沿用网页对旧 Controllers 目录的路由识别。原始标签仍保存在 接口附件。
    private static string DisplayGroup(TestPilotOperation api)
    {
        var group = string.IsNullOrWhiteSpace(api.Group) ? "未分组" : api.Group.Trim();
        if (group == "根目录" || Regex.IsMatch(group, @"(^|[\\/])controllers$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            var match = Regex.Match(api.Path, @"^/api/(?:v\d+(?:\.\d+)?/)?([^/{}]+)(?:/|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success && match.Groups[1].Length <= 255) return match.Groups[1].Value;
        }
        return group;
    }

    private sealed partial class Session
    {
        private List<TestPilotOperation> ReadOperations(long id, string? apiId, bool single = false)
        {
            var query = db.Queryable<ApiRow>().Where(a => a.ProjectId == id);
            if (apiId != null) query = query.Where(a => a.ApiId == apiId);
            query = query.OrderBy(a => a.Pos);
            if (single) query = query.Take(1);
            var files = Files(id, apiId != null || single);
            return query.Select(a => a.SpecFile).ToList()
                .Select(path => files.Get<TestPilotOperation>(path, "apispec")).ToList();
        }

        // 索引只派生自接口说明。以不可变文件引用列表校验版本，缓存丢失或损坏可重新生成。
        private long[] DescriptionMatches(ProjectRow project, string term)
        {
            var id = project.ProjectId;
            var rows = db.Queryable<ApiRow>().Where(x => x.ProjectId == id).OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.SpecFile }).ToList();
            var stamp = Sha256Hex(Bytes(rows));
            var path = Path.Combine(store.Settings.ProjectDataRoot, $"descriptions-{id}.idx");
            Dictionary<long, string>? index = null;
            try
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("说明索引不能使用链接。");
                using var stream = File.OpenRead(path);
                using var reader = new BinaryReader(stream);
                if (reader.ReadByte() == 64 && System.Text.Encoding.ASCII.GetString(reader.ReadBytes(64)) == stamp && reader.ReadByte() == 64)
                {
                    var digest = System.Text.Encoding.ASCII.GetString(reader.ReadBytes(64));
                    var bytes = reader.ReadBytes(checked((int)(stream.Length - stream.Position)));
                    if (Sha256Hex(bytes) == digest) index = Decode<Dictionary<long, string>>(bytes);
                }
            }
            catch (Exception ex) when (ex is IOException or OverflowException or UnauthorizedAccessException or JsonException or FormatException or InvalidDataException) { }
            if (index == null)
            {
                var files = Files(id);
                index = rows.ToDictionary(r => r.Id, r => files.Get<TestPilotOperation>(r.SpecFile, "apispec").Description ?? "");
                var tmp = path + Guid.NewGuid().ToString("N");
                try
                {
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(index, FileJson);
                    using (var writer = new BinaryWriter(File.Open(tmp, FileMode.CreateNew, FileAccess.Write)))
                    {
                        writer.Write(stamp);
                        writer.Write(Sha256Hex(bytes));
                        writer.Write(bytes);
                    }
                    File.Move(tmp, path, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 缓存写入失败不影响当前查询。
                    try { File.Delete(tmp); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
            return index.Where(p => p.Value.Contains(term, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToArray();
        }

        private DirectoryDto ApiPage(ProjectRow project, DirectoryRequest q)
        {
            var id = project.ProjectId;
            if (q.Mode == "detail")
            {
                var w = new TestPilotWorkspace { Apis = ReadOperations(id, q.ApiId, single: true) };
                TestPilotOpenApiImporter.CleanCatalog(w);
                var api = w.Apis.SingleOrDefault();
                if (q.ApiId != null && api?.Id != q.ApiId)
                    throw new BusinessException(FailureKind.Missing, "接口已移除，请刷新目录。");
                return new() { Api = api };
            }

            var query = db.Queryable<ApiRow>().Where(a => a.ProjectId == id);
            if (q.Category != null) query = query.Where(a => a.GroupName == q.Category);
            if (!string.IsNullOrWhiteSpace(q.Search))
            {
                var fn = store.database.Provider == DbType.PostgreSQL ? "STRPOS" : "INSTR";
                var term = q.Search.Trim().ToLowerInvariant();
                var matches = DescriptionMatches(project, term);
                // 仅拼接数据库自增整数，组合条件由同一个查询完成去重、分组和分页。
                var byDescription = matches.Length == 0 ? "1=0" : $"id IN ({string.Join(",", matches)})";
                query = query.Where($"""
                    ({fn}(LOWER(name), @term)>0 OR {fn}(LOWER(path), @term)>0
                     OR {fn}(LOWER(group_name), @term)>0 OR {byDescription})
                    """, new { term });
            }
            if (q.Mode == "groups")
            {
                var groups = query.GroupBy(a => a.GroupName).Select(a => new
                {
                    Name = a.GroupName, Total = SqlFunc.AggregateCount(a.ApiId), FirstPos = SqlFunc.AggregateMin(a.Pos)
                }).ToList().OrderBy(g => g.FirstPos).Select(g => new DirectoryGroup(g.Name, g.Total, 0)).ToList();
                return new() { Groups = groups, Total = groups.Sum(g => g.Total) };
            }
            query = query.OrderBy(a => a.Pos).OrderBy(a => a.ApiId);
            if (q.Mode == "ids") return Selection(query.Take(SelectionLimit + 1).Select(a => a.ApiId).ToList());
            var total = query.Clone().Count();
            var items = query.Skip(q.Offset).Take(PageSize)
                .Select(a => new { a.ApiId, a.Name, a.GroupName, a.Method, a.Path }).ToList()
                .Select(a => new DirectoryItem(a.ApiId, a.Name, a.GroupName, Method: a.Method, Path: a.Path)).ToList();
            return new() { Total = total, Items = items };
        }
    }
}
