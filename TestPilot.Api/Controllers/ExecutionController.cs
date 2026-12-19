using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class ExecutionController(IExecutionService service) : ApiControllerBase
{
    [HttpPost("apis/debug")]
    [RequestSizeLimit(TestPilotUploadLimits.MaxPreparationBytes)]
    public Task<TestPilotStepResult> DebugApi([FromBody] ApiDebugRequest request, CancellationToken ct) =>
        service.DebugAsync(request, ct);

    [HttpPost("executions")]
    public Task<ExecutionDto> StartExecution([FromBody] TestPilotExecutionRequest request, CancellationToken ct) =>
        service.StartAsync(request, ct);

    [HttpGet("executions/batch-preparation")]
    public Task<BatchPreparationDto> BatchPreparation(CancellationToken ct, [FromQuery] string projectId) => service.BatchPreparationAsync(ct, projectId);

    [HttpPost("executions/batch-check")]
    public Task<BatchPreparationDto> CheckBatch([FromBody] TestPilotExecutionRequest request, CancellationToken ct) =>
        service.CheckBatchAsync(request, ct);

    [HttpGet("executions/{id}")]
    public async Task<ActionResult<ExecutionDto>> GetExecution(string id, CancellationToken ct, [FromQuery] string projectId) =>
        await service.GetAsync(id, ct, projectId) is { } result ? Ok(result) : NotFound();

    [HttpPost("executions/{id}/stop")]
    public async Task<IActionResult> StopExecution(string id, CancellationToken ct, [FromQuery] string projectId)
    {
        if (await service.StopAsync(id, ct, projectId)) return NoContent();
        return await service.GetAsync(id, ct, projectId) is null ? NotFound() : Conflict(new ErrorDto("任务已结束或正在停止。"));
    }
}
