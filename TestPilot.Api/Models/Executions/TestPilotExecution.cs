namespace TestPilot.Api.Models.Executions;

/// <summary>后台任务的状态快照。一个批次共用一个任务 ID，每条已运行的计划有独立的报告 ID。</summary>
public sealed class TestPilotExecution
{
    internal TestPilotExecution Summary()
    {
        var copy = (TestPilotExecution)MemberwiseClone();
        copy.Run = Run?.Summary();
        return copy;
    }

    internal TestPilotRun? Checkpoint { get; set; }
    public RunScope? Scope { get; set; }
    public bool PersistencePending { get; set; }

    public string Id { get; set; } = "execution_" + Guid.NewGuid().ToString("N");
    public string ProjectId { get; set; } = "";
    public string Kind { get; set; } = "plan";
    public string TargetId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "running";
    public string? Error { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }
    /// <summary>单计划的运行报告，或批次当前展示的那一条计划的进度。</summary>
    public TestPilotRun? Run { get; set; }
    /// <summary>批次中每条计划的状态和报告链接，包含尚未开始的条目。</summary>
    public TestPilotSuiteRun? SuiteRun { get; set; }
}
