namespace TestPilot.Api.Dtos.Results;

public sealed record PlanCoverageDto(string Id, string Name, string Category, int Steps, int PendingParameters, int DataRows,
    int EnabledDataRows, int ManualSteps, List<string> Errors, LatestRunDto? LatestRun);
