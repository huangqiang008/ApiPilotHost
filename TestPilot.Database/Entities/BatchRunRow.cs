using SqlSugar;

namespace TestPilot.Database;

/// <summary>批次运行。每次批量运行一行。</summary>
[SugarTable("av_batch_run")]
[SugarIndex("ix_av_batch_run_1", nameof(ProjectId), OrderByType.Asc, nameof(StartedAt), OrderByType.Asc, nameof(BatchId), OrderByType.Asc)]
[SugarIndex("uk_av_batch_run_2", nameof(ProjectId), OrderByType.Asc, nameof(ExecutionId), OrderByType.Asc, true)]
public sealed class BatchRunRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "batch_id", IsPrimaryKey = true, Length = 128, ColumnDescription = "本次运行ID")]
    public string BatchId { get; set; } = "";

    [SugarColumn(ColumnName = "execution_id", Length = 128, ColumnDescription = "关联任务 ID")]
    public string ExecutionId { get; set; } = "";

    [SugarColumn(ColumnName = "name", Length = 255, ColumnDescription = "启动时名称")]
    public string Name { get; set; } = "";

    [SugarColumn(ColumnName = "status", Length = 32, ColumnDescription = "批次状态")]
    public string Status { get; set; } = "";

    [SugarColumn(ColumnName = "started_at", ColumnDescription = "批次开始")]
    public DateTime StartedAt { get; set; }

    [SugarColumn(ColumnName = "finished_at", IsNullable = true, ColumnDescription = "批次结束")]
    public DateTime? FinishedAt { get; set; }
}
