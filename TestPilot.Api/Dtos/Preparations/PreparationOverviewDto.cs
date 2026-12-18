namespace TestPilot.Api.Dtos.Preparations;

public sealed record PreparationOverviewDto(string ProjectId, string EnvironmentRevision, IEnumerable<EnvironmentOptionDto> Environments,
    long MaxFileBytes, long MaxPreparationBytes, IEnumerable<PreparationItemDto> Items);
