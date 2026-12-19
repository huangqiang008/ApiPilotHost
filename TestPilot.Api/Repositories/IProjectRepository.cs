namespace TestPilot.Api.Repositories;

internal interface IProjectRepository
{
    Task<TestPilotProject> ReadProjectAsync(string? id, CancellationToken ct);
    Task<List<TestPilotProjectSummary>> ProjectSummariesAsync(CancellationToken ct);
    Task<TestPilotWorkspace> ReadDashboardAsync(CancellationToken ct, bool compact, string? projectId);
    Task<DirectoryDto> ReadDirectoryAsync(DirectoryRequest request, CancellationToken ct);
    Task<T> WriteAsync<T>(Func<TestPilotState, T> write, CancellationToken ct, string? projectId = null, bool preview = false);
}
