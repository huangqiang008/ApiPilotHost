using System.Text.Json.Serialization;

namespace TestPilot.Api.Dtos.Results;

public sealed record RunDto(
    List<CreatedResource> Resources, Diagnosis? Diagnosis, RunScope? Scope, Dictionary<string, int> RowCounts,
    string DetailState,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool SummaryOnly,
    List<TestPilotDataRowResult> DataRows,
    string Id,
    string PlanId,
    string PlanName,
    string? PlanCategory,
    string? EnvironmentId,
    string? EnvironmentName,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    long ElapsedMs,
    bool Passed,
    string Status,
    string? CurrentStepId,
    string? CurrentStepName,
    int TotalSteps,
    List<TestPilotStepResult> Steps,
    Dictionary<string, string> Variables)
{
    internal static RunDto From(TestPilotRun source) => new(
        source.Resources, source.Diagnosis, source.Scope, source.RowCounts,
        source.DetailState,
        source.SummaryOnly,
        source.DataRows,
        source.Id,
        source.PlanId,
        source.PlanName,
        source.PlanCategory,
        source.EnvironmentId,
        source.EnvironmentName,
        source.StartedAt,
        source.FinishedAt,
        source.ElapsedMs,
        source.Passed,
        source.Status,
        source.CurrentStepId,
        source.CurrentStepName,
        source.TotalSteps,
        source.Steps,
        source.Variables);
}
