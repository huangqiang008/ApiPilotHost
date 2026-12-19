namespace TestPilot.Api.Models.Executions;

/// <summary>一次批量运行的汇总。Id 标识本次运行，SuiteId 标识计划组合，同一组合可多次运行。</summary>
public sealed class TestPilotSuiteRun
{
    public string Id { get; set; } = "suite_run_" + Guid.NewGuid().ToString("N");
    public string SuiteId { get; set; } = "";
    public string Name { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Status { get; set; } = "running";
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }
    public BatchCoverage Coverage { get; set; } = new();
    public bool Full => Status is "passed" or "failed" && Items.Count > 0 && Items.All(i =>
        i.Scope?.Partial != true && i.Status is "passed" or "failed" && i.DataRows.All(r => r.Status is "passed" or "failed"));
    public Dictionary<string, int> RowCounts => Items.SelectMany(i => i.DataRows).GroupBy(r => r.Status)
        .ToDictionary(g => g.Key, g => g.Count());
    public List<TestPilotSuiteItem> Items { get; set; } = new();
}
