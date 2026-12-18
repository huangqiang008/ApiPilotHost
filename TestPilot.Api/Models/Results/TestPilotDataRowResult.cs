namespace TestPilot.Api.Models.Results;

/// <summary>旧版运行报告中单行输入的状态和变量摘要。通过行 ID 与同次运行中的步骤结果关联。</summary>
public sealed class TestPilotDataRowResult
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "queued";
    public long ElapsedMs { get; set; }
    public Dictionary<string, string> Variables { get; set; } = new();
}
