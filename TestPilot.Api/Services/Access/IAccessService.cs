using System.Security.Claims;

namespace TestPilot.Api.Services.Access;

public interface IAccessService
{
    bool SetupRequired { get; }
    ClaimsPrincipal Setup(string? username, string? password);
    ClaimsPrincipal? Authenticate(string? username, string? password);
}
