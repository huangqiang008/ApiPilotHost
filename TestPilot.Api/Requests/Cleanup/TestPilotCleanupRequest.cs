
namespace TestPilot.Api.Requests.Cleanup;

/// <summary>指定当前项目和清理类别。All 覆盖整个类别，不能同时指定 ID。GenerationIds 只适用于计划清理。</summary>
public sealed class TestPilotCleanupRequest
{
    public string ProjectId { get; set; } = "";
    public string Kind { get; set; } = "";
    public List<string> Ids { get; set; } = new();
    public List<string> GenerationIds { get; set; } = new();
    public bool All { get; set; }
}
