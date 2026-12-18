namespace TestPilot.Api.Repositories;

internal interface IApiCatalogRepository
{
    Task<string?> SourcePathAsync(CancellationToken ct, string projectId);
    Task<List<TestPilotOperation>> ReadApisAsync(CancellationToken ct, string projectId);
    Task<TestPilotOperation?> ReadApiAsync(string id, CancellationToken ct, string projectId);
}
