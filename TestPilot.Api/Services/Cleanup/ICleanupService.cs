namespace TestPilot.Api.Services.Cleanup;

public interface ICleanupService
{
    Task<CleanupDto> CleanupAsync(TestPilotCleanupRequest request, CancellationToken ct);
}
