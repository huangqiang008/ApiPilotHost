using SqlSugar;

namespace TestPilot.Database;

/// <summary>附件目录。每份实际文件一行，控制校验、复用和回收。</summary>
[SugarTable("av_attachment")]
[SugarIndex("uk_av_attachment_1", nameof(ProjectId), OrderByType.Asc, nameof(StorageKey), OrderByType.Asc, true)]
[SugarIndex("uk_av_attachment_2", nameof(ProjectId), OrderByType.Asc, nameof(Kind), OrderByType.Asc, nameof(DedupHash), OrderByType.Asc, true)]
[SugarIndex("ix_av_attachment_3", nameof(ProjectId), OrderByType.Asc, nameof(State), OrderByType.Asc, nameof(GcAfter), OrderByType.Asc)]
public sealed class AttachmentRow
{
    [SugarColumn(ColumnName = "attachment_id", IsPrimaryKey = true, IsIdentity = true, ColumnDescription = "附件自增主键")]
    public long AttachmentId { get; set; }

    [SugarColumn(ColumnName = "project_id", ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "kind", Length = 24, ColumnDescription = "文件用途")]
    public string Kind { get; set; } = "";

    [SugarColumn(ColumnName = "storage_key", Length = 384, ColumnDescription = "相对存储键，包含项目目录和随机文件ID")]
    public string StorageKey { get; set; } = "";

    [SugarColumn(ColumnName = "format_version", ColumnDescription = "文件结构版本")]
    public int FormatVersion { get; set; }

    [SugarColumn(ColumnName = "content_hash", ColumnDataType = "char(64)", ColumnDescription = "原始内容 SHA-256 十六进制文本")]
    public string ContentHash { get; set; } = "";

    [SugarColumn(ColumnName = "dedup_hash", ColumnDataType = "char(64)", IsNullable = true, ColumnDescription = "共享文件去重摘要，上传时包含扩展名，独占文件留空")]
    public string? DedupHash { get; set; }

    [SugarColumn(ColumnName = "raw_bytes", ColumnDescription = "原始字节数")]
    public long RawBytes { get; set; }

    [SugarColumn(ColumnName = "state", Length = 16, ColumnDescription = "ready、missing或deleting")]
    public string State { get; set; } = "";

    [SugarColumn(ColumnName = "created_at", ColumnDescription = "首次提交时间")]
    public DateTime CreatedAt { get; set; }

    [SugarColumn(ColumnName = "gc_after", IsNullable = true, ColumnDescription = "允许检查回收的最早时间")]
    public DateTime? GcAfter { get; set; }
}
