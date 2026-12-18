using SqlSugar;

namespace TestPilot.Database;

/// <summary>工作台配置。全库一行，指定默认项目和 MCP 开关。</summary>
[SugarTable("av_workspace")]
[SugarIndex("ix_av_workspace_1", nameof(DefaultProjectId), OrderByType.Asc)]
public sealed class WorkspaceRow
{
    [SugarColumn(ColumnName = "singleton_id", IsPrimaryKey = true, ColumnDescription = "固定为1")]
    public int SingletonId { get; set; }

    [SugarColumn(ColumnName = "default_project_id", IsNullable = true, ColumnDescription = "默认项目，个人选择保存在会话")]
    public long? DefaultProjectId { get; set; }

    [SugarColumn(ColumnName = "mcp_enabled", ColumnDescription = "MCP开关")]
    public bool McpEnabled { get; set; }

    [SugarColumn(ColumnName = "schema_version", ColumnDescription = "表结构版本")]
    public int SchemaVersion { get; set; }
}
