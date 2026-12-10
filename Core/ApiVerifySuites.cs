namespace FarmPaperlessService.ApiVerify;

/// <summary>整批预检后顺序运行独立计划，各计划保留自己的环境和变量。</summary>
public sealed class ApiVerifySuites(ApiVerifyStore store, ApiVerifyRunner runner)
{
    internal static List<ApiVerifySuiteItem> Check(ApiVerifySuite suite, ApiVerifyWorkspace workspace) => suite.PlanIds.Select(id =>
    {
        var plan = workspace.Plans.FirstOrDefault(p => p.Id == id);
        return new ApiVerifySuiteItem { PlanId = id, Name = plan?.Name ?? id,
            Errors = plan is null ? new() { "计划不存在。" } : ApiVerifyRunner.ValidateForExecution(plan, workspace) };
    }).ToList();

    internal async Task<ApiVerifySuiteRun> RunAsync(ApiVerifySuite suite, ApiVerifyWorkspace workspace,
        CancellationToken cancellationToken, Action<ApiVerifySuiteRun, ApiVerifyRun?>? progress = null)
    {
        var result = new ApiVerifySuiteRun { SuiteId = suite.Id, Name = suite.Name, ProjectId = workspace.ProjectId, Items = Check(suite, workspace) };
        if (result.Items.Any(i => i.Errors.Count > 0))
            throw new InvalidOperationException(string.Join("\n", result.Items.Where(i => i.Errors.Count > 0).Select(i => i.Name + "：" + string.Join("；", i.Errors))));
        foreach (var item in result.Items)
        {
            if (cancellationToken.IsCancellationRequested) { item.Status = "cancelled"; continue; }
            item.Status = "running";
            progress?.Invoke(result, null);
            var run = await runner.RunAsync(item.PlanId, cancellationToken, workspace.ProjectId,
                r => progress?.Invoke(result, r), workspace);
            item.RunId = run.Id;
            item.Status = run.Status == "cancelled" ? "cancelled" : run.Passed ? "passed" : "failed";
            progress?.Invoke(result, run);
        }
        result.Status = cancellationToken.IsCancellationRequested ? "cancelled" : result.Items.All(i => i.Status == "passed") ? "passed" : "failed";
        result.FinishedAt = DateTimeOffset.UtcNow;
        await store.WriteAsync(state =>
        {
            var target = state.Projects.FirstOrDefault(p => p.Id == workspace.ProjectId)?.Workspace;
            if (target is null) return false;
            target.SuiteRuns.Insert(0, result);
            if (target.SuiteRuns.Count > 100) target.SuiteRuns.RemoveRange(100, target.SuiteRuns.Count - 100);
            return true;
        }, CancellationToken.None);
        return result;
    }
}
