namespace TestPilot.Api.Services.Plans;

internal sealed class PlanService(IPlanningRepository store) : IPlanService
{
    public async Task<PlanValidationDto?> ValidateAsync(string id, CancellationToken ct, string projectId)
    {
        var workspace = await store.ReadPlanningAsync(ct, projectId, id);
        var plan = workspace.Plans.FirstOrDefault();
        if (plan is null) return null;
        var errors = TestPilotRunner.ValidateForExecution(plan, workspace);
        var environment = workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId);
        return new(workspace.ProjectId, id, plan.Name, plan.EnvironmentId, environment?.BaseUrl,
            TestPilotExecutions.SingleRevision(workspace, plan), errors.Count == 0, errors);
    }
}
