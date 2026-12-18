namespace TestPilot.Api.Repositories;

internal sealed class ResultRepository(TestPilotStore store) : IResultRepository
{
    public Task<TestPilotRun?> ReadRunAsync(string id, CancellationToken ct, string? projectId = null) =>
        store.ReadRunAsync(id, ct, projectId);
    public Task<TestPilotWorkspace> ReadResultsAsync(CancellationToken ct, bool includeSteps = false) =>
        store.ReadResultsAsync(ct, includeSteps);
}
