namespace FarmPaperlessService.ApiVerify;

internal static class ApiVerifyResultOverview
{
    /// <summary>将历史报告映射为统一状态。旧版本只有 completed 或空状态，需要根据 Passed 区分成功与失败。</summary>
    internal static ApiVerifyLatestResult FromRun(ApiVerifyRun run) => new()
    {
        PlanId = run.PlanId, RunId = run.Id, StartedAt = run.StartedAt, EnvironmentName = run.EnvironmentName, EnvironmentId = run.EnvironmentId,
        Status = string.IsNullOrEmpty(run.Status) || run.Status == "completed" ? run.Passed ? "passed" : "failed" : run.Status
    };

    /// <summary>新报告入库后、按条数裁剪前更新最近状态。用户主动删除报告时另由 ApiVerifyCleanup 清除关联摘要。</summary>
    internal static void Remember(ApiVerifyWorkspace workspace, ApiVerifyRun run)
    {
        // 升级后首次执行，先收录仍保留的旧报告，避免历史裁剪后丢失其他计划的最近状态。
        var planIds = workspace.Plans.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var recorded = workspace.LatestResults.Select(r => r.PlanId).ToHashSet(StringComparer.Ordinal);
        foreach (var group in workspace.Runs.Where(r => !recorded.Contains(r.PlanId) && planIds.Contains(r.PlanId)).GroupBy(r => r.PlanId))
            workspace.LatestResults.Add(FromRun(group.OrderBy(r => r.StartedAt).Last()));
        var latest = FromRun(run);
        // 同一计划可能并发执行。按开始时间判断先后，避免耗时更长的旧任务覆盖新任务。
        if (workspace.LatestResults.Any(r => r.PlanId == run.PlanId && r.StartedAt > latest.StartedAt)) return;
        workspace.LatestResults.RemoveAll(r => r.PlanId == run.PlanId || !planIds.Contains(r.PlanId));
        workspace.LatestResults.Add(latest);
    }

    /// <summary>计算每条现存计划的最近结果，并按当前输入重新检查可执行性。</summary>
    /// <remarks>历史执行状态和当前就绪错误相互独立。修改计划后，上一次通过的报告仍可能存在。</remarks>
    internal static object Build(ApiVerifyWorkspace workspace, IReadOnlyList<ApiVerifyExecution> executions)
    {
        // 摘要可能比详细报告保留得更久，运行中的任务又可能还没有报告。合并三种来源后再按计划选取最近结果。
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
        // 开始时间相同时取最后合入的记录，让实时状态可以覆盖同一次运行早先保存的摘要。
        var latest = candidates.GroupBy(r => r.PlanId).ToDictionary(g => g.Key, g => g.OrderBy(r => r.StartedAt).Last());
        var available = workspace.Runs.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var items = workspace.Plans.Select(plan =>
        {
            latest.TryGetValue(plan.Id, out var result);
            return new
            {
                planId = plan.Id, plan.Name, category = string.IsNullOrWhiteSpace(plan.Category) ? "未分类" : plan.Category.Trim(),
                status = result?.Status ?? "not_run", startedAt = result is null ? (DateTimeOffset?)null : result.StartedAt,
                result?.RunId, result?.EnvironmentName, result?.EnvironmentId,
                // 摘要中有 RunId 并不保证报告仍在。这里查完整保留列表，网页工作区响应只带其中最近的一部分。
                reportAvailable = result?.RunId is { } id && available.Contains(id),
                errors = ApiVerifyRunner.ValidateForExecution(plan, workspace)
            };
        }).ToList();
        return new { projectId = workspace.ProjectId, total = items.Count,
            counts = items.GroupBy(i => i.status).ToDictionary(g => g.Key, g => g.Count()), items };
    }
}
