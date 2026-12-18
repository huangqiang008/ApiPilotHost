using SqlSugar;

namespace TestPilot.Database;

/// <summary>角色凭据。每环境每角色一行。</summary>
[SugarTable("av_role_credential")]
public sealed class RoleCredentialRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "environment_id", IsPrimaryKey = true, Length = 128, ColumnDescription = "环境ID")]
    public string EnvironmentId { get; set; } = "";

    [SugarColumn(ColumnName = "role_key", IsPrimaryKey = true, Length = 80, ColumnDescription = "规范化角色名")]
    public string RoleKey { get; set; } = "";

    [SugarColumn(ColumnName = "role_name", Length = 80, ColumnDescription = "原始角色名")]
    public string RoleName { get; set; } = "";

    [SugarColumn(ColumnName = "header_name", Length = 128, ColumnDescription = "认证头名称")]
    public string HeaderName { get; set; } = "";

    [SugarColumn(ColumnName = "prefix", Length = 100, ColumnDescription = "认证前缀，保留尾部空格")]
    public string Prefix { get; set; } = "";

    [SugarColumn(ColumnName = "token", ColumnDataType = "text", ColumnDescription = "角色令牌原文")]
    public string Token { get; set; } = "";

    [SugarColumn(ColumnName = "pos", ColumnDescription = "角色顺序")]
    public int Pos { get; set; }
}
