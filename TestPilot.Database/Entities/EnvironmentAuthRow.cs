using SqlSugar;

namespace TestPilot.Database;

[SugarTable("av_environment_auth")]
public sealed class EnvironmentAuthRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true)]
    public long ProjectId { get; set; }
    [SugarColumn(ColumnName = "environment_id", IsPrimaryKey = true, Length = 128)]
    public string EnvironmentId { get; set; } = "";
    [SugarColumn(ColumnName = "auth_json", ColumnDataType = "text")]
    public string AuthJson { get; set; } = "";
}
