using System.Text.Json;
using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// 可保存和重复执行的 API 业务流程。
/// </summary>
public sealed class ApiVerifyPlan
{
    internal ApiVerifyPlan WithParameters(List<ApiVerifyPlanParameter> parameters)
    {
        var copy = (ApiVerifyPlan)MemberwiseClone();
        copy.Parameters = parameters;
        return copy;
    }

    internal ApiVerifyPlan WithoutFileContents()
    {
        var copy = (ApiVerifyPlan)MemberwiseClone();
        copy.Parameters = Parameters.Select(p => p.WithoutFileContents()).ToList();
        return copy;
    }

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
    /// <summary>兼容旧文件中的数据行。当前工作台保留原数据，自动执行前须拆分成独立计划。</summary>
    public List<ApiVerifyDataRow> DataRows { get; set; } = new();
    /// <summary>按顺序执行的步骤。</summary>
    public List<ApiVerifyStep> Steps { get; set; } = new List<ApiVerifyStep>();
    /// <summary>计划创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>计划更新时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>计划生成来源。</summary>
    public string Source { get; set; } = "manual";
    /// <summary>关联同一项目中的生成记录。历史手工计划可以没有此关联。</summary>
    public string? GenerationId { get; set; }
    /// <summary>本计划的业务预期和证据引用。待确认项未解决时，即使参数齐全也不能启动。</summary>
    public ApiVerifyPlanDesign? Design { get; set; }
    /// <summary>计划引用的接口发生变化，复查前阻止执行，原步骤快照仍保留。</summary>
    public bool NeedsReview { get; set; }
    /// <summary>触发本次复查的接口标识。</summary>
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
    internal ApiVerifyPlanParameter WithValue(JsonNode? value)
    {
        var copy = (ApiVerifyPlanParameter)MemberwiseClone();
        copy.Value = value;
        return copy;
    }

    internal ApiVerifyPlanParameter WithoutFileContents()
    {
        if (Value is not JsonObject file || !file.ContainsKey("base64") || !file.ContainsKey("fileName")) return this;
        var copy = (ApiVerifyPlanParameter)MemberwiseClone();
        copy.Value = new JsonObject { ["fileName"] = file["fileName"]?.DeepClone(),
            ["contentType"] = file["contentType"]?.DeepClone(), ["storedFile"] = true };
        return copy;
    }

    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>null 表示未填。空字符串是显式输入，不能把二者合并，否则会改变环境继承和负例行为。</summary>
    public JsonNode? Value { get; set; }
    public string Type { get; set; } = "auto";
    /// <summary>可选值按 JSON 类型和值匹配，空集合表示不限制选项。页面应提交选项原值而非显示文字。</summary>
    public List<JsonNode?> Choices { get; set; } = new();
}

/// <summary>旧计划中的一组参数覆盖值。保留来源和启用标记，便于将历史数据拆分为独立计划。</summary>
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

/// <summary>
/// 执行计划中的一个接口调用步骤。
/// </summary>
public sealed class ApiVerifyStep
{
    /// <summary>环境角色名；anonymous 不发送认证，空值沿用原请求配置。</summary>
    public string AuthRole { get; set; } = "";
    /// <summary>步骤标识。</summary>
    public string Id { get; set; } = "";
    /// <summary>已导入接口的稳定标识。</summary>
    public string ApiId { get; set; } = "";
    /// <summary>步骤显示名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>api 执行普通请求，download 提取下载元数据。manual 只保留旧计划中的人工说明，会阻止自动执行。</summary>
    public string Kind { get; set; } = "api";
    /// <summary>人工环节的操作、输入输出、验收条件及代码依据；保留此环节时不可自动执行计划。</summary>
    public string Instructions { get; set; } = "";
    /// <summary>兼容历史步骤的场景标识。当前 MCP 保存时统一为 plan，业务场景描述保存在 Design 中。</summary>
    public string Scenario { get; set; } = "";
    /// <summary>显式发送缺参或类型错误负例，仍检查接口、变量和响应断言。</summary>
    public bool AllowInvalidInput { get; set; }
    /// <summary>本场景普通步骤失败后仍尝试执行；缺少变量时如实失败。</summary>
    public bool AlwaysRun { get; set; }
    /// <summary>仅适用于普通 GET。为空时只请求一次，轮询时在一条步骤结果中记录尝试次数。</summary>
    public ApiVerifyPoll? Poll { get; set; }
    /// <summary>保存计划时固化的接口快照。后续 API 目录修改不会改变此步骤。</summary>
    public ApiVerifyOperation? ApiSnapshot { get; set; }
    /// <summary>query、path、headers、cookies、body 与 auth 输入。</summary>
    public JsonObject Input { get; set; } = new();
    /// <summary>从 JSON 响应提取到后续步骤可用的变量。</summary>
    public List<ApiVerifyExtraction> Extract { get; set; } = new List<ApiVerifyExtraction>();
    /// <summary>该步骤的响应断言。</summary>
    public List<ApiVerifyAssertion> Assertions { get; set; } = new List<ApiVerifyAssertion>();
    /// <summary>为兼容旧文件保留的前置脚本。当前工作台会阻止含脚本的计划自动执行。</summary>
    public string PreScript { get; set; } = "";
    /// <summary>为兼容旧文件保留的后置脚本。新计划通过 Extract 定义响应提取规则。</summary>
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

/// <summary>GET 步骤的轮询条件。按 Path 读取本次响应状态，再用 JSON 类型和值判断成功或失败。</summary>
public sealed class ApiVerifyPoll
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
