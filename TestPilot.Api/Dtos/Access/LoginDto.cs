namespace TestPilot.Api.Dtos.Access;

public sealed record LoginDto(bool Authenticated);
public sealed record SessionDto(bool Authenticated, string? Username, bool SetupRequired, bool CanSetup);
