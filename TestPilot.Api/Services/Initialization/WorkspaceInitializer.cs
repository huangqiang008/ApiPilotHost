namespace TestPilot.Api.Services.Initialization;

internal sealed class WorkspaceInitializer(TestPilotStore store, TestPilotRuntimeSettings settings,
    ITestPilotOpenApiSource? catalog = null, ILogger<WorkspaceInitializer>? logger = null)
{
    public async Task InitializeAsync(CancellationToken ct)
    {
        await store.WriteAsync(state =>
        {
            // 重启后内存中的任务已丢失，远端操作却可能已经生效。只标记中断，避免自动重试造成重复写入。
            var changed = false;
            foreach (var project in state.Projects)
            {
                var workspace = project.Workspace;
                foreach (var execution in workspace.Executions.Where(e => e.Status == "running"))
                {
                    changed = true;
                    execution.Status = "interrupted";
                    execution.Error = "服务重启，原执行已中断，请检查远端状态后重测。";
                    execution.FinishedAt = DateTimeOffset.UtcNow;
                    if (execution.Checkpoint is not { } run || workspace.Runs.Any(r => r.Id == run.Id)) continue;
                    run.Status = "interrupted";
                    run.Passed = false;
                    run.FinishedAt = execution.FinishedAt.Value;
                    run.DetailState = "partial";
                    foreach (var row in run.DataRows.Where(r => r.Status is "queued" or "running"))
                        row.Status = row.Status == "running" ? "interrupted" : "not_run";
                    if (execution.SuiteRun != null)
                    {
                        var item = execution.SuiteRun.Items.Single(i => i.PlanId == run.PlanId);
                        if (item.RunId != null) continue;
                        item.Status = "interrupted";
                        item.RunId = run.Id;
                        item.DataRows = run.DataRows;
                    }
                    else execution.Run = run;
                    store.RememberRun(workspace, run);
                }
                foreach (var report in workspace.Runs)
                {
                    for (int i = 0; i < report.Resources.Count; i++)
                    {
                        if (report.Resources[i].Status != "cleaning") continue;
                        report.Resources[i] = report.Resources[i] with { Status = "unknown", Detail = "清理时服务重启，请核对远端状态。" };
                        changed = true;
                    }
                }
            }
            foreach (var batch in state.Projects.SelectMany(p => p.Workspace.SuiteRuns).Where(b => b.Status == "running"))
            {
                changed = true;
                batch.Status = "interrupted";
                if (batch.Coverage.Status == "collecting")
                {
                    batch.Coverage.Status = "incomplete";
                    batch.Coverage.Diagnostic = "服务重启，未能确认正常退出。";
                }
                foreach (var row in batch.Items.SelectMany(item => item.DataRows).Where(r => r.Status is "queued" or "running"))
                    row.Status = row.Status == "running" ? "interrupted" : "not_run";
                batch.FinishedAt = DateTimeOffset.UtcNow;
                foreach (var item in batch.Items.Where(i => i.Status is "queued" or "running"))
                    item.Status = item.Status == "running" ? "interrupted" : "cancelled";
            }
            if (state.Workspace.Environments.Count == 0)
            {
                state.Workspace.Environments.Add(settings.CreateDefaultEnvironment());
                changed = true;
            }
            return changed;
        }, ct, shouldCommit: changed => changed, scope: WriteScope.Startup);
        // 普通启动保留空目录。只有显式指定 OpenApiPath 时才导入一次。
        if (catalog != null && await store.CanImportInitialCatalogAsync())
        {
            using var doc = await catalog.LoadAsync(ct);
            try
            {
                await store.WriteAsync(state => TestPilotOpenApiImporter.Import(state.Workspace, doc.RootElement), ct);
            }
            catch (MissingAttachmentException ex)
            {
                logger?.LogError(ex, "工作区附件缺失，已回滚初始接口导入。恢复附件后重启服务可重试。");
            }
        }
    }
}
