using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class ProjectController(IProjectService service) : ApiControllerBase
{
    [HttpGet("workspace")]
    public Task<WorkspaceDto> GetWorkspace(CancellationToken ct, [FromQuery] bool compact = false, [FromQuery] string? projectId = null) =>
        service.GetWorkspaceAsync(ct, compact, projectId);

    [HttpGet("directory")]
    public Task<DirectoryDto> GetDirectory([FromQuery] DirectoryRequest request, CancellationToken ct) =>
        service.GetDirectoryAsync(request, ct);

    [HttpGet("projects")]
    public Task<List<TestPilotProjectSummary>> GetProjects(CancellationToken ct) => service.GetProjectsAsync(ct);

    [HttpPost("projects")]
    public Task<ProjectCreatedDto> CreateProject([FromBody] TestPilotCreateProjectRequest request, CancellationToken ct) =>
        service.CreateProjectAsync(request, ct);

    [HttpPut("projects/{id}")]
    public async Task<IActionResult> UpdateProject(string id, [FromBody] TestPilotCreateProjectRequest request, CancellationToken ct)
    {
        await service.UpdateProjectAsync(id, request, ct);
        return NoContent();
    }

    [HttpDelete("projects/{id}")]
    public async Task<IActionResult> DeleteProject(string id, CancellationToken ct)
    {
        await service.DeleteProjectAsync(id, ct);
        return NoContent();
    }
}
