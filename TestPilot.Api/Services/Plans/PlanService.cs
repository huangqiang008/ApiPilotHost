namespace TestPilot.Api.Services.Plans;

internal sealed class PlanService(IPlanningRepository store) : IPlanService
{
    public async Task<PlanValidationDto?> ValidateAsync(string id, CancellationToken ct, string projectId, List<string>? dataRowIds = null)
    {
        var workspace = await store.ReadPlanningAsync(ct, projectId, id);
        var plan = workspace.Plans.FirstOrDefault();
        if (plan is null) return null;
        var check = new TestPilotRunner.Preflight(plan, workspace, dataRowIds);
        var environment = workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId);
        return new(workspace.ProjectId, id, plan.Name, plan.EnvironmentId, environment?.BaseUrl,
            TestPilotExecutions.SingleRevision(workspace, plan, dataRowIds), check.Errors.Count == 0, check.Errors,
            check.Scope, check.Groups.Sum(g => g.Plan.Steps.Count));
    }
}
