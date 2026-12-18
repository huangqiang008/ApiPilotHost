using System.Text.Json.Nodes;

namespace TestPilot.Api.Models.Compatibility;

/// <summary>
/// AI 服务连接状态，不包含 API 密钥本身。
/// </summary>
public sealed class TestPilotAiConfigurationStatus
{
    /// <summary>OpenAI-compatible chat completions URL。</summary>
    public string BaseUrl { get; set; } = "";
    /// <summary>模型名称。</summary>
    public string Model { get; set; } = "";
    /// <summary>是否已保存密钥。</summary>
    public bool HasApiKey { get; set; }
}
