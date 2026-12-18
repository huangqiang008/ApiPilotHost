namespace TestPilot.Api.Dtos.Preparations;

public sealed record PreparationEnvironmentDto(string Id, string Name, string BaseUrl, IEnumerable<RoleStatusDto> RoleCredentials);
