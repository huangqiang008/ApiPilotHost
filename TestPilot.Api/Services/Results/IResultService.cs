namespace TestPilot.Api.Services.Results;

public interface IResultService
{
    Task<List<TestPilotSuiteRun>> BatchesAsync(CancellationToken ct, string projectId);
    Task<CoverageDetails?> CoverageAsync(string id, CancellationToken ct, string projectId);
    Task<RunDto?> GetRunAsync(string id, CancellationToken ct, string projectId);
    Task<byte[]?> ReportAsync(string id, string format, CancellationToken ct, string projectId);
    Task<ResultOverviewDto> ResultOverviewAsync(CancellationToken ct, string projectId);
    Task<CoverageDto> GetOverviewAsync(CancellationToken ct, string projectId);
}
