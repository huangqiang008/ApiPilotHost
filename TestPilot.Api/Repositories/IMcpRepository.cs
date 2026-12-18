namespace TestPilot.Api.Repositories;

internal interface IMcpRepository
{
    Task<bool> IsEnabledAsync(CancellationToken ct);
    Task<bool> SetEnabledAsync(bool enabled, CancellationToken ct);
}
