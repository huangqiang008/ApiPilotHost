namespace TestPilot.Api.Repositories;

internal sealed class PlanningRepository(TestPilotStore store) : IPlanningRepository
{
    public Task<TestPilotWorkspace> ReadPlanningAsync(CancellationToken ct, string? planId = null) =>
        store.ReadPlanningAsync(ct, planId);

    public Task<T> WriteAsync<T>(Func<TestPilotState, T> write, CancellationToken ct) =>
        store.WriteAsync(write, ct);
}
