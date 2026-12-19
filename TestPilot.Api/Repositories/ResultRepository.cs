namespace TestPilot.Api.Repositories;

internal sealed class ResultRepository(TestPilotStore store) : IResultRepository
{
    public Task<CoverageDetails?> ReadCoverageAsync(string id, CancellationToken ct, string projectId) =>
        store.ReadCoverageAsync(id, ct, projectId);
    public Task<TestPilotRun?> ReadRunAsync(string id, CancellationToken ct, string projectId) =>
        store.ReadRunAsync(id, ct, projectId);
    public Task<TestPilotWorkspace> ReadResultsAsync(CancellationToken ct, string projectId, bool includeSteps = false) =>
        store.ReadResultsAsync(ct, projectId, includeSteps);
}
