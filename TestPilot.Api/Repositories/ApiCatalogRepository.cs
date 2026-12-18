namespace TestPilot.Api.Repositories;

internal sealed class ApiCatalogRepository(TestPilotStore store) : IApiCatalogRepository
{
    public Task<string?> SourcePathAsync(CancellationToken ct, string projectId) => store.SourcePathAsync(ct, projectId);
    public Task<List<TestPilotOperation>> ReadApisAsync(CancellationToken ct, string projectId) => store.ReadApisAsync(ct, projectId);
    public Task<TestPilotOperation?> ReadApiAsync(string id, CancellationToken ct, string projectId) => store.ReadApiAsync(id, ct, projectId);
}
