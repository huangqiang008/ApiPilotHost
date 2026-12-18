namespace TestPilot.Api.Dtos.Results;

public sealed record ResultOverviewDto(string ProjectId, int Total, Dictionary<string, int> Counts, List<PlanResultDto> Items);
