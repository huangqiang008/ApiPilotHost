using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

namespace TestPilot.Api.Controllers;

public sealed class McpController(IMcpService service, IMcpConfigurationService configuration) : ApiControllerBase
{
    [HttpPost("mcp")]
    [RequestSizeLimit(2_000_000)]
    public async Task<IActionResult> Mcp([FromBody] JsonElement request, CancellationToken ct)
    {
        if (!await configuration.IsEnabledAsync(ct))
            return Unauthorized();
        var response = await service.HandleAsync(request, ct);
        return response is null ? Accepted() : new JsonResult(response);
    }
}
