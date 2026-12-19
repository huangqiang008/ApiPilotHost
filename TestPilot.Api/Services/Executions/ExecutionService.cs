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
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or BadImageFormatException or System.Text.Json.JsonException)
        { throw new BusinessException(FailureKind.Invalid, e.Message); }
    }

    public async Task<BatchPreparationDto> BatchPreparationAsync(CancellationToken ct, string projectId)
    {
        var workspace = await store.ReadPlanningAsync(ct, projectId);
        string? target = null, diagnostic = null;
        try { target = CoverageProfile.Load(projectId)?.Inspect().BaseUrl; }
        catch (Exception e) { diagnostic = e.Message; }
        return new(workspace.ProjectId, TestPilotExecutions.BatchRevision(workspace),
            workspace.Plans.Select(plan => Item(workspace, plan, new(plan, workspace))), target, diagnostic);
    }

    private static BatchItemDto Item(TestPilotWorkspace workspace, TestPilotPlan plan, TestPilotRunner.Preflight check) =>
        new(plan.Id, plan.Name, plan.Category, check.Groups.Sum(g => g.Plan.Steps.Count),
            workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId) is { } env ? env.Name + " · " + env.BaseUrl : "未配置环境",
            check.Errors, check.Groups.Where(g => g.Row != null)
                .Select(g => new BatchGroupDto(g.Row!.Id, g.Row.Name, g.Errors)).ToList());

    public async Task<BatchPreparationDto> CheckBatchAsync(TestPilotExecutionRequest request, CancellationToken ct)
    {
        var workspace = await store.ReadPlanningAsync(ct, request.ProjectId);
        if (request.Revision != TestPilotExecutions.BatchRevision(workspace))
            throw new BusinessException(FailureKind.Conflict, "计划或环境已变化，请重新检查。");
        if (request.PlanIds is not { Count: >= 1 and <= 100 } || request.PlanIds.Any(string.IsNullOrWhiteSpace) || request.PlanIds.Distinct().Count() != request.PlanIds.Count)
            throw new BusinessException(FailureKind.Invalid, "请选择 1–100 条不同计划。");
        try
        {
            var check = TestPilotSuites.Preflight.Prepare(new() { PlanIds = request.PlanIds }, workspace, request);
            return new(workspace.ProjectId, TestPilotExecutions.ConfirmedBatchRevision(workspace, request, check.Run.Coverage.Build),
                check.Plans.Select(p => Item(workspace, p.Plan, p)), check.Run.Coverage.Build?.BaseUrl);
        }
        catch (Exception e) { throw new BusinessException(FailureKind.Invalid, e.Message); }
    }

    public async Task<ExecutionDto?> GetAsync(string id, CancellationToken ct, string projectId) =>
        await tasks.GetAsync(id, ct, projectId) is { } task ? ExecutionDto.From(task) : null;

    public Task<bool> StopAsync(string id, CancellationToken ct, string projectId) => tasks.StopAsync(id, ct, projectId);
}
