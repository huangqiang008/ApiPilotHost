using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class ProjectController(IProjectService service) : ApiControllerBase
{
    [HttpGet("workspace")]
    public Task<WorkspaceDto> GetWorkspace(CancellationToken ct) => service.GetWorkspaceAsync(ct);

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

    [HttpPut("projects/{id}/activate")]
    public async Task<IActionResult> ActivateProject(string id, CancellationToken ct)
    {
        await service.ActivateProjectAsync(id, ct);
        return NoContent();
    }
}
