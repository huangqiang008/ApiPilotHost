namespace TestPilot.Api.Repositories;

internal sealed class PlanningRepository(TestPilotStore store) : IPlanningRepository
{
    public Task<TestPilotWorkspace> ReadPlanningAsync(CancellationToken ct, string projectId, string? planId = null) =>
        store.ReadPlanningAsync(ct, planId, projectId);

    public Task<T> WriteWorkspaceAsync<T>(string? projectId, Func<TestPilotWorkspace, T> write, CancellationToken ct) =>
        store.WriteWorkspaceAsync(projectId, write, ct);
}
