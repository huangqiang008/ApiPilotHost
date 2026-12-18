using SqlSugar;

namespace TestPilot.Database;

/// <summary>附件目录。每份实际文件一行，控制校验、复用和回收。</summary>
[SugarTable("av_attachment")]
[SugarIndex("uk_av_attachment_1", nameof(StorageKey), OrderByType.Asc, true)]
[SugarIndex("uk_av_attachment_2", nameof(ProjectId), OrderByType.Asc, nameof(Kind), OrderByType.Asc, nameof(DedupHash), OrderByType.Asc, true)]
[SugarIndex("ix_av_attachment_3", nameof(ProjectId), OrderByType.Asc, nameof(State), OrderByType.Asc, nameof(GcAfter), OrderByType.Asc)]
public sealed class AttachmentRow
{
    [SugarColumn(ColumnName = "project_id", IsPrimaryKey = true, ColumnDescription = "所属项目")]
    public long ProjectId { get; set; }

    [SugarColumn(ColumnName = "attachment_id", IsPrimaryKey = true, ColumnDescription = "应用生成的UUID，按16字节保存")]
    public byte[] AttachmentId { get; set; } = [];

    [SugarColumn(ColumnName = "kind", Length = 24, ColumnDescription = "文件用途")]
    public string Kind { get; set; } = "";

    [SugarColumn(ColumnName = "storage_key", Length = 384, ColumnDescription = "相对存储键，包含项目目录和随机文件ID")]
    public string StorageKey { get; set; } = "";

    [SugarColumn(ColumnName = "format_version", ColumnDescription = "文件结构版本")]
    public int FormatVersion { get; set; }

    [SugarColumn(ColumnName = "codec", Length = 16, ColumnDescription = "压缩方式，none或gzip")]
    public string Codec { get; set; } = "";

    [SugarColumn(ColumnName = "key_version", Length = 64, IsNullable = true, ColumnDescription = "加密密钥版本，空为未加密")]
    public string? KeyVersion { get; set; }

    [SugarColumn(ColumnName = "content_hash", ColumnDescription = "原始内容SHA-256")]
    public byte[] ContentHash { get; set; } = [];

    [SugarColumn(ColumnName = "stored_hash", ColumnDescription = "实际存储字节SHA-256")]
    public byte[] StoredHash { get; set; } = [];

    [SugarColumn(ColumnName = "dedup_hash", IsNullable = true, ColumnDescription = "共享文件填内容摘要，独占文件留空")]
    public byte[]? DedupHash { get; set; }

    [SugarColumn(ColumnName = "raw_bytes", ColumnDescription = "原始字节数")]
    public long RawBytes { get; set; }

    [SugarColumn(ColumnName = "stored_bytes", ColumnDescription = "实际占用字节数")]
    public long StoredBytes { get; set; }

    [SugarColumn(ColumnName = "state", Length = 16, ColumnDescription = "ready、missing或deleting")]
    public string State { get; set; } = "";

    [SugarColumn(ColumnName = "created_at", ColumnDescription = "首次提交时间")]
    public DateTime CreatedAt { get; set; }

    [SugarColumn(ColumnName = "gc_after", IsNullable = true, ColumnDescription = "允许检查回收的最早时间")]
    public DateTime? GcAfter { get; set; }
}
