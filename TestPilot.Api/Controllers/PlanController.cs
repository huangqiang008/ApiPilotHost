using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class PlanController(IPlanService service) : ApiControllerBase
{
    [HttpPost("plans/{id}/validate")]
    public async Task<ActionResult<PlanValidationDto>> ValidatePlan(string id, CancellationToken ct) =>
        await service.ValidateAsync(id, ct) is { } result ? Ok(result) : NotFound();
}
