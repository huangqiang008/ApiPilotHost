using SqlSugar;

namespace TestPilot.Database;

/// <summary>报告摘要。每次计划执行一行，独立于计划和任务的生命周期。</summary>
[SugarTable("av_run")]
[SugarIndex("ix_av_run_1", nameof(ProjectId), OrderByType.Asc, nameof(StartedAt), OrderByType.Asc, nameof(RunId), OrderByType.Asc)]
[SugarIndex("ix_av_run_2", nameof(ProjectId), OrderByType.Asc, nameof(PlanId), OrderByType.Asc, nameof(StartTicks), OrderByType.Asc, nameof(RunId), OrderByType.Asc)]
[SugarIndex("ix_av_run_3", nameof(ProjectId), OrderByType.Asc, nameof(Status), OrderByType.Asc, nameof(StartedAt), OrderByType.Asc, nameof(RunId), OrderByType.Asc)]
[SugarIndex("ix_av_run_4", nameof(ProjectId), OrderByType.Asc, nameof(ExpiresAt), OrderByType.Asc)]
[SugarIndex("uk_av_run_5", nameof(ProjectId), OrderByType.Asc, nameof(DetailFile), OrderByType.Asc, true)]
public sealed class RunRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "run_id", IsPrimaryKey = true, Length = 128, ColumnDescription = "报告ID")]
    public string RunId { get; set; } = "";

    [SugarColumn(ColumnName = "plan_id", Length = 128, ColumnDescription = "执行时的计划ID")]
    public string PlanId { get; set; } = "";

    [SugarColumn(ColumnName = "plan_version", ColumnDescription = "执行版本")]
    public long PlanVersion { get; set; }

    [SugarColumn(ColumnName = "execution_id", Length = 128, IsNullable = true, ColumnDescription = "任务逻辑引用")]
    public string? ExecutionId { get; set; }

    [SugarColumn(ColumnName = "plan_name", Length = 255, ColumnDescription = "执行时计划名")]
    public string PlanName { get; set; } = "";

    [SugarColumn(ColumnName = "plan_category", Length = 60, ColumnDescription = "执行时分类")]
    public string PlanCategory { get; set; } = "";

    [SugarColumn(ColumnName = "environment_id", Length = 128, ColumnDescription = "执行时环境ID")]
    public string EnvironmentId { get; set; } = "";

    [SugarColumn(ColumnName = "environment_name", Length = 255, ColumnDescription = "执行时环境名称")]
    public string EnvironmentName { get; set; } = "";

    [SugarColumn(ColumnName = "status", Length = 32, ColumnDescription = "业务结果")]
    public string Status { get; set; } = "";

    [SugarColumn(ColumnName = "started_at", ColumnDescription = "开始时间，截到微秒")]
    public DateTime StartedAt { get; set; }

    [SugarColumn(ColumnName = "start_ticks", ColumnDescription = "开始时UTC时钟刻度，单位100纳秒")]
    public long StartTicks { get; set; }

    [SugarColumn(ColumnName = "finished_at", IsNullable = true, ColumnDescription = "结束时间")]
    public DateTime? FinishedAt { get; set; }

    [SugarColumn(ColumnName = "elapsed_ms", ColumnDescription = "耗时毫秒")]
    public long ElapsedMs { get; set; }

    [SugarColumn(ColumnName = "total_steps", ColumnDescription = "预计步骤数")]
    public int TotalSteps { get; set; }

    [SugarColumn(ColumnName = "passed_steps", ColumnDescription = "通过数")]
    public int PassedSteps { get; set; }

    [SugarColumn(ColumnName = "failed_steps", ColumnDescription = "失败数")]
    public int FailedSteps { get; set; }

    [SugarColumn(ColumnName = "skipped_steps", ColumnDescription = "跳过数")]
    public int SkippedSteps { get; set; }

    [SugarColumn(ColumnName = "error_brief", Length = 512, IsNullable = true, ColumnDescription = "首个错误摘要，已脱敏")]
    public string? ErrorBrief { get; set; }

    [SugarColumn(ColumnName = "detail_file", Length = 384, IsNullable = true, ColumnDescription = "本报告独占的详情相对路径")]
    public string? DetailFile { get; set; }

    [SugarColumn(ColumnName = "detail_state", Length = 16, ColumnDescription = "ready、partial、expired、failed或missing")]
    public string DetailState { get; set; } = "";

    [SugarColumn(ColumnName = "expires_at", IsNullable = true, ColumnDescription = "详情到期时间")]
    public DateTime? ExpiresAt { get; set; }
}
