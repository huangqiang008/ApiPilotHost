namespace TestPilot.Api.Dtos.Results;

public sealed record PlanResultDto(string PlanId, string Name, string Category, string Status, DateTimeOffset? StartedAt,
    string? RunId, string? EnvironmentName, string? EnvironmentId, bool ReportAvailable, List<string> Errors, RunScope? Scope = null, bool Stale = false, List<TestPilotDataRowResult>? DataRows = null);
