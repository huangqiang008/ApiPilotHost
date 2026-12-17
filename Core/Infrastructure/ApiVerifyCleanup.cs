namespace FarmPaperlessService.ApiVerify;

internal static class ApiVerifyCleanup
{
    /// <summary>在工作区写入副本上清理接口、计划或报告。先核对范围和关联任务，再修改相应集合。</summary>
    internal static object Apply(ApiVerifyWorkspace workspace, ApiVerifyCleanupRequest request, IReadOnlyList<ApiVerifyExecution> active)
    {
        if (request.ProjectId != workspace.ProjectId) throw new InvalidOperationException("当前项目已切换，请刷新后重新选择。");
        if (request.Kind is not ("apis" or "plans" or "runs") || request.Ids is null || request.GenerationIds is null ||
            request.Ids.Count > 5000 || request.GenerationIds.Count > 5000 || request.Ids.Any(string.IsNullOrWhiteSpace) || request.GenerationIds.Any(string.IsNullOrWhiteSpace) ||
            request.All && (request.Ids.Count > 0 || request.GenerationIds.Count > 0) ||
            !request.All && request.Ids.Count == 0 && request.GenerationIds.Count == 0 || request.Kind != "plans" && request.GenerationIds.Count > 0)
            throw new ArgumentException("请选择要删除的接口、计划或执行记录；清空全部时不能同时指定条目。");
        var ids = request.Ids.ToHashSet(StringComparer.Ordinal);
        var generations = request.GenerationIds.ToHashSet(StringComparer.Ordinal);
        var tasks = active.Where(e => e.ProjectId == workspace.ProjectId).ToList();
        if (request.Kind == "apis")
        {
            if (request.All) ids.UnionWith(workspace.Apis.Select(a => a.Id));
            if (!ids.IsSubsetOf(workspace.Apis.Select(a => a.Id)))
                throw new InvalidOperationException("部分接口已变化，请刷新后重新选择。");
            // 移除目录项前先用现有定义补齐计划快照，保留已保存步骤所依赖的接口和模型。
            foreach (var plan in workspace.Plans) ApiVerifyPlanSnapshot.Ensure(plan, workspace);
            var removed = workspace.Apis.RemoveAll(a => ids.Contains(a.Id));
            if (request.All) workspace.Schemas = System.Text.Json.JsonSerializer.SerializeToElement(new { });
            // 即使最后一个接口已删除，也要保留初始化标记，否则服务重启会重新导入默认目录。
            workspace.ApiCatalogInitialized = true;
            return new { deleted = removed, deletedGenerations = 0 };
        }
        if (request.Kind == "plans")
        {
            if (request.All) { ids.UnionWith(workspace.Plans.Select(p => p.Id)); generations.UnionWith(workspace.Generations.Select(g => g.Id)); }
            if (!ids.IsSubsetOf(workspace.Plans.Select(p => p.Id)) || !generations.IsSubsetOf(workspace.Generations.Select(g => g.Id)))
                throw new InvalidOperationException("部分计划或生成记录已变化，请刷新后重新选择。");
            if (workspace.Plans.Any(p => !ids.Contains(p.Id) && generations.Contains(p.GenerationId ?? "")))
                throw new InvalidOperationException("生成记录仍有关联计划，请先选中这些计划再删除。");
            // 单条任务按目标 ID 检查。临时批次还要看所有排队项，旧测试集则可从保存的计划列表中追溯。
            bool UsesPlan(ApiVerifyExecution task) => task.Kind == "plan" ? ids.Contains(task.TargetId) :
                task.SuiteRun?.Items.Any(i => ids.Contains(i.PlanId)) == true ||
                workspace.Suites.Any(s => s.Id == task.TargetId && s.PlanIds.Any(ids.Contains));
            if (tasks.Any(UsesPlan)) throw new InvalidOperationException("所选计划正在执行或排队，请等待完成或停止任务后再删除。");
            // 旧报告依赖当前计划获取分类。删除计划前补记分类，确保历史记录仍能按原分类筛选。
            var categories = workspace.Plans.Where(p => ids.Contains(p.Id)).ToDictionary(p => p.Id, p => p.Category);
            foreach (var run in workspace.Runs.Where(r => r.PlanCategory is null && categories.ContainsKey(r.PlanId))) run.PlanCategory = categories[run.PlanId] ?? "";
            var removed = workspace.Plans.RemoveAll(p => ids.Contains(p.Id));
            var removedGenerations = workspace.Generations.RemoveAll(g => generations.Contains(g.Id));
            foreach (var suite in workspace.Suites) suite.PlanIds.RemoveAll(ids.Contains);
            workspace.LatestResults.RemoveAll(r => ids.Contains(r.PlanId));
            return new { deleted = removed, deletedGenerations = removedGenerations };
        }
        if (request.All) ids.UnionWith(workspace.Runs.Select(r => r.Id));
        if (!ids.IsSubsetOf(workspace.Runs.Select(r => r.Id))) throw new InvalidOperationException("部分执行记录已变化，请刷新后重新选择。");
        if (request.All && tasks.Count > 0 || tasks.Any(e => e.Run is { } run && ids.Contains(run.Id) || e.SuiteRun?.Items.Any(i => i.RunId is { } id && ids.Contains(id)) == true) ||
            workspace.Runs.Any(r => ids.Contains(r.Id) && r.Status == "running" && tasks.Any(e => e.TargetId == r.PlanId || e.SuiteRun?.Items.Any(i => i.PlanId == r.PlanId) == true)))
            throw new InvalidOperationException("所选记录仍属于正在执行的任务，请等待完成或停止任务后再清理。");
        var deleted = workspace.Runs.RemoveAll(r => ids.Contains(r.Id));
        // 显式删除与自动裁剪的含义不同。移除对应摘要和任务副本后，总览才能回退到保留的较早报告。
        workspace.LatestResults.RemoveAll(r => request.All || r.RunId is { } id && ids.Contains(id));
        workspace.Executions.RemoveAll(e => request.All || e.Kind == "plan" && e.Run is { } run && ids.Contains(run.Id));
        foreach (var execution in workspace.Executions)
        {
            if (execution.Run is { } run && ids.Contains(run.Id)) execution.Run = null;
            if (execution.SuiteRun is { } batch) ClearLinks(batch);
        }
        if (request.All) workspace.SuiteRuns.Clear();
        else foreach (var batch in workspace.SuiteRuns) ClearLinks(batch);
        return new { deleted, deletedGenerations = 0 };

        // 单独删除报告时保留批次及各项状态，只移除指向已删报告的链接。
        void ClearLinks(ApiVerifySuiteRun batch)
        {
            foreach (var item in batch.Items.Where(i => i.RunId is { } id && ids.Contains(id))) item.RunId = null;
        }
    }
}
