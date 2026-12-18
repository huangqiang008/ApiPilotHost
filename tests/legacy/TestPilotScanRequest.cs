using System.Text.Json.Nodes;

namespace TestPilot.Api.Requests.Compatibility;

/// <summary>旧版网页扫描参数，省略来源时沿用项目绑定的源码路径。</summary>
public sealed class TestPilotScanRequest { public string? SourcePath { get; set; } }

/// <summary>
/// AI 服务连接配置。
/// </summary>
public sealed class TestPilotAiConfigurationRequest
{
    /// <summary>OpenAI-compatible chat completions URL。</summary>
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    /// <summary>API 密钥；省略时保留原密钥。</summary>
    public string? ApiKey { get; set; }
    /// <summary>模型名称。</summary>
    public string Model { get; set; } = "gpt-4o-mini";
    /// <summary>明确删除已保存密钥。</summary>
    public bool ClearApiKey { get; set; }
}
