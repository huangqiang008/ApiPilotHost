namespace TestPilot.Api.Dtos.Preparations;

public sealed record PreparationDto(string ProjectId, TestPilotPlan Plan, string Revision, string ExecutionRevision,
    string EnvironmentRevision, IEnumerable<PreparationEnvironmentDto> Environments, long MaxFileBytes,
    long MaxPreparationBytes, Dictionary<string, string> InheritedHeaders, List<string> Unsupported, List<string> Errors,
    IEnumerable<TestPilotOperation> ReferencedApis);
