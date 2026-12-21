using System.Text.Json.Serialization;
using System.Text.Json;

namespace TestPilot.Api.Dtos.Projects;

public sealed record WorkspaceDto(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EnvironmentRevision,
    int Version,
    DateTimeOffset UpdatedAt,
    List<TestPilotOperation> Apis,
    List<EnvironmentDto> Environments,
    List<TestPilotPlan> Plans,
    List<TestPilotGeneration> Generations,
    List<TestPilotRun> Runs,
    List<TestPilotLatestResult> LatestResults,
    List<TestPilotSuite> Suites,
    List<TestPilotSuiteRun> SuiteRuns,
    TestPilotScanChanges? LastScan,
    List<TestPilotExecution> Executions,
    JsonElement Schemas,
    bool ApiCatalogInitialized,
    string ProjectId)
{
    internal static WorkspaceDto From(TestPilotWorkspace source) => new(
        source.EnvironmentRevision,
        source.Version,
        source.UpdatedAt,
        source.Apis,
        source.Environments.Select(EnvironmentDto.From).ToList(),
        source.Plans,
        source.Generations,
        source.Runs,
        source.LatestResults,
        source.Suites,
        source.SuiteRuns,
        source.LastScan,
        source.Executions,
        source.Schemas,
        source.ApiCatalogInitialized,
        source.ProjectId);
}
