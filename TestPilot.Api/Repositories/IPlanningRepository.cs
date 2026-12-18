namespace TestPilot.Api.Repositories;

internal interface IPlanningRepository
{
    Task<TestPilotWorkspace> ReadPlanningAsync(CancellationToken ct, string projectId, string? planId = null);
    Task<T> WriteWorkspaceAsync<T>(string? projectId, Func<TestPilotWorkspace, T> write, CancellationToken ct);
}
