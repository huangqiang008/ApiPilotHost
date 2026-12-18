namespace TestPilot.Api.Services.Preparations;

public interface IPreparationService
{
    Task<PreparationOverviewDto> PreparationsAsync(CancellationToken ct);
    Task<PreparationOverviewDto> SavePreparationsAsync(TestPilotPreparationBatchRequest request, CancellationToken ct);
    Task<PreparationDto?> PreparationAsync(string id, CancellationToken ct);
    Task<PreparationDto> SavePreparationAsync(string id, TestPilotPreparationRequest request, CancellationToken ct);
}
