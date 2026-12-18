using SqlSugar;

namespace TestPilot.Database;

/// <summary>最近执行结果。每个执行过的在用计划最多一行。</summary>
[SugarTable("av_latest_result")]
[SugarIndex("ix_av_latest_result_1", nameof(ProjectId), OrderByType.Asc, nameof(Status), OrderByType.Asc, nameof(PlanId), OrderByType.Asc)]
public sealed class LatestResultRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "plan_id", IsPrimaryKey = true, Length = 128, ColumnDescription = "计划ID")]
    public string PlanId { get; set; } = "";

    [SugarColumn(ColumnName = "run_id", Length = 128, IsNullable = true, ColumnDescription = "历史报告逻辑标识，可在裁剪后保留")]
    public string? RunId { get; set; }

    [SugarColumn(ColumnName = "status", Length = 32, ColumnDescription = "最近终态")]
    public string Status { get; set; } = "";

    [SugarColumn(ColumnName = "started_at", ColumnDescription = "开始时间")]
    public DateTime StartedAt { get; set; }

    [SugarColumn(ColumnName = "start_ticks", ColumnDescription = "与报告相同的开始刻度")]
    public long StartTicks { get; set; }

    [SugarColumn(ColumnName = "environment_id", Length = 128, ColumnDescription = "环境ID")]
    public string EnvironmentId { get; set; } = "";

    [SugarColumn(ColumnName = "environment_name", Length = 255, ColumnDescription = "当时环境名")]
    public string EnvironmentName { get; set; } = "";
}
