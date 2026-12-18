using SqlSugar;
using TestPilot.Database;

namespace TestPilot.Api.Repositories.Storage;

public sealed partial class TestPilotStore
{
    internal Task<DirectoryDto> ReadDirectoryAsync(DirectoryRequest request, CancellationToken ct) =>
        WithSession(session => session.DirectoryPage(request), ct);

    // 描述和旧计划兼容标志只存在于计划文档中。缓存以不可变的附件路径 为键，
    // 不保留参数、步骤、快照或上传内容。所有访问都在 WithSession 的锁内。
    private readonly Dictionary<string, (string Description, bool Unsupported)> planHints = new();

    private (string Description, bool Unsupported) RememberHint(string file, TestPilotPlan plan)
    {
        if (planHints.TryGetValue(file, out var cached)) return cached;
        if (planHints.Count >= 10000) planHints.Clear();
        return planHints[file] = (plan.Description ?? "", TestPilotCompactPolicy.Unsupported(plan).Count != 0);
    }

    private sealed partial class Session
    {
        private const int PageSize = 20;
        private const int SelectionLimit = 5000;

        public TestPilotWorkspace CompactDashboard(string? projectId)
        {
            var row = FindProject(projectId);
            if (row == null) return new TestPilotWorkspace().DashboardView();
            var w = ReadProject(row, false, planning: true, compact: true);
            w.Executions = db.Queryable<ExecutionRow>().Where(e => e.ProjectId == row.ProjectId)
                .OrderByDescending(e => e.StartedAt).Take(6).ToList()
                .Select(e => new TestPilotExecution
                {
                    Id = e.ExecutionId, ProjectId = w.ProjectId, Name = e.Name, Kind = e.Kind,
                    Status = e.Status, StartedAt = Utc(e.StartedAt), FinishedAt = Utc(e.FinishedAt)
                }).ToList();
            return w.DashboardView();
        }

        public DirectoryDto DirectoryPage(DirectoryRequest q)
        {
            var project = FindProject(q.ProjectId);
            if (project == null) return new();
            return q.Kind switch
            {
                "apis" => ApiPage(project, q),
                "plans" => PlanPage(project.ProjectId, q),
                "runs" => RunPage(project.ProjectId, q),
                _ => throw new BusinessException(FailureKind.Invalid, "目录类型无效。")
            };
        }

        private static string Category(string value) => string.IsNullOrWhiteSpace(value) ? "未分类" : value.Trim();

        private static DirectoryDto Groups(IEnumerable<DirectoryGroup> rows)
        {
            var groups = rows.GroupBy(g => Category(g.Name))
                .Select(g => new DirectoryGroup(g.Key, g.Sum(x => x.Total), g.Sum(x => x.Failed))).ToList();
            return new() { Total = groups.Sum(g => g.Total), Groups = groups };
        }

        private static DirectoryDto Selection(List<string> ids)
        {
            if (ids.Count > SelectionLimit)
                throw new BusinessException(FailureKind.Invalid, "一次最多选择 5000 条，请缩小筛选范围或分批勾选。");
            return new() { Total = ids.Count, Ids = ids };
        }

        private (string Description, bool Unsupported) Hint(long id, string file)
        {
            ct.ThrowIfCancellationRequested();
            if (store.planHints.TryGetValue(file, out var hint)) return hint;
            var plan = Files(id, onDemand: true).Get<PlanDocument>(file, "plan").Plan;
            return store.RememberHint(file, plan);
        }

        private DirectoryDto PlanPage(long id, DirectoryRequest q)
        {
            var query = db.Queryable<PlanRow>().Where(p => p.ProjectId == id);
            if (q.GenerationId != null) query = query.Where(p => p.GenerationId == q.GenerationId);
            if (q.Category != null)
                query = query.Where("COALESCE(NULLIF(TRIM(category), ''), '未分类') = @category", new { category = q.Category });
            if (!string.IsNullOrWhiteSpace(q.Search))
            {
                // 只在搜索描述时检查计划文档。按序号筛选后仍由数据库分组、排序和分页。
                var term = q.Search.Trim();
                var matches = query.Clone().Select(p => new { p.Pos, p.Name, p.Category, p.PlanFile }).ToList()
                    .Where(p => p.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        Category(p.Category).Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        Hint(id, p.PlanFile).Description.Contains(term, StringComparison.OrdinalIgnoreCase))
                    .Select(p => p.Pos).ToArray();
                if (matches.Length == 0) return new();
                query = query.Where(p => matches.Contains(p.Pos));
            }
            if (q.Mode == "groups")
                return Groups(query.GroupBy(p => p.Category).Select(p => new
                {
                    Name = p.Category, Total = SqlFunc.AggregateCount(p.PlanId), FirstPos = SqlFunc.AggregateMin(p.Pos)
                }).ToList().OrderBy(g => g.FirstPos).Select(g => new DirectoryGroup(g.Name, g.Total, 0)));

            query = query.OrderBy(p => p.Pos).OrderBy(p => p.PlanId);
            if (q.Mode == "ids") return Selection(query.Take(SelectionLimit + 1).Select(p => p.PlanId).ToList());
            var total = query.Clone().Count();
            var items = query.Skip(q.Offset).Take(PageSize).ToList()
                .Select(p => new DirectoryItem(p.PlanId, p.Name, Category(p.Category), p.StepCount,
                    Hint(id, p.PlanFile).Unsupported)).ToList();
            return new() { Total = total, Items = items };
        }

        private DirectoryDto RunPage(long id, DirectoryRequest q)
        {
            var query = db.Queryable<RunRow>().Where(r => r.ProjectId == id);
            if (q.Category != null)
                query = query.Where("COALESCE(NULLIF(TRIM(plan_category), ''), '未分类') = @category", new { category = q.Category });
            if (q.Status != null) query = query.Where(r => r.Status == q.Status);
            if (q.From is { } from)
            {
                var start = from.UtcTicks;
                query = query.Where(r => r.StartTicks >= start);
            }
            if (q.Until is { } until)
            {
                var end = until.UtcTicks;
                query = query.Where(r => r.StartTicks < end);
            }
            if (!string.IsNullOrWhiteSpace(q.Search))
            {
                // 按字面量匹配，输入中的 % 和 _ 不作为通配符。
                var fn = store.database.Provider == DbType.PostgreSQL ? "STRPOS" : "INSTR";
                query = query.Where($"({fn}(LOWER(plan_name), @term) > 0 OR {fn}(LOWER(COALESCE(NULLIF(TRIM(plan_category), ''), '未分类')), @term) > 0)",
                    new { term = q.Search.Trim().ToLowerInvariant() });
            }
            if (q.Mode == "groups")
                return Groups(query.GroupBy(r => r.PlanCategory).Select(r => new
                {
                    Name = r.PlanCategory, Total = SqlFunc.AggregateCount(r.RunId),
                    Failed = SqlFunc.AggregateSum(SqlFunc.IIF(r.Status == "failed", 1, 0)),
                    LastTicks = SqlFunc.AggregateMax(r.StartTicks)
                }).ToList().OrderByDescending(g => g.LastTicks).ThenBy(g => g.Name)
                    .Select(g => new DirectoryGroup(g.Name, g.Total, g.Failed)));

            query = query.OrderByDescending(r => r.StartTicks).OrderByDescending(r => r.RunId);
            if (q.Mode == "ids") return Selection(query.Take(SelectionLimit + 1).Select(r => r.RunId).ToList());
            var total = query.Clone().Count();
            var items = query.Skip(q.Offset).Take(PageSize)
                .Select(r => new { r.RunId, r.PlanName, r.PlanCategory, r.StartTicks, r.Status, r.ElapsedMs }).ToList()
                .Select(r => new DirectoryItem(r.RunId, r.PlanName, Category(r.PlanCategory),
                    StartedAt: new DateTimeOffset(r.StartTicks, TimeSpan.Zero), Status: r.Status, ElapsedMs: r.ElapsedMs)).ToList();
            return new() { Total = total, Items = items };
        }
    }
}
