namespace TestPilot.Api.Dtos.Mcp;

public sealed record McpStatusDto(bool Enabled, string Endpoint, bool CanManage, bool CanLogout);
