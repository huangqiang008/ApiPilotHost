namespace TestPilot.Api.Services.Environments;

public interface IEnvironmentService
{
    Task<EnvironmentDto> SaveAsync(string id, SaveEnvironmentRequest input, EnvironmentQuery query, CancellationToken cancellationToken);
}
