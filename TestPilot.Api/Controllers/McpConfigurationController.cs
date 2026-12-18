using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class McpConfigurationController(IMcpConfigurationService service) : ApiControllerBase
{
    [HttpGet("mcp/config")]
    public async Task<McpStatusDto> GetMcpConfiguration(CancellationToken ct)
    {
        var signedIn = User.Identity?.IsAuthenticated == true;
        return new(await service.IsEnabledAsync(ct), service.GetEndpoint(HttpContext.Connection), signedIn, signedIn);
    }

    [HttpPut("mcp/config")]
    public Task<McpConfigurationDto> UpdateMcpConfiguration([FromBody] TestPilotMcpConfigurationRequest request, CancellationToken ct) =>
        service.UpdateAsync(request, HttpContext.Connection, ct);
}
