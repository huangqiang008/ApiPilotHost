namespace TestPilot.Api.Dtos.Executions;

public sealed record ExecutionDto(
    bool PersistencePending,
    string Id,
    string ProjectId,
    string Kind,
    string TargetId,
    string Name,
    string Status,
    string? Error,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    TestPilotRun? Run,
    TestPilotSuiteRun? SuiteRun)
{
    internal static ExecutionDto From(TestPilotExecution source) => new(
        source.PersistencePending,
        source.Id,
        source.ProjectId,
        source.Kind,
        source.TargetId,
        source.Name,
        source.Status,
        source.Error,
        source.StartedAt,
        source.FinishedAt,
        source.Run,
        source.SuiteRun);
}
