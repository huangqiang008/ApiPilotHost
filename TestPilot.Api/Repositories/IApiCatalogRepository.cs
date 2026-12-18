namespace TestPilot.Api.Repositories;

internal interface IApiCatalogRepository
{
    Task<string?> SourcePathAsync(CancellationToken ct);
    Task<List<TestPilotOperation>> ReadApisAsync(CancellationToken ct);
    Task<TestPilotOperation?> ReadApiAsync(string id, CancellationToken ct);
}
