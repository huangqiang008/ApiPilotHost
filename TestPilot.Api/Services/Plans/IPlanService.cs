namespace TestPilot.Api.Services.Plans;

public interface IPlanService
{
    Task<PlanValidationDto?> ValidateAsync(string id, CancellationToken ct, string projectId, List<string>? dataRowIds = null);
}
