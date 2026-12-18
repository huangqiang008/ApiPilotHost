namespace TestPilot.Api.Repositories;

internal sealed class McpRepository(TestPilotStore store) : IMcpRepository
{
    public Task<bool> IsEnabledAsync(CancellationToken ct) => store.McpEnabledAsync(ct);
    public Task<bool> SetEnabledAsync(bool enabled, CancellationToken ct) =>
        store.WriteAsync(state => state.McpEnabled = enabled, ct, touchWorkspace: false);
}
