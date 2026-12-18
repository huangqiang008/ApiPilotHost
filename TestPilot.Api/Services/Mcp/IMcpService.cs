using System.Text.Json;

namespace TestPilot.Api.Services.Mcp;

public interface IMcpService
{
    Task<JsonRpcResponse?> HandleAsync(JsonElement request, CancellationToken cancellationToken);
}
