using System.Text;
using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    /// <summary>
    /// 按 ID 查询当前项目仍保留的脱敏报告，不受工作区最近 50 条的限制。
    /// </summary>
    [HttpGet("runs/{id}")]
    public async Task<IActionResult> GetRun(string id, CancellationToken cancellationToken, [FromQuery] string? projectId = null)
    {
        var run = await store.ReadRunAsync(id, cancellationToken, projectId);
        return run is null ? NotFound() : Ok(run);
    }

    /// <summary>从当前项目读取已保存的报告并导出 HTML。历史环境和分类取自运行记录，避免受后续编辑影响。</summary>
    [HttpGet("runs/{id}/report")]
    public async Task<IActionResult> Report(string id, [FromQuery] string format, CancellationToken ct)
    {
        var run = await store.ReadRunAsync(id, ct);
        if (run is null) return NotFound();
        return format switch
        {
            "html" => File(Encoding.UTF8.GetBytes(ApiVerifyReports.Html(run)), "text/html; charset=utf-8", "apiverify-report.html"),
            _ => BadRequest(new { error = "当前版本仅导出HTML报告。" })
        };
    }

    /// <summary>获取网页总览。按当前项目的计划统计最近状态，并在有任务运行时补入实时进度。</summary>
    [HttpGet("results/overview")]
    public async Task<IActionResult> ResultOverview(CancellationToken ct)
    {
        var workspace = await store.ReadResultsAsync(ct);
        var executions = workspace.Executions.ToList();
        if (executions.Any(e => e.Status == "running"))
        {
            // 磁盘只记录任务启动和结束时的状态，执行中的步骤进度需要从内存补齐。
            var service = HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>();
            for (var i = 0; i < executions.Count; i++)
                if (executions[i].Status == "running" && await service.GetAsync(executions[i].Id, ct) is { } current) executions[i] = current;
        }
        return Ok(ApiVerifyResultOverview.Build(workspace, executions));
    }

    /// <summary>统计接口设计与通过情况，按计划修改时间判断历史结果是否过期。网页当前自测结果使用另一条 results/overview 路由。</summary>
    [HttpGet("overview")]
    public async Task<IActionResult> GetOverview(CancellationToken ct)
    {
        var workspace = await store.ReadResultsAsync(ct, includeSteps: true);
        var latestByPlan = workspace.Runs.GroupBy(r => r.PlanId).ToDictionary(g => g.Key, g => g.MaxBy(r => r.StartedAt)!);
        var plans = workspace.Plans.Select(p =>
        {
            var latest = latestByPlan.GetValueOrDefault(p.Id);
            return new { p.Id, p.Name, p.Category, steps = p.Steps.Count,
                pendingParameters = (p.DataRows.Count == 0 ? new[] { p } : p.DataRows.Where(r => r.Enabled).Select(r => ApiVerifyDataRows.Materialize(p, r)))
                    .Sum(row => row.Parameters.Count(x => x.Value is null || x.Value.ToString().Trim().Length == 0)),
                dataRows = p.DataRows.Count, enabledDataRows = p.DataRows.Count(r => r.Enabled),
                manualSteps = p.Steps.Count(s => s.Kind == "manual"),
                errors = ApiVerifyRunner.ValidateForExecution(p, workspace),
                latestRun = latest is null ? null : new { latest.Id, latest.Passed, latest.Status, latest.ElapsedMs, latest.StartedAt,
                    stale = p.NeedsReview || latest.StartedAt < p.UpdatedAt } };
        }).ToList();
        var designed = workspace.Plans.SelectMany(p => p.Steps).Where(s => s.Kind != "manual").Select(s => s.ApiId).ToHashSet();
        var latestRuns = workspace.Plans.Where(p => !p.NeedsReview).Select(p => latestByPlan.TryGetValue(p.Id, out var run) && run.StartedAt >= p.UpdatedAt ? run : null).Where(r => r is not null).ToList();
        var passed = latestRuns.SelectMany(r => r!.Steps).Where(s => s.Passed && !s.Skipped).Select(s => s.ApiId).ToHashSet();
        return Ok(new { workspace.ProjectId, apiCount = workspace.Apis.Count, planCount = plans.Count, suiteCount = workspace.Suites.Count,
            designedApiCount = workspace.Apis.Count(a => designed.Contains(a.Id)), passedApiCount = workspace.Apis.Count(a => passed.Contains(a.Id)),
            pendingParameters = plans.Sum(p => p.pendingParameters), manualSteps = plans.Sum(p => p.manualSteps),
            readyPlans = plans.Count(p => p.errors.Count == 0), plans,
            apis = workspace.Apis.Select(a => new { a.Id, a.Name, designed = designed.Contains(a.Id), passed = passed.Contains(a.Id) }) });
    }
}
