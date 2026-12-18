namespace TestPilot.Api.Requests.Environments;

public sealed class SaveEnvironmentRequest
{
    public string Name { get; init; } = "";
    public string BaseUrl { get; init; } = "";
    public Dictionary<string, string> Headers { get; init; } = new();
    public Dictionary<string, string> Variables { get; init; } = new();
    public List<RoleCredentialRequest> RoleCredentials { get; init; } = new();
}
