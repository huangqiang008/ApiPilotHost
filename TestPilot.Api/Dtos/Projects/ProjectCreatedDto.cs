namespace TestPilot.Api.Dtos.Projects;

public sealed record ProjectCreatedDto(string Id, string Name, WorkspaceDto Workspace);
