namespace TestPilot.Api.Services.Executions;

internal sealed class ExecutionService(IPlanningRepository store, TestPilotExecutions tasks, TestPilotRunner runner) : IExecutionService
{
    public Task<TestPilotStepResult> DebugAsync(ApiDebugRequest request, CancellationToken ct) =>
        runner.TryApiAsync(request, ct);

    public async Task<ExecutionDto> StartAsync(TestPilotExecutionRequest request, CancellationToken ct)
    {
        if (request.Kind is not ("plan" or "batch")) throw new BusinessException(FailureKind.Invalid, "请选择单条或批量执行计划。");
        try { return ExecutionDto.From(await tasks.StartAsync(request, ct)); }
        catch (TestPilotExecutions.Conflict e) { throw new BusinessException(FailureKind.Conflict, e.Message); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        { throw new BusinessException(FailureKind.Invalid, e.Message); }
    }

    public async Task<BatchPreparationDto> BatchPreparationAsync(CancellationToken ct, string projectId)
    {
        var workspace = await store.ReadPlanningAsync(ct, projectId);
        return new(workspace.ProjectId, TestPilotExecutions.BatchRevision(workspace),
            workspace.Plans.Select(plan => new BatchItemDto(plan.Id, plan.Name, plan.Category, plan.Steps.Count,
                workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId) is { } env ? env.Name + " · " + env.BaseUrl : "未配置环境",
                TestPilotRunner.ValidateForExecution(plan, workspace))));
    }

    public async Task<ExecutionDto?> GetAsync(string id, CancellationToken ct, string projectId) =>
        await tasks.GetAsync(id, ct, projectId) is { } task ? ExecutionDto.From(task) : null;

    public Task<bool> StopAsync(string id, CancellationToken ct, string projectId) => tasks.StopAsync(id, ct, projectId);
}
