namespace TestPilot.Api.Dtos.Executions;

public sealed record BatchPreparationDto(string ProjectId, string Revision, IEnumerable<BatchItemDto> Items);
