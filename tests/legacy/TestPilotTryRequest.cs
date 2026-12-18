using System.Text.Json.Nodes;

namespace TestPilot.Api.Requests.Compatibility;

/// <summary>
/// 从接口详情页直接执行一次 API 请求。
/// </summary>
public sealed class TestPilotTryRequest
{
    /// <summary>请求环境标识。</summary>
    public string EnvironmentId { get; set; } = "";
    /// <summary>query、path、headers、cookies、body 与 auth 输入。</summary>
    public JsonObject Input { get; set; } = new();
}
