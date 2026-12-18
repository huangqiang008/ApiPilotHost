namespace TestPilot.Api.Dtos.Results;

public sealed record CoverageDto(string ProjectId, int ApiCount, int PlanCount, int SuiteCount, int DesignedApiCount,
    int PassedApiCount, int PendingParameters, int ManualSteps, int ReadyPlans, List<PlanCoverageDto> Plans,
    IEnumerable<ApiCoverageDto> Apis);
