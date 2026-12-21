using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class EnvironmentController(IEnvironmentService service) : ApiControllerBase
{
    [HttpPost("environments/check-signing")]
    public Task<Dictionary<string, string>> CheckSigning([FromBody] CheckSigningRequest request, CancellationToken ct) =>
        service.CheckSigningAsync(request, ct);

    [HttpPut("environments/{id}")]
    public Task<EnvironmentDto> UpsertEnvironment(string id, [FromBody] SaveEnvironmentRequest request,
        [FromQuery] EnvironmentQuery query, CancellationToken ct) => service.SaveAsync(id, request, query, ct);

    [HttpPost("environments/{id}/test-login")]
    public Task<LoginTestDto> TestLogin(string id, [FromBody] SaveEnvironmentRequest request,
        [FromQuery] EnvironmentQuery query, [FromQuery] string? role, CancellationToken ct) =>
        service.TestLoginAsync(id, request, query, role, ct);
}
