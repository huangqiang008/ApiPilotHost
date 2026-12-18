namespace TestPilot.Api.Services.Executions;

/// <summary>整批预检后顺序运行独立计划，各计划保留自己的环境和变量。</summary>
public sealed class TestPilotSuites(TestPilotStore store, TestPilotRunner runner)
{
    // 执行用的快照和前端可见的进度分开保存。只有整批通过时，Plans 和 Items 才一一对应。
    internal sealed class Preflight
    {
        internal TestPilotSuiteRun Run { get; }
        internal List<TestPilotRunner.Preflight> Plans { get; } = new();

        private Preflight(TestPilotSuite suite, TestPilotWorkspace workspace)
        {
            Run = new() { SuiteId = suite.Id, Name = suite.Name, ProjectId = workspace.ProjectId };
            var byId = workspace.Plans.ToDictionary(p => p.Id, StringComparer.Ordinal);
            foreach (var id in suite.PlanIds)
            {
                var plan = byId.GetValueOrDefault(id);
                var item = new TestPilotSuiteItem { PlanId = id, Name = plan?.Name ?? id };
                Run.Items.Add(item);
                if (plan is null) { item.Errors.Add("计划不存在。"); continue; }
                var check = new TestPilotRunner.Preflight(plan, workspace);
                Plans.Add(check);
                item.Errors = check.Errors;
            }
        }

        internal static Preflight Prepare(TestPilotSuite suite, TestPilotWorkspace workspace)
        {
            var batch = new Preflight(suite, workspace);
            var errors = batch.Run.Items.SelectMany(i => i.Errors.Select(e => i.Name + "：" + e)).ToList();
            if (errors.Count > 0) throw new InvalidOperationException(string.Join("；", errors));
            return batch;
        }

        internal static List<TestPilotSuiteItem> Check(TestPilotSuite suite, TestPilotWorkspace workspace) =>
            new Preflight(suite, workspace).Run.Items;
    }

    internal Task<TestPilotSuiteRun> RunAsync(TestPilotSuite suite, TestPilotWorkspace workspace, CancellationToken cancellationToken,
        Action<TestPilotSuiteRun, TestPilotRun?>? progress = null) =>
        RunPreparedAsync(Preflight.Prepare(suite, workspace), cancellationToken, progress);

    /// <summary>顺序执行已预检的快照。每条计划独立保存完整报告，批次通过 RunId 关联。</summary>
    internal async Task<TestPilotSuiteRun> RunPreparedAsync(Preflight batch, CancellationToken cancellationToken,
        Action<TestPilotSuiteRun, TestPilotRun?>? progress = null, Func<Func<Task>, Task>? persist = null)
    {
        var result = batch.Run;
        // 预检失败会阻止整批启动。执行中单条计划返回失败时继续下一条，取消时才跳过剩余计划。
        foreach (var (item, plan) in result.Items.Zip(batch.Plans))
        {
            if (cancellationToken.IsCancellationRequested) { item.Status = "cancelled"; continue; }
            item.Status = "running";
            // 开始下一条计划时先清空上一条的运行详情，避免进度面板在新计划下展示旧步骤。
            progress?.Invoke(result, null);
            var run = await runner.RunPreparedAsync(plan, cancellationToken, r => progress?.Invoke(result, r), deferSave: true);
            item.RunId = run.Id;
            item.Status = run.Status == "cancelled" ? "cancelled" : run.Passed ? "passed" : "failed";
            Task SaveItem() => store.WriteAsync(state =>
            {
                var target = state.Projects.First(p => p.Id == result.ProjectId).Workspace;
                store.RememberRun(target, run);
                target.SuiteRuns.RemoveAll(b => b.Id == result.Id);
                target.SuiteRuns.Insert(0, result);
                return true;
            }, projectId: result.ProjectId, historyOnly: true);
            if (persist is null) await SaveItem();
            else await persist(SaveItem);
            progress?.Invoke(result, run);
        }
        // 主动取消优先于已发生的失败。批次未取消时只有全部计划通过才算通过。
        result.Status = cancellationToken.IsCancellationRequested ? "cancelled" : result.Items.All(i => i.Status == "passed") ? "passed" : "failed";
        result.FinishedAt = DateTimeOffset.UtcNow;
        Task Save() => store.WriteAsync(state =>
        {
            var target = state.Projects.FirstOrDefault(p => p.Id == result.ProjectId)?.Workspace;
            if (target is null) return false;
            target.SuiteRuns.RemoveAll(b => b.Id == result.Id);
            target.SuiteRuns.Insert(0, result);
            var retention = store.Settings.HistoryRetentionCount;
            foreach (var old in target.SuiteRuns.Where(b => b.Status != "running").Skip(retention).ToList())
                target.SuiteRuns.Remove(old);
            return true;
        }, projectId: result.ProjectId, historyOnly: true);
        if (persist is null) await Save();
        else await persist(Save);
        return result;
    }
}
