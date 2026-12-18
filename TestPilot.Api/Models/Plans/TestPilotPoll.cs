using System.Text.Json.Nodes;

namespace TestPilot.Api.Models.Plans;

/// <summary>GET 步骤的轮询条件。按 Path 读取本次响应状态，再用 JSON 类型和值判断成功或失败。</summary>
public sealed class TestPilotPoll
{
    public string Path { get; set; } = "";
    public new JsonNode? Equals { get; set; }
    public List<JsonNode?> FailureValues { get; set; } = new();
    /// <summary>两次尝试间的等待时间，单位为毫秒。首次请求不等待。</summary>
    public int IntervalMs { get; set; } = 1000;
    /// <summary>整个轮询的总时限，包含每次网络请求和重试间隔，单位为毫秒。</summary>
    public int TimeoutMs { get; set; } = 30000;
    /// <summary>包含首次请求在内的最大尝试次数。次数或总时限任一耗尽即结束。</summary>
    public int MaxAttempts { get; set; } = 60;
}
