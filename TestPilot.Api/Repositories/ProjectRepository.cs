namespace TestPilot.Api.Repositories;

internal sealed class ProjectRepository(TestPilotStore store) : IProjectRepository
{
    public Task<TestPilotProject> ReadProjectAsync(string? id, CancellationToken ct) => store.ReadProjectAsync(id, ct);
    public Task<List<TestPilotProjectSummary>> ProjectSummariesAsync(CancellationToken ct) => store.ProjectSummariesAsync(ct);
    public Task<TestPilotWorkspace> ReadDashboardAsync(CancellationToken ct, bool compact, string? projectId) =>
        store.ReadDashboardAsync(ct, compact, projectId);
    public Task<DirectoryDto> ReadDirectoryAsync(DirectoryRequest request, CancellationToken ct) =>
        store.ReadDirectoryAsync(request, ct);

    public Task<T> WriteAsync<T>(Func<TestPilotState, T> write, CancellationToken ct, string? projectId = null, bool preview = false) =>
        store.WriteAsync(write, ct, shouldCommit: _ => !preview, projectId: projectId, touchWorkspace: projectId != null);
}
