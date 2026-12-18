namespace TestPilot.Api.Services.Cleanup;

internal sealed class CleanupService(TestPilotExecutions tasks) : ICleanupService
{
    public async Task<CleanupDto> CleanupAsync(TestPilotCleanupRequest request, CancellationToken ct)
    {
        try { return await tasks.CleanupAsync(request, ct); }
        catch (ArgumentException e) { throw new BusinessException(FailureKind.Invalid, e.Message); }
        catch (InvalidOperationException e) { throw new BusinessException(FailureKind.Conflict, e.Message); }
    }
}
