namespace TestPilot.Api.Requests.Mcp;

/// <summary>
/// 工作台 MCP 服务的启用设置。
/// </summary>
public sealed class TestPilotMcpConfigurationRequest
{
    /// <summary>是否启用。</summary>
    public bool Enabled { get; set; }
}
