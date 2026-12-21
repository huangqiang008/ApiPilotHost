using System.Text.Json.Nodes;

namespace TestPilot.Api.Models.Plans;

/// <summary>
/// 执行计划中的一个接口调用步骤。
/// </summary>
public sealed class TestPilotStep
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? ValidateResponse { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AttachmentSpec? Attachment { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SetupLookup? Lookup { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? OnlyWhenCreated { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public StateTransition? Transition { get; set; }

    internal TestPilotStep WithAssertions()
    {
        var copy = (TestPilotStep)MemberwiseClone();
        copy.Assertions = [.. Assertions];
        return copy;
    }

    public ResourceSetup? Resource { get; set; }

    internal TestPilotStep ForRow(TestPilotDataRow row)
    {
        var copy = (TestPilotStep)MemberwiseClone();
        copy.AllowInvalidInput |= row.AllowInvalidInputSteps.Contains(Id);
        if (row.Assertions.TryGetValue(Id, out var extra)) copy.Assertions = [.. Assertions, .. extra];
        return copy;
    }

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
    public TestPilotPoll? Poll { get; set; }
    /// <summary>保存计划时固化的接口快照。后续 API 目录修改不会改变此步骤。</summary>
    public TestPilotOperation? ApiSnapshot { get; set; }
    /// <summary>query、path、headers、cookies、body 与 auth 输入。</summary>
    public JsonObject Input { get; set; } = new();
    /// <summary>从 JSON 响应提取到后续步骤可用的变量。</summary>
    public List<TestPilotExtraction> Extract { get; set; } = new List<TestPilotExtraction>();
    /// <summary>该步骤的响应断言。</summary>
    public List<TestPilotAssertion> Assertions { get; set; } = new List<TestPilotAssertion>();
    /// <summary>为兼容旧文件保留的前置脚本。当前工作台会阻止含脚本的计划自动执行。</summary>
    public string PreScript { get; set; } = "";
    /// <summary>为兼容旧文件保留的后置脚本。新计划通过 Extract 定义响应提取规则。</summary>
    public string PostScript { get; set; } = "";
}
