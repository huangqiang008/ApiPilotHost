namespace TestPilot.Api.Repositories;

internal interface IPlanningRepository
{
    Task<TestPilotWorkspace> ReadPlanningAsync(CancellationToken ct, string? planId = null);
    Task<T> WriteAsync<T>(Func<TestPilotState, T> write, CancellationToken ct);
}
