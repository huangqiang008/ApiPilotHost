namespace TestPilot.Api.Models.ApiCatalog;

/// <summary>一次扫描相对于原目录的差异。前三个列表存放接口 ID，AffectedPlans 存放需复查的计划 ID。</summary>
public sealed class TestPilotScanChanges
{
    public DateTimeOffset ScannedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<string> Added { get; set; } = new();
    public List<string> Changed { get; set; } = new();
    public List<string> Removed { get; set; } = new();
    public List<string> AffectedPlans { get; set; } = new();
}
