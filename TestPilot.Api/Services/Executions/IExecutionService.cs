namespace TestPilot.Api.Services.Executions;

public interface IExecutionService
{
    Task<TestPilotStepResult> DebugAsync(ApiDebugRequest request, CancellationToken ct);
    Task<ExecutionDto> StartAsync(TestPilotExecutionRequest request, CancellationToken ct);
    Task<BatchPreparationDto> BatchPreparationAsync(CancellationToken ct, string projectId);
    Task<BatchPreparationDto> CheckBatchAsync(TestPilotExecutionRequest request, CancellationToken ct);
    Task<ExecutionDto?> GetAsync(string id, CancellationToken ct, string projectId);
    Task<bool> StopAsync(string id, CancellationToken ct, string projectId);
}
