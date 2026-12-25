using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class PreparationController(IPreparationService service) : ApiControllerBase
{
    [HttpGet("reuse")]
    public Task<object> Reuse([FromQuery] string projectId, CancellationToken ct) => service.ReuseAsync(projectId, ct);

    [HttpPost("reuse")]
    public Task<ReusePreview> ChangeReuse([FromBody] ReuseRequest request, CancellationToken ct) =>
        service.UpdateReuseAsync(request, ct);

    [HttpGet("preparations")]
    public Task<PreparationOverviewDto> Preparations(CancellationToken ct, [FromQuery] string projectId) => service.PreparationsAsync(ct, projectId);

    [HttpPut("preparations")]
    [RequestSizeLimit(TestPilotUploadLimits.MaxPreparationBytes)]
    public Task<PreparationOverviewDto> SavePreparations([FromBody] TestPilotPreparationBatchRequest request, CancellationToken ct) =>
        service.SavePreparationsAsync(request, ct);

    [HttpGet("plans/{id}/preparation")]
    public async Task<ActionResult<PreparationDto>> Preparation(string id, CancellationToken ct, [FromQuery] string projectId) =>
        await service.PreparationAsync(id, ct, projectId) is { } result ? Ok(result) : NotFound();

    [HttpPut("plans/{id}/preparation")]
    [RequestSizeLimit(TestPilotUploadLimits.MaxPreparationBytes)]
    public Task<PreparationDto> SavePreparation(string id, [FromBody] TestPilotPreparationRequest request, CancellationToken ct) =>
        service.SavePreparationAsync(id, request, ct);
}
