using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class CleanupController(ICleanupService service) : ApiControllerBase
{
    [HttpPost("maintenance/delete")]
    public Task<CleanupDto> Cleanup([FromBody] TestPilotCleanupRequest request, CancellationToken ct) =>
        service.CleanupAsync(request, ct);
}
