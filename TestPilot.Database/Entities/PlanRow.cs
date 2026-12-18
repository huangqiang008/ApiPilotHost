using SqlSugar;

namespace TestPilot.Database;

/// <summary>测试计划。当前计划一行，参数和有序步骤放入同一版本附件。</summary>
[SugarTable("av_plan")]
[SugarIndex("ix_av_plan_1", nameof(ProjectId), OrderByType.Asc, nameof(Category), OrderByType.Asc, nameof(Pos), OrderByType.Asc, nameof(PlanId), OrderByType.Asc)]
[SugarIndex("ix_av_plan_2", nameof(ProjectId), OrderByType.Asc, nameof(Pos), OrderByType.Asc, nameof(PlanId), OrderByType.Asc)]
[SugarIndex("ix_av_plan_3", nameof(ProjectId), OrderByType.Asc, nameof(GenerationId), OrderByType.Asc)]
[SugarIndex("ix_av_plan_4", nameof(ProjectId), OrderByType.Asc, nameof(PlanFile), OrderByType.Asc)]
public sealed class PlanRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "plan_id", IsPrimaryKey = true, Length = 128, ColumnDescription = "计划ID")]
    public string PlanId { get; set; } = "";

    [SugarColumn(ColumnName = "name", Length = 255, ColumnDescription = "计划名称")]
    public string Name { get; set; } = "";

    [SugarColumn(ColumnName = "category", Length = 60, ColumnDescription = "业务分类")]
    public string Category { get; set; } = "";

    [SugarColumn(ColumnName = "environment_id", Length = 128, ColumnDescription = "环境逻辑引用")]
    public string EnvironmentId { get; set; } = "";

    [SugarColumn(ColumnName = "generation_id", Length = 128, IsNullable = true, ColumnDescription = "来源生成记录")]
    public string? GenerationId { get; set; }

    [SugarColumn(ColumnName = "source", Length = 32, ColumnDescription = "来源类型")]
    public string Source { get; set; } = "";

    [SugarColumn(ColumnName = "pos", ColumnDescription = "列表顺序")]
    public int Pos { get; set; }

    [SugarColumn(ColumnName = "version", ColumnDescription = "计划版本，保存时比较并递增")]
    public long Version { get; set; }

    [SugarColumn(ColumnName = "step_count", ColumnDescription = "步骤总数")]
    public int StepCount { get; set; }

    [SugarColumn(ColumnName = "needs_review", ColumnDescription = "是否待复查")]
    public bool NeedsReview { get; set; }

    [SugarColumn(ColumnName = "plan_file", Length = 384, ColumnDescription = "当前版本计划附件相对路径")]
    public string PlanFile { get; set; } = "";

    [SugarColumn(ColumnName = "created_at", ColumnDescription = "创建时间")]
    public DateTime CreatedAt { get; set; }

    [SugarColumn(ColumnName = "updated_at", ColumnDescription = "最后修改时间")]
    public DateTime UpdatedAt { get; set; }
}
