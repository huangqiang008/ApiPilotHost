namespace TestPilot.Api.Dtos.Executions;

public sealed record BatchItemDto(string PlanId, string Name, string Category, int Steps, string Environment, List<string> Errors);
