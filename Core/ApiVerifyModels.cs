using System.Text.Json;
using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// 本地接口工作区，保存接口目录、环境、AI 执行计划和执行记录。
/// </summary>
public sealed class ApiVerifyWorkspace
{
    /// <summary>工作区格式版本。</summary>
    public int Version { get; set; } = 1;
    /// <summary>最近一次更新时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>已导入的接口。</summary>
    public List<ApiVerifyOperation> Apis { get; set; } = new List<ApiVerifyOperation>();
    /// <summary>请求环境。</summary>
    public List<ApiVerifyEnvironment> Environments { get; set; } = new List<ApiVerifyEnvironment>();
    /// <summary>AI 生成或手工编辑的执行计划。</summary>
    public List<ApiVerifyPlan> Plans { get; set; } = new List<ApiVerifyPlan>();
    /// <summary>智能体的计划生成记录，保留未自动覆盖的场景，不替代外部用例库。</summary>
    public List<ApiVerifyGeneration> Generations { get; set; } = new();
    /// <summary>最近的执行记录。</summary>
    public List<ApiVerifyRun> Runs { get; set; } = new List<ApiVerifyRun>();
    /// <summary>每条计划的最近执行摘要，完整报告按原有历史保留策略处理。</summary>
    public List<ApiVerifyLatestResult> LatestResults { get; set; } = new();
    public List<ApiVerifySuite> Suites { get; set; } = new();
    public List<ApiVerifySuiteRun> SuiteRuns { get; set; } = new();
    public ApiVerifyScanChanges? LastScan { get; set; }
    public List<ApiVerifyExecution> Executions { get; set; } = new();
    /// <summary>OpenAPI components.schemas 的快照，供 AI 理解请求和响应模型。</summary>
    public JsonElement Schemas { get; set; } = JsonSerializer.SerializeToElement(new { });
    /// <summary>接口目录已初始化或已由用户主动清空，启动时无需导入默认文档。</summary>
    public bool ApiCatalogInitialized { get; set; }
    /// <summary>本地 MCP 与未来多项目隔离使用的工作区标识。</summary>
    public string ProjectId { get; set; } = "local";
}

/// <summary>
/// 本机 API 项目及其独立工作区摘要。
/// </summary>
public sealed class ApiVerifyProject
{
    /// <summary>项目稳定标识。</summary>
    public string Id { get; set; } = "local";
    /// <summary>项目名称。</summary>
    public string Name { get; set; } = "本地项目";
    /// <summary>源码工作区目录或 .csproj 文件。</summary>
    public string? SourcePath { get; set; }
    /// <summary>项目工作区数据。</summary>
    public ApiVerifyWorkspace Workspace { get; set; } = new();
    /// <summary>项目创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>最近更新时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>项目列表中的轻量摘要。</summary>
public sealed class ApiVerifyProjectSummary
{
    /// <summary>项目标识。</summary>
    public string Id { get; set; } = "";
    /// <summary>项目名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>绑定的源码目录或项目文件。</summary>
    public string? SourcePath { get; set; }
    /// <summary>接口数量。</summary>
    public int ApiCount { get; set; }
    /// <summary>计划数量。</summary>
    public int PlanCount { get; set; }
    /// <summary>环境数量。</summary>
    public int EnvironmentCount { get; set; }
    /// <summary>执行记录数量。</summary>
    public int RunCount { get; set; }
    /// <summary>是否为当前项目。</summary>
    public bool Active { get; set; }
}

/// <summary>新建或编辑项目请求。</summary>
public sealed class ApiVerifyCreateProjectRequest
{
    /// <summary>源码工作区目录或 .csproj 文件，可选；编辑时留空解除绑定。</summary>
    public string? SourcePath { get; set; }
    /// <summary>项目名称。</summary>
    public string Name { get; set; } = "";
}

/// <summary>
/// 从 OpenAPI 读取的接口定义。
/// </summary>
public sealed class ApiVerifyOperation
{
    /// <summary>稳定接口标识，格式为 HTTP 方法和 OpenAPI 路径。</summary>
    public string Id { get; set; } = "";
    /// <summary>接口显示名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>接口分组。</summary>
    public string Group { get; set; } = "";
    /// <summary>HTTP 方法。</summary>
    public string Method { get; set; } = "GET";
    /// <summary>OpenAPI 路径。</summary>
    public string Path { get; set; } = "/";
    /// <summary>接口说明。</summary>
    public string Description { get; set; } = "";
    /// <summary>供用户补充的业务说明。</summary>
    public string Notes { get; set; } = "";
    /// <summary>用户定义的检索标签。</summary>
    public List<string> Tags { get; set; } = new List<string>();
    /// <summary>OpenAPI operationId。</summary>
    public string OperationId { get; set; } = "";
    /// <summary>接口参数。</summary>
    public List<ApiVerifyParameter> Parameters { get; set; } = new List<ApiVerifyParameter>();
    /// <summary>请求体媒体类型。</summary>
    public string? RequestContentType { get; set; }
    /// <summary>请求体 schema。</summary>
    public JsonElement? RequestSchema { get; set; }
    /// <summary>响应定义。</summary>
    public JsonElement Responses { get; set; } = JsonSerializer.SerializeToElement(new { });
    /// <summary>该接口的安全定义。</summary>
    public JsonElement Security { get; set; } = JsonSerializer.SerializeToElement(Array.Empty<object>());
    /// <summary>OpenAPI 同步时间。</summary>
    public DateTimeOffset SyncedAt { get; set; }
}

/// <summary>
/// 接口级路径、查询、请求头或 Cookie 参数。
/// </summary>
public sealed class ApiVerifyParameter
{
    /// <summary>参数名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>参数位置。</summary>
    public string In { get; set; } = "query";
    /// <summary>是否必填。</summary>
    public bool Required { get; set; }
    /// <summary>参数说明。</summary>
    public string Description { get; set; } = "";
    /// <summary>参数 schema。</summary>
    public JsonElement? Schema { get; set; }
}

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

/// <summary>
/// API 请求环境。
/// </summary>
public sealed class ApiVerifyEnvironment
{
    /// <summary>环境标识。</summary>
    public string Id { get; set; } = "";
    /// <summary>环境名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>服务基础地址。</summary>
    public string BaseUrl { get; set; } = "";
    /// <summary>默认请求头。</summary>
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>可供请求步骤引用的变量。</summary>
    public Dictionary<string, string> Variables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// 可保存和重复执行的 API 业务流程。
/// </summary>
public sealed class ApiVerifyPlan
{
    /// <summary>执行计划标识。</summary>
    public string Id { get; set; } = "";
    /// <summary>执行计划名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>基于项目业务和风险识别的测试大分类，不限定固定目录。</summary>
    public string Category { get; set; } = "";
    /// <summary>业务需求和执行注意事项。</summary>
    public string Description { get; set; } = "";
    /// <summary>执行环境标识。</summary>
    public string EnvironmentId { get; set; } = "";
    /// <summary>用户后续填写的场景参数，null 表示待补；JSON 值保留原始类型。</summary>
    public List<ApiVerifyPlanParameter> Parameters { get; set; } = new();
    /// <summary>复用步骤的数据行；空集合保持原单组执行。值覆盖同名参数，未列出的参数使用公共值。</summary>
    public List<ApiVerifyDataRow> DataRows { get; set; } = new();
    /// <summary>按顺序执行的步骤。</summary>
    public List<ApiVerifyStep> Steps { get; set; } = new List<ApiVerifyStep>();
    /// <summary>计划创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>计划更新时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>计划生成来源。</summary>
    public string Source { get; set; } = "manual";
    public string? GenerationId { get; set; }
    public ApiVerifyPlanDesign? Design { get; set; }
    public bool NeedsReview { get; set; }
    public List<string> ReviewReasons { get; set; } = new();
    /// <summary>场景与接口覆盖清单；未覆盖项必须说明原因。</summary>
    public List<ApiVerifyCoverage> Coverage { get; set; } = new();
    /// <summary>保存计划时的 OpenAPI schema 快照，保证旧步骤校验不受目录更新影响。</summary>
    public JsonElement SchemasSnapshot { get; set; } = JsonSerializer.SerializeToElement(new { });
}

/// <summary>一次生成并分别保存到同一项目的多条场景计划。</summary>
public sealed class ApiVerifyPlanBatch
{
    public string ProjectId { get; set; } = "";
    public List<ApiVerifyPlan> Plans { get; set; } = new();
    /// <summary>整批计划的覆盖检查，包括无执行条件的场景。</summary>
    public List<ApiVerifyCoverage> Coverage { get; set; } = new();
}

/// <summary>已声明、可留待用户填写的场景输入。</summary>
public sealed class ApiVerifyPlanParameter
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public JsonNode? Value { get; set; }
    public string Type { get; set; } = "auto";
    public List<JsonNode?> Choices { get; set; } = new();
}

public sealed class ApiVerifyDataRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string Evidence { get; set; } = "";
    public JsonObject Values { get; set; } = new();
    /// <summary>本行明确作为非法输入负例的步骤，仍须提供确定的失败断言。</summary>
    public List<string> AllowInvalidInputSteps { get; set; } = new();
}

public sealed class ApiVerifyDataRowResult
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "queued";
    public long ElapsedMs { get; set; }
    public Dictionary<string, string> Variables { get; set; } = new();
}

/// <summary>
/// 执行计划中的一个接口调用步骤。
/// </summary>
public sealed class ApiVerifyStep
{
    /// <summary>步骤标识。</summary>
    public string Id { get; set; } = "";
    /// <summary>已导入接口的稳定标识。</summary>
    public string ApiId { get; set; } = "";
    /// <summary>步骤显示名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>api 为接口步骤，manual 保留尚无接口或运行器能力的必要业务环节。</summary>
    public string Kind { get; set; } = "api";
    /// <summary>人工环节的操作、输入输出、验收条件及代码依据；保留此环节时不可自动执行计划。</summary>
    public string Instructions { get; set; } = "";
    /// <summary>独立场景名称；同一场景的步骤连续排列。留空兼容旧顺序计划。</summary>
    public string Scenario { get; set; } = "";
    /// <summary>显式发送缺参或类型错误负例，仍检查接口、变量和响应断言。</summary>
    public bool AllowInvalidInput { get; set; }
    /// <summary>本场景普通步骤失败后仍尝试执行；缺少变量时如实失败。</summary>
    public bool AlwaysRun { get; set; }
    public ApiVerifyPoll? Poll { get; set; }
    /// <summary>保存计划时固化的接口快照。后续 API 目录修改不会改变此步骤。</summary>
    public ApiVerifyOperation? ApiSnapshot { get; set; }
    /// <summary>query、path、headers、cookies、body 与 auth 输入。</summary>
    public JsonObject Input { get; set; } = new();
    /// <summary>从 JSON 响应提取到后续步骤可用的变量。</summary>
    public List<ApiVerifyExtraction> Extract { get; set; } = new List<ApiVerifyExtraction>();
    /// <summary>该步骤的响应断言。</summary>
    public List<ApiVerifyAssertion> Assertions { get; set; } = new List<ApiVerifyAssertion>();
    /// <summary>发送请求前的受限脚本文本。兼容 APIPost 字段，当前仅记录并在报告中提示。</summary>
    public string PreScript { get; set; } = "";
    /// <summary>收到响应后的受限脚本文本。兼容 APIPost 字段，当前使用 Extract 完成确定性提取。</summary>
    public string PostScript { get; set; } = "";
}

/// <summary>
/// 响应值到流程变量的映射。
/// </summary>
public sealed class ApiVerifyExtraction
{
    /// <summary>流程变量名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>响应 JSON 点路径，例如 $.data.loginToken。</summary>
    public string JsonPath { get; set; } = "";
}

/// <summary>一个有代码或测例依据的覆盖项；Scenario 留空表示未覆盖。</summary>
public sealed class ApiVerifyCoverage
{
    public string ApiId { get; set; } = "";
    public string Category { get; set; } = "";
    public string Scenario { get; set; } = "";
    public string Evidence { get; set; } = "";
    public string Reason { get; set; } = "";
}

/// <summary>
/// HTTP 或 JSON 响应断言。
/// </summary>
public sealed class ApiVerifyAssertion
{
    /// <summary>httpStatus、jsonPath 或 contains。</summary>
    public string Kind { get; set; } = "jsonPath";
    /// <summary>断言路径，jsonPath 断言使用 JSON 点路径。</summary>
    public string? Path { get; set; }
    /// <summary>equals、notEquals、contains、exists 或 greaterThan。</summary>
    public string Operator { get; set; } = "equals";
    /// <summary>断言期望值。</summary>
    public JsonElement Expected { get; set; } = JsonSerializer.SerializeToElement<object?>(null);
    /// <summary>断言说明。</summary>
    public string Message { get; set; } = "";
}

/// <summary>
/// 单个流程步骤的执行结果。
/// </summary>
public sealed class ApiVerifyStepResult
{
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
    public string Status { get; set; } = "completed";
    public string? CurrentStepId { get; set; }
    public string? CurrentStepName { get; set; }
    public int TotalSteps { get; set; }
    /// <summary>逐步骤结果。</summary>
    public List<ApiVerifyStepResult> Steps { get; set; } = new List<ApiVerifyStepResult>();
    /// <summary>执行中产生的变量（敏感变量已遮盖）。</summary>
    public Dictionary<string, string> Variables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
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


