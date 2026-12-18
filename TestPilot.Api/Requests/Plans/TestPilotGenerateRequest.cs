namespace TestPilot.Api.Requests.Plans;

/// <summary>
/// 将自然语言业务需求转换成执行计划的请求。
/// </summary>
public sealed class TestPilotGenerateRequest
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
