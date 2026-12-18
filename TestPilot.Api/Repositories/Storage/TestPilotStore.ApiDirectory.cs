using SqlSugar;
using System.Text.Json;
using System.Text.RegularExpressions;
using TestPilot.Database;

namespace TestPilot.Api.Repositories.Storage;

public sealed partial class TestPilotStore
{
    // 分组索引沿用网页对旧 Controllers 目录的路由识别。原始标签仍保存在 spec_json。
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
            return query.Select(a => a.SpecJson).ToList()
                .Select(json => JsonSerializer.Deserialize<TestPilotOperation>(json, JsonOptions)
                    ?? throw new InvalidDataException("接口定义为空。")).ToList();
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
                // 提取 JSON 中的说明文本，避免匹配到请求示例，也能搜索转义后的中文。
                var (fn, description) = store.database.Provider switch
                {
                    DbType.MySql => ("INSTR", "JSON_UNQUOTE(JSON_EXTRACT(spec_json, '$.description'))"),
                    DbType.PostgreSQL => ("STRPOS", "CAST(spec_json AS jsonb)->>'description'"),
                    _ => ("INSTR", "json_extract(spec_json, '$.description')")
                };
                query = query.Where($"""
                    ({fn}(LOWER(name), @term)>0 OR {fn}(LOWER(path), @term)>0
                     OR {fn}(LOWER(group_name), @term)>0 OR {fn}(LOWER({description}), @term)>0)
                    """, new { term = q.Search.Trim().ToLowerInvariant() });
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
