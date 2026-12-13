using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

public sealed class ApiVerifyLatestResult
{
    public string PlanId { get; set; } = "";
    public string? RunId { get; set; }
    public string Status { get; set; } = "not_run";
    public DateTimeOffset StartedAt { get; set; }
    public string? EnvironmentName { get; set; }
    public string? EnvironmentId { get; set; }
}

internal static class ApiVerifyResultOverview
{
    internal static ApiVerifyLatestResult FromRun(ApiVerifyRun run) => new()
    {
        PlanId = run.PlanId, RunId = run.Id, StartedAt = run.StartedAt, EnvironmentName = run.EnvironmentName, EnvironmentId = run.EnvironmentId,
        Status = string.IsNullOrEmpty(run.Status) || run.Status == "completed" ? run.Passed ? "passed" : "failed" : run.Status
    };

    internal static void Remember(ApiVerifyWorkspace workspace, ApiVerifyRun run)
    {
        // 升级后首次执行，先收录仍保留的旧报告，避免历史裁剪后丢失其他计划的最近状态。
        foreach (var group in workspace.Runs.GroupBy(r => r.PlanId))
            if (!workspace.LatestResults.Any(r => r.PlanId == group.Key) && workspace.Plans.Any(p => p.Id == group.Key))
                workspace.LatestResults.Add(FromRun(group.OrderBy(r => r.StartedAt).Last()));
        var latest = FromRun(run);
        if (workspace.LatestResults.Any(r => r.PlanId == run.PlanId && r.StartedAt > latest.StartedAt)) return;
        workspace.LatestResults.RemoveAll(r => r.PlanId == run.PlanId || !workspace.Plans.Any(p => p.Id == r.PlanId));
        workspace.LatestResults.Add(latest);
    }

    internal static object Build(ApiVerifyWorkspace workspace, IReadOnlyList<ApiVerifyExecution> executions)
    {
        var candidates = workspace.LatestResults.Concat(workspace.Runs.Select(FromRun)).ToList();
        foreach (var execution in executions.Where(e => e.ProjectId == workspace.ProjectId))
        {
            if (execution.Kind == "plan")
            {
                // 执行任务已启动但尚未返回报告时，也有确定的执行中/中断状态。
                var result = execution.Run is { } run ? FromRun(run) : new ApiVerifyLatestResult
                {
                    PlanId = execution.TargetId, StartedAt = execution.StartedAt, Status = execution.Status
                };
                if (execution.Status == "interrupted" || result.Status == "running" && execution.Status != "running") result.Status = execution.Status;
                candidates.Add(result);
            }
            else if (execution.SuiteRun is { } batch)
            {
                foreach (var item in batch.Items)
                {
                    if (execution.Run?.PlanId == item.PlanId)
                    {
                        var result = FromRun(execution.Run);
                        if (item.Status == "running" && execution.Status != "running") result.Status = execution.Status;
                        candidates.Add(result);
                    }
                    else if (item.Status == "running") candidates.Add(new()
                    {
                        PlanId = item.PlanId, StartedAt = execution.StartedAt,
                        Status = execution.Status
                    });
                    // 批次尚未启动的条目不算执行，取消队列也不覆盖其原有结果。
                }
            }
        }
        var latest = candidates.GroupBy(r => r.PlanId).ToDictionary(g => g.Key, g => g.OrderBy(r => r.StartedAt).Last());
        var items = workspace.Plans.Select(plan =>
        {
            latest.TryGetValue(plan.Id, out var result);
            return new
            {
                planId = plan.Id, plan.Name, category = string.IsNullOrWhiteSpace(plan.Category) ? "未分类" : plan.Category.Trim(),
                status = result?.Status ?? "not_run", startedAt = result is null ? (DateTimeOffset?)null : result.StartedAt,
                result?.RunId, result?.EnvironmentName, result?.EnvironmentId,
                reportAvailable = result?.RunId is { } id && workspace.Runs.Any(r => r.Id == id),
                errors = ApiVerifyRunner.ValidateForExecution(plan, workspace)
            };
        }).ToList();
        return new { projectId = workspace.ProjectId, total = items.Count,
            counts = items.GroupBy(i => i.status).ToDictionary(g => g.Key, g => g.Count()), items };
    }
}

public sealed partial class ApiVerifyController
{
    [HttpGet("results/overview")]
    public async Task<IActionResult> ResultOverview(CancellationToken ct)
    {
        var workspace = await store.ReadAsync(s => s.Workspace, ct);
        var executions = workspace.Executions.ToList();
        if (executions.Any(e => e.Status == "running"))
        {
            var service = HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>();
            for (var i = 0; i < executions.Count; i++)
                if (executions[i].Status == "running" && await service.GetAsync(executions[i].Id, ct) is { } current) executions[i] = current;
        }
        return Ok(ApiVerifyResultOverview.Build(workspace, executions));
    }
}
