using SqlSugar;

namespace TestPilot.Database;

/// <summary>计划接口关联。按当前计划与接口去重，反查受变更影响的计划。</summary>
[SugarTable("av_plan_api")]
[SugarIndex("ix_av_plan_api_1", nameof(ProjectId), OrderByType.Asc, nameof(ApiRowId), OrderByType.Asc, nameof(PlanId), OrderByType.Asc)]
public sealed class PlanApiRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "plan_id", IsPrimaryKey = true, Length = 128, ColumnDescription = "计划ID")]
    public string PlanId { get; set; } = "";

    [SugarColumn(ColumnName = "api_row_id", IsPrimaryKey = true, ColumnDescription = "同项目 av_api.id")]
    public long ApiRowId { get; set; }
}
