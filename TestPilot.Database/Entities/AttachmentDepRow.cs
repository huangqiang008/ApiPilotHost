using SqlSugar;

namespace TestPilot.Database;

/// <summary>附件依赖。每个计划文件与其共享依赖一行，同一文件内重复使用只记一次。</summary>
[SugarTable("av_attachment_dep")]
[SugarIndex("ix_av_attachment_dep_1", nameof(ProjectId), OrderByType.Asc, nameof(ChildFile), OrderByType.Asc)]
public sealed class AttachmentDepRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "owner_file", Length = 384, IsPrimaryKey = true, ColumnDescription = "计划文件相对路径")]
    public string OwnerFile { get; set; } = "";

    [SugarColumn(ColumnName = "child_file", Length = 384, IsPrimaryKey = true, ColumnDescription = "冻结接口、模型或上传文件相对路径")]
    public string ChildFile { get; set; } = "";
}
