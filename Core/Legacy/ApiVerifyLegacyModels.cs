using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// 从接口详情页直接执行一次 API 请求。
/// </summary>
public sealed class ApiVerifyTryRequest
{
    /// <summary>请求环境标识。</summary>
    public string EnvironmentId { get; set; } = "";
    /// <summary>query、path、headers、cookies、body 与 auth 输入。</summary>
    public JsonObject Input { get; set; } = new();
}

/// <summary>旧版网页扫描参数，省略来源时沿用项目绑定的源码路径。</summary>
public sealed class ApiVerifyScanRequest { public string? SourcePath { get; set; } }

/// <summary>
/// AI 服务连接配置。
/// </summary>
public sealed class ApiVerifyAiConfigurationRequest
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

/// <summary>
/// AI 服务连接状态，不包含 API 密钥本身。
/// </summary>
public sealed class ApiVerifyAiConfigurationStatus
{
    /// <summary>OpenAI-compatible chat completions URL。</summary>
    public string BaseUrl { get; set; } = "";
    /// <summary>模型名称。</summary>
    public string Model { get; set; } = "";
    /// <summary>是否已保存密钥。</summary>
    public bool HasApiKey { get; set; }
}
