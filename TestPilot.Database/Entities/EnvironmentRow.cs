using SqlSugar;

namespace TestPilot.Database;

/// <summary>执行环境。环境基础信息、请求头和变量。</summary>
[SugarTable("av_environment")]
[SugarIndex("ix_av_environment_1", nameof(ProjectId), OrderByType.Asc, nameof(Pos), OrderByType.Asc)]
public sealed class EnvironmentRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "environment_id", IsPrimaryKey = true, Length = 128, ColumnDescription = "环境ID")]
    public string EnvironmentId { get; set; } = "";

    [SugarColumn(ColumnName = "name", Length = 255, ColumnDescription = "环境名")]
    public string Name { get; set; } = "";

    [SugarColumn(ColumnName = "base_url", Length = 1024, ColumnDescription = "服务地址")]
    public string BaseUrl { get; set; } = "";

    [SugarColumn(ColumnName = "headers_json", ColumnDataType = "text", ColumnDescription = "请求头 JSON")]
    public string HeadersJson { get; set; } = "{}";

    [SugarColumn(ColumnName = "variables_json", ColumnDataType = "text", ColumnDescription = "环境变量 JSON")]
    public string VariablesJson { get; set; } = "{}";

    [SugarColumn(ColumnName = "private_file", Length = 384, IsNullable = true)]
    public string? PrivateFile { get; set; }

    [SugarColumn(ColumnName = "pos", ColumnDescription = "环境顺序")]
    public int Pos { get; set; }
}
