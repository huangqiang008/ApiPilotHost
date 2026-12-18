namespace TestPilot.Api.Repositories;

internal sealed class ApiCatalogRepository(TestPilotStore store) : IApiCatalogRepository
{
    public Task<string?> SourcePathAsync(CancellationToken ct) => store.SourcePathAsync(ct);
    public Task<List<TestPilotOperation>> ReadApisAsync(CancellationToken ct) => store.ReadApisAsync(ct);
    public Task<TestPilotOperation?> ReadApiAsync(string id, CancellationToken ct) => store.ReadApiAsync(id, ct);
}
