namespace TestPilot.Api.Services.Preparations;

public interface IPreparationService
{
    Task<object> ReuseAsync(string projectId, CancellationToken ct);
    Task<ReusePreview> UpdateReuseAsync(ReuseRequest request, CancellationToken ct);
    Task<PreparationOverviewDto> PreparationsAsync(CancellationToken ct, string projectId);
    Task<PreparationOverviewDto> SavePreparationsAsync(TestPilotPreparationBatchRequest request, CancellationToken ct);
    Task<PreparationDto?> PreparationAsync(string id, CancellationToken ct, string projectId);
    Task<PreparationDto> SavePreparationAsync(string id, TestPilotPreparationRequest request, CancellationToken ct);
}
