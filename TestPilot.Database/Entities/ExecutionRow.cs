using SqlSugar;

namespace TestPilot.Database;

/// <summary>执行任务。每个后台任务一行，单计划或批次共用。</summary>
[SugarTable("av_execution")]
[SugarIndex("ix_av_execution_1", nameof(ProjectId), OrderByType.Asc, nameof(StartedAt), OrderByType.Asc, nameof(ExecutionId), OrderByType.Asc)]
[SugarIndex("ix_av_execution_2", nameof(Status), OrderByType.Asc, nameof(LeaseUntil), OrderByType.Asc)]
[SugarIndex("ix_av_execution_3", nameof(ProjectId), OrderByType.Asc, nameof(TargetId), OrderByType.Asc, nameof(Status), OrderByType.Asc)]
[SugarIndex("ix_av_execution_4", nameof(ProjectId), OrderByType.Asc, nameof(RunId), OrderByType.Asc)]
[SugarIndex("ix_av_execution_5", nameof(ProjectId), OrderByType.Asc, nameof(PinnedFile), OrderByType.Asc)]
public sealed class ExecutionRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "execution_id", IsPrimaryKey = true, Length = 128, ColumnDescription = "任务ID")]
    public string ExecutionId { get; set; } = "";

    [SugarColumn(ColumnName = "kind", Length = 32, ColumnDescription = "plan 或 batch")]
    public string Kind { get; set; } = "";

    [SugarColumn(ColumnName = "target_id", Length = 128, IsNullable = true, ColumnDescription = "单计划任务的计划 ID")]
    public string? TargetId { get; set; }

    [SugarColumn(ColumnName = "name", Length = 255, ColumnDescription = "启动时名称")]
    public string Name { get; set; } = "";

    [SugarColumn(ColumnName = "status", Length = 32, ColumnDescription = "任务状态")]
    public string Status { get; set; } = "";

    [SugarColumn(ColumnName = "plan_version", IsNullable = true, ColumnDescription = "单计划启动版本")]
    public long? PlanVersion { get; set; }

    [SugarColumn(ColumnName = "pinned_file", Length = 384, IsNullable = true, ColumnDescription = "单计划运行期间固定的计划文件相对路径")]
    public string? PinnedFile { get; set; }

    [SugarColumn(ColumnName = "run_id", Length = 128, IsNullable = true, ColumnDescription = "单计划报告或批次当前展示的报告")]
    public string? RunId { get; set; }

    [SugarColumn(ColumnName = "batch_id", Length = 128, IsNullable = true, ColumnDescription = "批次运行标识")]
    public string? BatchId { get; set; }

    [SugarColumn(ColumnName = "owner_id", Length = 128, IsNullable = true, ColumnDescription = "执行实例标识")]
    public string? OwnerId { get; set; }

    [SugarColumn(ColumnName = "lease_until", IsNullable = true, ColumnDescription = "执行租约截至时间")]
    public DateTime? LeaseUntil { get; set; }

    [SugarColumn(ColumnName = "error_brief", Length = 512, IsNullable = true, ColumnDescription = "脱敏错误摘要")]
    public string? ErrorBrief { get; set; }

    [SugarColumn(ColumnName = "started_at", ColumnDescription = "启动时间")]
    public DateTime StartedAt { get; set; }

    [SugarColumn(ColumnName = "finished_at", IsNullable = true, ColumnDescription = "终止时间")]
    public DateTime? FinishedAt { get; set; }
}
