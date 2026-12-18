namespace TestPilot.Api.Repositories;

internal interface IResultRepository
{
    Task<TestPilotRun?> ReadRunAsync(string id, CancellationToken ct, string projectId);
    Task<TestPilotWorkspace> ReadResultsAsync(CancellationToken ct, string projectId, bool includeSteps = false);
}
