namespace TestPilot.Api.Services.Environments;

public interface IEnvironmentService
{
    Task<Dictionary<string, string>> CheckSigningAsync(CheckSigningRequest input, CancellationToken ct);
    Task<EnvironmentDto> SaveAsync(string id, SaveEnvironmentRequest input, EnvironmentQuery query, CancellationToken cancellationToken);
    Task<LoginTestDto> TestLoginAsync(string id, SaveEnvironmentRequest input, EnvironmentQuery query, string? role, CancellationToken ct);
}
