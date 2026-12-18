namespace TestPilot.Api.Dtos.Environments;

public sealed record EnvironmentDto(
    string Id,
    string Name,
    string BaseUrl,
    Dictionary<string, string> Headers,
    Dictionary<string, string> Variables,
    List<TestPilotRoleCredential> RoleCredentials)
{
    internal static EnvironmentDto From(TestPilotEnvironment source) => new(
        source.Id,
        source.Name,
        source.BaseUrl,
        source.Headers,
        source.Variables,
        source.RoleCredentials);
}
