namespace TestPilot.Api.Services.Executions;

public interface IExecutionService
{
    Task<ExecutionDto> StartAsync(TestPilotExecutionRequest request, CancellationToken ct);
    Task<BatchPreparationDto> BatchPreparationAsync(CancellationToken ct);
    Task<ExecutionDto?> GetAsync(string id, CancellationToken ct);
    Task<bool> StopAsync(string id, CancellationToken ct);
}
