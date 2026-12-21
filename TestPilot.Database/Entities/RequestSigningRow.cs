using SqlSugar;

namespace TestPilot.Database;

/// <summary>只有启用了请求签名的环境才有记录。</summary>
[SugarTable("av_request_signing")]
public sealed class RequestSigningRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true)]
    public long ProjectId { get; set; }
    [SugarColumn(ColumnName = "environment_id", IsPrimaryKey = true, Length = 128)]
    public string EnvironmentId { get; set; } = "";
    [SugarColumn(ColumnName = "path_prefix", Length = 1024)]
    public string PathPrefix { get; set; } = "";
    [SugarColumn(ColumnName = "secret", ColumnDataType = "text")]
    public string Secret { get; set; } = "";
}

// 独立扩展表兼容仅有 av_request_signing 的 v5 库。
[SugarTable("av_signing_script")]
public sealed class SigningScriptRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true)]
    public long ProjectId { get; set; }
    [SugarColumn(ColumnName = "environment_id", IsPrimaryKey = true, Length = 128)]
    public string EnvironmentId { get; set; } = "";
    [SugarColumn(ColumnName = "script_json", ColumnDataType = "text")]
    public string ScriptJson { get; set; } = "";
}
