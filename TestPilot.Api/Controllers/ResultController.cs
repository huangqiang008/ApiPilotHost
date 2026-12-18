using Microsoft.AspNetCore.Mvc;

namespace TestPilot.Api.Controllers;

public sealed class ResultController(IResultService service) : ApiControllerBase
{
    [HttpGet("runs/{id}")]
    public async Task<IActionResult> GetRun(string id, CancellationToken ct, [FromQuery] string? projectId = null) =>
        await service.GetRunAsync(id, ct, projectId) is { } run ? Ok(run) : NotFound();

    [HttpGet("runs/{id}/report")]
    public async Task<IActionResult> Report(string id, [FromQuery] string format, CancellationToken ct) =>
        await service.ReportAsync(id, format, ct) is { } report
            ? File(report, "text/html; charset=utf-8", "testpilot-report.html") : NotFound();

    [HttpGet("results/overview")]
    public Task<ResultOverviewDto> ResultOverview(CancellationToken ct) => service.ResultOverviewAsync(ct);

    [HttpGet("overview")]
    public Task<CoverageDto> GetOverview(CancellationToken ct) => service.GetOverviewAsync(ct);
}
