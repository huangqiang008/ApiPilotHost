namespace TestPilot.Api.Services.Initialization;

internal sealed class WorkspaceInitializer(TestPilotStore store, TestPilotRuntimeSettings settings, ITestPilotOpenApiSource? catalog = null)
{
    public async Task InitializeAsync(CancellationToken ct)
    {
        await store.WriteAsync(state =>
        {
            // 重启后内存中的任务已丢失，远端操作却可能已经生效。只标记中断，避免自动重试造成重复写入。
            var changed = false;
            foreach (var execution in state.Projects.SelectMany(p => p.Workspace.Executions).Where(e => e.Status == "running"))
            { changed = true; execution.Status = "interrupted"; execution.Error = "服务重启，原执行已中断，请检查远端状态后重测。"; execution.FinishedAt = DateTimeOffset.UtcNow; }
            foreach (var batch in state.Projects.SelectMany(p => p.Workspace.SuiteRuns).Where(b => b.Status == "running"))
            {
                changed = true;
                batch.Status = "interrupted";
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
        }, ct, shouldCommit: changed => changed);
        // 普通启动保留空目录。只有显式指定 OpenApiPath 时才导入一次。
        if (catalog != null && await store.CanImportInitialCatalogAsync())
        {
            using var doc = await catalog.LoadAsync(ct);
            await store.WriteAsync(state => TestPilotOpenApiImporter.Import(state.Workspace, doc.RootElement), ct);
        }
    }
}
