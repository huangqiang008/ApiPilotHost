namespace FarmPaperlessService.ApiVerify;

/// <summary>启动时核对 ProjectId 和 Revision。单计划指定 TargetId，临时批次提供有序的 PlanIds。</summary>
public sealed class ApiVerifyExecutionRequest
{
    public string Kind { get; set; } = "plan";
    public string TargetId { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Revision { get; set; } = "";
    public List<string> PlanIds { get; set; } = new();
}

/// <summary>后台任务的状态快照。一个批次共用一个任务 ID，每条已运行的计划有独立的报告 ID。</summary>
public sealed class ApiVerifyExecution
{
    internal ApiVerifyExecution Summary()
    {
        var copy = (ApiVerifyExecution)MemberwiseClone();
        copy.Run = Run?.Summary();
        return copy;
    }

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
    public ApiVerifyRun? Run { get; set; }
    /// <summary>批次中每条计划的状态和报告链接，包含尚未开始的条目。</summary>
    public ApiVerifySuiteRun? SuiteRun { get; set; }
}

/// <summary>有序的计划 ID 列表。既能承载历史测试集，也用于封装临时批次。</summary>
public sealed class ApiVerifySuite
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> PlanIds { get; set; } = new();
}

/// <summary>一次批量运行的汇总。Id 标识本次运行，SuiteId 标识计划组合，同一组合可多次运行。</summary>
public sealed class ApiVerifySuiteRun
{
    public string Id { get; set; } = "suite_run_" + Guid.NewGuid().ToString("N");
    public string SuiteId { get; set; } = "";
    public string Name { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Status { get; set; } = "running";
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }
    public List<ApiVerifySuiteItem> Items { get; set; } = new();
}

/// <summary>保留每条计划的预检错误和独立状态。尚未运行或报告已清理时 RunId 为空。</summary>
public sealed class ApiVerifySuiteItem
{
    public string PlanId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = "queued";
    public string? RunId { get; set; }
    public List<string> Errors { get; set; } = new();
}
