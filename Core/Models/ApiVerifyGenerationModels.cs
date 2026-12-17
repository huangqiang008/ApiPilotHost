namespace FarmPaperlessService.ApiVerify;

/// <summary>一次生成的范围及缺口快照，不维护正式测试用例。</summary>
public sealed class ApiVerifyGeneration
{
    public string Id { get; set; } = "";
    public string Mode { get; set; } = "selfTest";
    public string Goal { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<ApiVerifyTestSource> Sources { get; set; } = new();
    public List<ApiVerifyGenerationGap> Gaps { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>一条可追溯的设计依据。Id 在同一次生成中唯一，计划通过 SourceIds 引用它。</summary>
public sealed class ApiVerifyTestSource
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Location { get; set; } = "";
    public string Version { get; set; } = "";
    public string Excerpt { get; set; } = "";
}

/// <summary>本轮范围内尚无法形成自动化计划的场景，保留原因与影响，不计入执行通过数量。</summary>
public sealed class ApiVerifyGenerationGap
{
    public string Scenario { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Impact { get; set; } = "";
}

/// <summary>执行计划的业务摘要及依据；未确定的业务预期阻止执行。</summary>
public sealed class ApiVerifyPlanDesign
{
    public string Scenario { get; set; } = "";
    public string Preconditions { get; set; } = "";
    public string Operations { get; set; } = "";
    public string ExpectedResult { get; set; } = "";
    public string Basis { get; set; } = "";
    public List<string> SourceIds { get; set; } = new();
    public List<string> PendingConfirmations { get; set; } = new();
}

/// <summary>
/// 将自然语言业务需求转换成执行计划的请求。
/// </summary>
public sealed class ApiVerifyGenerateRequest
{
    /// <summary>业务流程需求。</summary>
    public string Goal { get; set; } = "";
    /// <summary>执行环境标识。</summary>
    public string EnvironmentId { get; set; } = "";
    /// <summary>可选的接口范围；为空时提供全部已导入接口。</summary>
    public List<string> ApiIds { get; set; } = new List<string>();
    /// <summary>优先采用的测例文本，包含前置条件、步骤、输入和预期结果。</summary>
    public string TestCases { get; set; } = "";
    /// <summary>可选的本机测例文本文件；相对路径基于绑定的源码目录。</summary>
    public List<string> TestCaseFiles { get; set; } = new();
    /// <summary>未显式提供测例时优先基于代码；false 时先自动发现项目测例。</summary>
    public bool PreferSourceCode { get; set; } = true;
}
