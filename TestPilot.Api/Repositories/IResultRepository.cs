namespace TestPilot.Api.Repositories;

internal interface IResultRepository
{
    Task<TestPilotRun?> ReadRunAsync(string id, CancellationToken ct, string? projectId = null);
    Task<TestPilotWorkspace> ReadResultsAsync(CancellationToken ct, bool includeSteps = false);
}
