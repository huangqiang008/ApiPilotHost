namespace TestPilot.Api.Dtos.Plans;

public sealed record PlanValidationDto(string ProjectId, string PlanId, string Name, string EnvironmentId,
    string? BaseUrl, string Revision, bool Valid, List<string> Errors, RunScope Scope, int TotalSteps);
