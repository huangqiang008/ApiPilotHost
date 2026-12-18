namespace TestPilot.Api.Repositories;

internal sealed class ProjectRepository(TestPilotStore store) : IProjectRepository
{
    public Task<TestPilotProject> ReadProjectAsync(string? id, CancellationToken ct) => store.ReadProjectAsync(id, ct);
    public Task<List<TestPilotProjectSummary>> ProjectSummariesAsync(CancellationToken ct) => store.ProjectSummariesAsync(ct);
    public Task<TestPilotWorkspace> ReadDashboardAsync(CancellationToken ct) => store.ReadDashboardAsync(ct);

    public Task<T> WriteAsync<T>(Func<TestPilotState, T> write, CancellationToken ct, string? projectId = null) =>
        store.WriteAsync(write, ct, projectId: projectId);
}
