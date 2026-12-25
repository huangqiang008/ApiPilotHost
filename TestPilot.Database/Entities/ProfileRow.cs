using SqlSugar;

namespace TestPilot.Database;

[SugarTable("av_profile")]
public sealed class ProfileRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true)]
    public long ProjectId { get; set; }
    [SugarColumn(ColumnName = "environment_id", Length = 128, IsPrimaryKey = true)]
    public string EnvironmentId { get; set; } = "";
    [SugarColumn(ColumnName = "profile_id", Length = 64, IsPrimaryKey = true)]
    public string ProfileId { get; set; } = "";
    [SugarColumn(ColumnName = "version", IsPrimaryKey = true)]
    public int Version { get; set; }
    [SugarColumn(ColumnName = "name", Length = 80)]
    public string Name { get; set; } = "";
    [SugarColumn(ColumnName = "created_at")]
    public DateTime CreatedAt { get; set; }
    [SugarColumn(ColumnName = "profile_file", Length = 384)]
    public string ProfileFile { get; set; } = "";
}
