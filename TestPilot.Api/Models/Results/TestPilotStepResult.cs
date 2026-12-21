using System.Text.Json;

namespace TestPilot.Api.Models.Results;

/// <summary>
/// 单个流程步骤的执行结果。
/// </summary>
public sealed class TestPilotStepResult
{
    // 只在本次执行中用于遮盖服务端回显，不进入报告。
    [System.Text.Json.Serialization.JsonIgnore]
    internal string[]? SigningValues { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? LoginToken { get; set; }
    public bool RequestSent { get; set; }
    public string AuthRole { get; set; } = "";
    public string? DataRowId { get; set; }
    public string? DataRowName { get; set; }
    /// <summary>来源步骤标识。</summary>
    public string StepId { get; set; } = "";
    /// <summary>接口标识。</summary>
    public string ApiId { get; set; } = "";
    /// <summary>步骤名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>独立场景名称。</summary>
    public string Scenario { get; set; } = "";
    /// <summary>前置步骤失败时跳过当前场景内的后续步骤。</summary>
    public bool Skipped { get; set; }
    /// <summary>请求方法。</summary>
    public string Method { get; set; } = "";
    /// <summary>请求 URL。</summary>
    public string Url { get; set; } = "";
    /// <summary>HTTP 状态码。</summary>
    public int? StatusCode { get; set; }
    /// <summary>响应耗时毫秒。</summary>
    public long ElapsedMs { get; set; }
    /// <summary>轮询时为最后一次尝试的序号。默认值为 1，判断是否实际发出请求还要结合 Skipped 和错误信息。</summary>
    public int Attempts { get; set; } = 1;
    /// <summary>响应正文（敏感字段已遮盖）。</summary>
    public JsonElement? ResponseBody { get; set; }
    /// <summary>断言结果。</summary>
    public List<TestPilotAssertionResult> Assertions { get; set; } = new List<TestPilotAssertionResult>();
    /// <summary>步骤错误信息。</summary>
    public string? Error { get; set; }
    /// <summary>步骤是否通过。</summary>
    public bool Passed { get; set; }
    /// <summary>步骤脚本或变量处理日志。</summary>
    public List<string> Logs { get; set; } = new List<string>();
}
