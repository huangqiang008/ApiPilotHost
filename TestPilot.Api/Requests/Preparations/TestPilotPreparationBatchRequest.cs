using System.Text.Json.Serialization;

namespace TestPilot.Api.Requests.Preparations;

/// <summary>同一项目下的一次集中保存。所有条目共享环境版本，任一条冲突时整批不提交。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TestPilotPreparationBatchRequest
{
    public string ProjectId { get; set; } = "";
    public string EnvironmentRevision { get; set; } = "";
    public List<TestPilotPreparationItem> Items { get; set; } = new();
}
