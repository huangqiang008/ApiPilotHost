using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class ExecutionController(IExecutionService service) : ApiControllerBase
{
    [HttpPost("executions")]
    public Task<ExecutionDto> StartExecution([FromBody] TestPilotExecutionRequest request, CancellationToken ct) =>
        service.StartAsync(request, ct);

    [HttpGet("executions/batch-preparation")]
    public Task<BatchPreparationDto> BatchPreparation(CancellationToken ct) => service.BatchPreparationAsync(ct);

    [HttpGet("executions/{id}")]
    public async Task<ActionResult<ExecutionDto>> GetExecution(string id, CancellationToken ct) =>
        await service.GetAsync(id, ct) is { } result ? Ok(result) : NotFound();

    [HttpPost("executions/{id}/stop")]
    public async Task<IActionResult> StopExecution(string id, CancellationToken ct)
    {
        if (await service.StopAsync(id, ct)) return NoContent();
        return await service.GetAsync(id, ct) is null ? NotFound() : Conflict(new ErrorDto("任务已结束或正在停止。"));
    }
}
