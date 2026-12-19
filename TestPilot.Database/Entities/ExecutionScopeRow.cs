using SqlSugar;

namespace TestPilot.Database;

/// <summary>附加表，旧版 v5 记录没有对应行。摘要与明细分别保留。</summary>
[SugarTable("av_execution_scope")]
public sealed class ExecutionScopeRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true)]
    public long ProjectId { get; set; }
    [SugarColumn(ColumnName = "scope_id", IsPrimaryKey = true, Length = 160)]
    public string ScopeId { get; set; } = "";
    [SugarColumn(ColumnName = "scope_json", ColumnDataType = "text")]
    public string ScopeJson { get; set; } = "";
    [SugarColumn(ColumnName = "coverage_file", IsNullable = true, Length = 384)]
    public string? CoverageFile { get; set; }
    [SugarColumn(ColumnName = "expires_at", IsNullable = true)]
    public DateTime? ExpiresAt { get; set; }
}
