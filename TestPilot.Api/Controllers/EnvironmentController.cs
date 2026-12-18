using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class EnvironmentController(IEnvironmentService service) : ApiControllerBase
{
    [HttpPut("environments/{id}")]
    public Task<EnvironmentDto> UpsertEnvironment(string id, [FromBody] SaveEnvironmentRequest request,
        [FromQuery] EnvironmentQuery query, CancellationToken ct) => service.SaveAsync(id, request, query, ct);
}
