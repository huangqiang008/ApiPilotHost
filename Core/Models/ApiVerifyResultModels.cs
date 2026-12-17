using System.Text.Json;

namespace FarmPaperlessService.ApiVerify;

/// <summary>旧版运行报告中单行输入的状态和变量摘要。通过行 ID 与同次运行中的步骤结果关联。</summary>
public sealed class ApiVerifyDataRowResult
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "queued";
    public long ElapsedMs { get; set; }
    public Dictionary<string, string> Variables { get; set; } = new();
}

/// <summary>
/// 单个流程步骤的执行结果。
/// </summary>
public sealed class ApiVerifyStepResult
{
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
    public List<ApiVerifyAssertionResult> Assertions { get; set; } = new List<ApiVerifyAssertionResult>();
    /// <summary>步骤错误信息。</summary>
    public string? Error { get; set; }
    /// <summary>步骤是否通过。</summary>
    public bool Passed { get; set; }
    /// <summary>步骤脚本或变量处理日志。</summary>
    public List<string> Logs { get; set; } = new List<string>();
}

/// <summary>
/// 一条断言的执行结果。
/// </summary>
public sealed class ApiVerifyAssertionResult
{
    /// <summary>断言说明。</summary>
    public string Message { get; set; } = "";
    /// <summary>断言是否通过。</summary>
    public bool Passed { get; set; }
    /// <summary>实际值（敏感字段已遮盖）。</summary>
    public JsonElement? Actual { get; set; }
    /// <summary>断言错误信息。</summary>
    public string? Error { get; set; }
}

/// <summary>
/// 一次完整的执行计划运行记录。
/// </summary>
public sealed class ApiVerifyRun
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SummaryOnly { get; set; }

    internal ApiVerifyRun Summary()
    {
        var view = (ApiVerifyRun)MemberwiseClone();
        view.SummaryOnly = true;
        view.Steps = new();
        view.DataRows = new();
        view.Variables = new();
        return view;
    }

    // 发布时复制列表，已完成并脱敏的步骤不再改变。
    internal ApiVerifyRun Progress()
    {
        var view = (ApiVerifyRun)MemberwiseClone();
        view.Steps = new(Steps);
        view.ElapsedMs = (long)(DateTimeOffset.UtcNow - StartedAt).TotalMilliseconds;
        return view;
    }

    public List<ApiVerifyDataRowResult> DataRows { get; set; } = new();
    /// <summary>运行标识。</summary>
    public string Id { get; set; } = "";
    /// <summary>执行计划标识。</summary>
    public string PlanId { get; set; } = "";
    /// <summary>计划名称。</summary>
    public string PlanName { get; set; } = "";
    /// <summary>执行时的计划分类；null 表示旧记录未保存此信息。</summary>
    public string? PlanCategory { get; set; }
    /// <summary>执行时的环境标识及名称，不包含凭据。</summary>
    public string? EnvironmentId { get; set; }
    public string? EnvironmentName { get; set; }
    /// <summary>开始时间。</summary>
    public DateTimeOffset StartedAt { get; set; }
    /// <summary>结束时间。</summary>
    public DateTimeOffset FinishedAt { get; set; }
    /// <summary>总耗时毫秒。</summary>
    public long ElapsedMs { get; set; }
    /// <summary>所有步骤和断言是否通过。</summary>
    public bool Passed { get; set; }
    /// <summary>新记录使用 running、passed、failed 或 cancelled。旧记录缺失该字段时按 completed 和 Passed 还原结果。</summary>
    public string Status { get; set; } = "completed";
    public string? CurrentStepId { get; set; }
    public string? CurrentStepName { get; set; }
    /// <summary>计划预计执行的步骤总数。轮询重试不增加步骤数，取消时还可能追加一条错误说明。</summary>
    public int TotalSteps { get; set; }
    /// <summary>逐步骤结果。</summary>
    public List<ApiVerifyStepResult> Steps { get; set; } = new List<ApiVerifyStepResult>();
    /// <summary>执行中产生的变量（敏感变量已遮盖）。</summary>
    public Dictionary<string, string> Variables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>保留每条计划最近一次执行的摘要。即使历史报告被自动裁剪，仍可展示状态和执行环境。</summary>
public sealed class ApiVerifyLatestResult
{
    public string PlanId { get; set; } = "";
    public string? RunId { get; set; }
    public string Status { get; set; } = "not_run";
    public DateTimeOffset StartedAt { get; set; }
    public string? EnvironmentName { get; set; }
    public string? EnvironmentId { get; set; }
}
