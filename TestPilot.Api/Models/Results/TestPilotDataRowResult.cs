namespace TestPilot.Api.Models.Results;

/// <summary>运行报告中一组输入的状态和变量摘要。通过行 ID 与同次运行中的步骤结果关联。</summary>
public sealed class TestPilotDataRowResult
{
    internal TestPilotDataRowResult Snapshot(bool summary = false) => new()
    {
        Id = Id, Name = Name, ElapsedMs = ElapsedMs, Status = Status, Variables = summary ? [] : Variables
    };
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "queued";
    public long ElapsedMs { get; set; }
    public Dictionary<string, string> Variables { get; set; } = new();
}
