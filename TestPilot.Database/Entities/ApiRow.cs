using SqlSugar;

namespace TestPilot.Database;

/// <summary>接口目录。当前接口一行，供列表和变更检测。</summary>
[SugarTable("av_api")]
[SugarIndex("ix_av_api_1", nameof(ProjectId), OrderByType.Asc, nameof(GroupName), OrderByType.Asc, nameof(Pos), OrderByType.Asc)]
[SugarIndex("uk_av_api_project_id", nameof(ProjectId), OrderByType.Asc, nameof(Id), OrderByType.Asc, true)]
public sealed class ApiRow
{
    [SugarColumn(ColumnName = "id", IsPrimaryKey = true, IsIdentity = true, ColumnDescription = "接口自增主键")]
    public long Id { get; set; }

    [SugarColumn(ColumnName = "project_id", ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "api_id", Length = 1024, ColumnDescription = "完整接口标识")]
    public string ApiId { get; set; } = "";

    [SugarColumn(ColumnName = "method", Length = 16, ColumnDescription = "请求方法")]
    public string Method { get; set; } = "";

    [SugarColumn(ColumnName = "path", Length = 1024, ColumnDescription = "请求路径")]
    public string Path { get; set; } = "";

    [SugarColumn(ColumnName = "name", Length = 255, ColumnDescription = "列表展示名称")]
    public string Name { get; set; } = "";

    [SugarColumn(ColumnName = "group_name", Length = 255, ColumnDescription = "分组")]
    public string GroupName { get; set; } = "";

    [SugarColumn(ColumnName = "pos", ColumnDescription = "排序")]
    public int Pos { get; set; }

    [SugarColumn(ColumnName = "spec_json", ColumnDataType = "text", ColumnDescription = "完整接口定义及说明")]
    public string SpecJson { get; set; } = "";

    [SugarColumn(ColumnName = "synced_at", IsNullable = true, ColumnDescription = "最近同步")]
    public DateTime? SyncedAt { get; set; }
}
