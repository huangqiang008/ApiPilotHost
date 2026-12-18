namespace TestPilot.Api.Services.Mcp;

public interface IMcpConfigurationService
{
    string GetEndpoint(ConnectionInfo connection);
    Task<bool> IsEnabledAsync(CancellationToken ct);
    Task<McpConfigurationDto> UpdateAsync(TestPilotMcpConfigurationRequest request, ConnectionInfo connection, CancellationToken ct);
}
