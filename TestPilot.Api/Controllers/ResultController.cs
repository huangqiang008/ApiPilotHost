using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class ResultController(IResultService service) : ApiControllerBase
{
    [HttpGet("results/batches")]
    public Task<List<TestPilotSuiteRun>> Batches(CancellationToken ct, [FromQuery] string projectId) =>
        service.BatchesAsync(ct, projectId);

    [HttpGet("results/batches/{id}/coverage")]
    public async Task<IActionResult> Coverage(string id, CancellationToken ct, [FromQuery] string projectId) =>
        await service.CoverageAsync(id, ct, projectId) is { } details ? Ok(details) : NotFound();

    [HttpGet("runs/{id}")]
    public async Task<IActionResult> GetRun(string id, CancellationToken ct, [FromQuery] string projectId) =>
        await service.GetRunAsync(id, ct, projectId) is { } run ? Ok(run) : NotFound();

    [HttpGet("runs/{id}/report")]
    public async Task<IActionResult> Report(string id, [FromQuery] string format, CancellationToken ct, [FromQuery] string projectId) =>
        await service.ReportAsync(id, format, ct, projectId) is { } report
            ? File(report, "text/html; charset=utf-8", "testpilot-report.html") : NotFound();

    [HttpGet("results/overview")]
    public Task<ResultOverviewDto> ResultOverview(CancellationToken ct, [FromQuery] string projectId) => service.ResultOverviewAsync(ct, projectId);

    [HttpGet("overview")]
    public Task<CoverageDto> GetOverview(CancellationToken ct, [FromQuery] string projectId) => service.GetOverviewAsync(ct, projectId);
}
