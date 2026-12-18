namespace TestPilot.Api.Dtos.Results;

public sealed record ApiCoverageDto(string Id, string Name, bool Designed, bool Passed);
