namespace TestPilot.Api.Dtos.Executions;

public sealed record BatchItemDto(string PlanId, string Name, string Category, int Steps, string Environment, List<string> Errors, List<BatchGroupDto>? DataRows = null);
public sealed record BatchGroupDto(string Id, string Name, List<string> Errors);
