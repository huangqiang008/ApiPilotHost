using SqlSugar;

namespace TestPilot.Database;

/// <summary>批次条目。每批每个排队计划一行。</summary>
[SugarTable("av_batch_item")]
[SugarIndex("ix_av_batch_item_1", nameof(ProjectId), OrderByType.Asc, nameof(PlanId), OrderByType.Asc, nameof(Status), OrderByType.Asc)]
[SugarIndex("ix_av_batch_item_2", nameof(ProjectId), OrderByType.Asc, nameof(RunId), OrderByType.Asc)]
[SugarIndex("ix_av_batch_item_3", nameof(ProjectId), OrderByType.Asc, nameof(PinnedFile), OrderByType.Asc)]
[SugarIndex("ix_av_batch_item_4", nameof(ProjectId), OrderByType.Asc, nameof(ErrorsFile), OrderByType.Asc)]
public sealed class BatchItemRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "batch_id", IsPrimaryKey = true, Length = 128, ColumnDescription = "批次ID")]
    public string BatchId { get; set; } = "";

    [SugarColumn(ColumnName = "seq", IsPrimaryKey = true, ColumnDescription = "执行顺序，从0开始")]
    public int Seq { get; set; }

    [SugarColumn(ColumnName = "plan_id", Length = 128, ColumnDescription = "计划逻辑引用")]
    public string PlanId { get; set; } = "";

    [SugarColumn(ColumnName = "plan_version", ColumnDescription = "启动时版本")]
    public long PlanVersion { get; set; }

    [SugarColumn(ColumnName = "pinned_file", Length = 384, IsNullable = true, ColumnDescription = "排队及执行期间固定的计划文件相对路径")]
    public string? PinnedFile { get; set; }

    [SugarColumn(ColumnName = "name", Length = 255, ColumnDescription = "当时计划名称")]
    public string Name { get; set; } = "";

    [SugarColumn(ColumnName = "status", Length = 32, ColumnDescription = "排队、执行或终态")]
    public string Status { get; set; } = "";

    [SugarColumn(ColumnName = "run_id", Length = 128, IsNullable = true, ColumnDescription = "报告逻辑引用")]
    public string? RunId { get; set; }

    [SugarColumn(ColumnName = "errors_file", Length = 384, IsNullable = true, ColumnDescription = "预检错误列表相对路径")]
    public string? ErrorsFile { get; set; }
}
