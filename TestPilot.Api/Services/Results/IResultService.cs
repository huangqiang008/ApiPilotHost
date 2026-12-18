namespace TestPilot.Api.Services.Results;

public interface IResultService
{
    Task<RunDto?> GetRunAsync(string id, CancellationToken ct, string? projectId = null);
    Task<byte[]?> ReportAsync(string id, string format, CancellationToken ct);
    Task<ResultOverviewDto> ResultOverviewAsync(CancellationToken ct);
    Task<CoverageDto> GetOverviewAsync(CancellationToken ct);
}
