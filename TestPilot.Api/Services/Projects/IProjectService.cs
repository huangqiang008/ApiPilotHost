namespace TestPilot.Api.Services.Projects;

public interface IProjectService
{
    Task<WorkspaceDto> GetWorkspaceAsync(CancellationToken ct, bool compact = false, string? projectId = null);
    Task<DirectoryDto> GetDirectoryAsync(DirectoryRequest request, CancellationToken ct);
    Task<List<TestPilotProjectSummary>> GetProjectsAsync(CancellationToken ct);
    Task<ProjectCreatedDto> CreateProjectAsync(TestPilotCreateProjectRequest request, CancellationToken cancellationToken);
    Task UpdateProjectAsync(string id, TestPilotCreateProjectRequest request, CancellationToken cancellationToken);
    Task DeleteProjectAsync(string id, CancellationToken cancellationToken);
}
