using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class RegressionController(IRegressionService service) : ApiControllerBase
{
    [HttpPost("regression/query")]
    public Task<object> Query(RegressionRequest request, CancellationToken ct) => service.QueryAsync(request, ct);

    [HttpPost("regression/cleanup")]
    public Task<object> Cleanup(CleanupRequest request, CancellationToken ct) => service.CleanupAsync(request, ct);
}
