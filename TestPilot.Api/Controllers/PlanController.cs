using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class PlanController(IPlanService service) : ApiControllerBase
{
    [HttpPost("plans/{id}/validate")]
    public async Task<ActionResult<PlanValidationDto>> ValidatePlan(string id, CancellationToken ct, [FromQuery] string projectId,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] List<string>? dataRowIds = null) =>
        await service.ValidateAsync(id, ct, projectId, dataRowIds) is { } result ? Ok(result) : NotFound();
}
