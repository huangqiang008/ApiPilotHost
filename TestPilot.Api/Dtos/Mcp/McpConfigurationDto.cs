namespace TestPilot.Api.Dtos.Mcp;

public sealed record McpConfigurationDto(bool Enabled, McpClientsDto? Configuration, string? Message,
    bool IsLan = false, McpClientsDto? LanConfiguration = null);
