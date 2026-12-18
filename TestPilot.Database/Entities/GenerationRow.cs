using SqlSugar;

namespace TestPilot.Database;

/// <summary>生成记录。每次生成一行，允许只有覆盖分析。</summary>
[SugarTable("av_generation")]
[SugarIndex("ix_av_generation_1", nameof(ProjectId), OrderByType.Asc, nameof(CreatedAt), OrderByType.Asc, nameof(GenerationId), OrderByType.Asc)]
[SugarIndex("ix_av_generation_2", nameof(ProjectId), OrderByType.Asc, nameof(DetailFile), OrderByType.Asc)]
public sealed class GenerationRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "generation_id", IsPrimaryKey = true, Length = 128, ColumnDescription = "生成ID")]
    public string GenerationId { get; set; } = "";

    [SugarColumn(ColumnName = "mode", Length = 32, ColumnDescription = "生成方式")]
    public string Mode { get; set; } = "";

    [SugarColumn(ColumnName = "title", Length = 255, ColumnDescription = "从目标提取的列表标题")]
    public string Title { get; set; } = "";

    [SugarColumn(ColumnName = "plan_count", ColumnDescription = "当前关联计划数，随增删维护")]
    public int PlanCount { get; set; }

    [SugarColumn(ColumnName = "gap_count", ColumnDescription = "未覆盖项数")]
    public int GapCount { get; set; }

    [SugarColumn(ColumnName = "detail_file", Length = 384, ColumnDescription = "目标、说明、来源和覆盖分析相对路径")]
    public string DetailFile { get; set; } = "";

    [SugarColumn(ColumnName = "created_at", ColumnDescription = "生成时间")]
    public DateTime CreatedAt { get; set; }

    [SugarColumn(ColumnName = "pos", ColumnDescription = "列表顺序")]
    public int Pos { get; set; }
}
