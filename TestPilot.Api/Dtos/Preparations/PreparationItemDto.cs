namespace TestPilot.Api.Dtos.Preparations;

public sealed record PreparationItemDto(string PlanId, string Name, string Category, string EnvironmentId, DateTimeOffset UpdatedAt,
    string Revision, IEnumerable<TestPilotPlanParameter> Parameters, Dictionary<string, string> InheritedHeaders,
    List<string> Unsupported, List<string> Errors, List<string> PendingConfirmations);
