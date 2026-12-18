namespace TestPilot.Api.Requests.Environments;

public sealed class EnvironmentQuery
{
    public string? ProjectId { get; init; }
    public string? Revision { get; init; }
}
