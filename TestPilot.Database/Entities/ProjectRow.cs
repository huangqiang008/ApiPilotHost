using SqlSugar;

namespace TestPilot.Database;

/// <summary>项目。每项目一行，管理设计修订号和当前目录。</summary>
[SugarTable("av_project")]
[SugarIndex("uk_av_project_1", nameof(ProjectUid), OrderByType.Asc, true)]
[SugarIndex("ix_av_project_2", nameof(Pos), OrderByType.Asc, nameof(ProjectId), OrderByType.Asc)]
public sealed class ProjectRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, IsIdentity = true, ColumnDescription = "内部项目键，供各表关联")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "project_uid", Length = 128, ColumnDescription = "对外项目ID，保留原字符串")]
    public string ProjectUid { get; set; } = "";

    [SugarColumn(ColumnName = "name", Length = 255, ColumnDescription = "项目名称")]
    public string Name { get; set; } = "";

    [SugarColumn(ColumnName = "source_path", Length = 1024, IsNullable = true, ColumnDescription = "源码或项目文件路径")]
    public string? SourcePath { get; set; }

    [SugarColumn(ColumnName = "pos", ColumnDescription = "项目顺序")]
    public int Pos { get; set; }

    [SugarColumn(ColumnName = "catalog_initialized", ColumnDescription = "已初始化或主动清空")]
    public bool CatalogInitialized { get; set; }

    [SugarColumn(ColumnName = "schemas_json", ColumnDataType = "text", IsNullable = true, ColumnDescription = "当前模型集合")]
    public string? SchemasJson { get; set; }

    [SugarColumn(ColumnName = "scan_json", ColumnDataType = "text", IsNullable = true, ColumnDescription = "最近扫描差异")]
    public string? ScanJson { get; set; }

    [SugarColumn(ColumnName = "design_revision", ColumnDescription = "计划、接口或生成记录变化时递增")]
    public long DesignRevision { get; set; }

    [SugarColumn(ColumnName = "environment_revision", ColumnDescription = "环境或角色变更时递增")]
    public long EnvironmentRevision { get; set; }

    [SugarColumn(ColumnName = "created_at", ColumnDescription = "创建时间")]
    public DateTime CreatedAt { get; set; }

    [SugarColumn(ColumnName = "updated_at", ColumnDescription = "项目资料更新时间")]
    public DateTime UpdatedAt { get; set; }

    [SugarColumn(ColumnName = "workspace_updated_at", ColumnDescription = "工作区更新时间")]
    public DateTime WorkspaceUpdatedAt { get; set; }
}
