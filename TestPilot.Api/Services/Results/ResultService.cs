using System.Text;

namespace TestPilot.Api.Services.Results;

internal sealed class ResultService(IResultRepository store, TestPilotExecutions tasks) : IResultService
{
    public async Task<List<TestPilotSuiteRun>> BatchesAsync(CancellationToken ct, string projectId) =>
        (await store.ReadResultsAsync(ct, projectId)).SuiteRuns;

    public Task<CoverageDetails?> CoverageAsync(string id, CancellationToken ct, string projectId) =>
        store.ReadCoverageAsync(id, ct, projectId);

    public async Task<RunDto?> GetRunAsync(string id, CancellationToken ct, string projectId) =>
        await store.ReadRunAsync(id, ct, projectId) is { } run ? RunDto.From(run) : null;

    public async Task<byte[]?> ReportAsync(string id, string format, CancellationToken ct, string projectId)
    {
        var run = await store.ReadRunAsync(id, ct, projectId);
        if (run is null) return null;
        if (run.SummaryOnly) throw new BusinessException(FailureKind.Gone, "报告详情不可用，已保留执行摘要。");
        if (format != "html") throw new BusinessException(FailureKind.Invalid, "当前版本仅导出HTML报告。");
        return Encoding.UTF8.GetBytes(TestPilotReports.Html(run));
    }

    /// <summary>获取网页总览。按当前项目的计划统计最近状态，并在有任务运行时补入实时进度。</summary>
    public async Task<ResultOverviewDto> ResultOverviewAsync(CancellationToken ct, string projectId)
    {
        var workspace = await store.ReadResultsAsync(ct, projectId);
        var executions = workspace.Executions.ToList();
        if (executions.Any(e => e.Status == "running"))
        {
            // 磁盘只记录任务启动和结束时的状态，执行中的步骤进度需要从内存补齐。
            for (var i = 0; i < executions.Count; i++)
                if (executions[i].Status == "running" && await tasks.GetAsync(executions[i].Id, ct, projectId) is { } current) executions[i] = current;
        }
        return TestPilotResultOverview.Build(workspace, executions);
    }

    /// <summary>统计接口设计与通过情况，按计划修改时间判断历史结果是否过期。网页当前自测结果使用另一条 results/overview 路由。</summary>
    public async Task<CoverageDto> GetOverviewAsync(CancellationToken ct, string projectId)
    {
        var workspace = await store.ReadResultsAsync(ct, projectId, includeSteps: true);
        var latestByPlan = workspace.Runs.Where(r => r.Scope?.Partial != true).GroupBy(r => r.PlanId).ToDictionary(g => g.Key, g => g.MaxBy(r => r.StartedAt)!);
        var plans = workspace.Plans.Select(p =>
        {
            var latest = latestByPlan.GetValueOrDefault(p.Id);
            return new PlanCoverageDto(p.Id, p.Name, p.Category, p.Steps.Count,
                (p.DataRows.Count == 0 ? new[] { p } : p.DataRows.Where(r => r.Enabled).Select(r => TestPilotDataRows.Materialize(p, r)))
                    .Sum(row => row.Parameters.Count(x => x.Value is null || x.Value.ToString().Trim().Length == 0)),
                p.DataRows.Count, p.DataRows.Count(r => r.Enabled),
                p.Steps.Count(s => s.Kind == "manual"),
                TestPilotRunner.ValidateForExecution(p, workspace),
                latest is null ? null : new LatestRunDto(latest.Id, latest.Passed, latest.Status, latest.ElapsedMs, latest.StartedAt,
                    p.NeedsReview || latest.StartedAt < p.UpdatedAt));
        }).ToList();
        var designed = workspace.Plans.SelectMany(p => p.Steps).Where(s => s.Kind != "manual").Select(s => s.ApiId).ToHashSet();
        var latestRuns = workspace.Plans.Where(p => !p.NeedsReview).Select(p => latestByPlan.TryGetValue(p.Id, out var run) && run.StartedAt >= p.UpdatedAt ? run : null).Where(r => r is not null).ToList();
        var passed = latestRuns.SelectMany(r => r!.Steps).Where(s => s.Passed && !s.Skipped).Select(s => s.ApiId).ToHashSet();
        return new(workspace.ProjectId, workspace.Apis.Count, plans.Count, workspace.Suites.Count,
            workspace.Apis.Count(a => designed.Contains(a.Id)), workspace.Apis.Count(a => passed.Contains(a.Id)),
            plans.Sum(p => p.PendingParameters), plans.Sum(p => p.ManualSteps), plans.Count(p => p.Errors.Count == 0), plans,
            workspace.Apis.Select(a => new ApiCoverageDto(a.Id, a.Name, designed.Contains(a.Id), passed.Contains(a.Id))));
    }
}
