using System.Text.Json.Serialization;

namespace TestPilot.Api.Models.Projects;

/// <summary>
/// 接口工作台在本机磁盘上的工作区状态。
/// </summary>
internal sealed class TestPilotState
{
    /// <summary>持久化以项目为单位。Workspace 仅供初始化和默认项目读取。各客户端通过项目 ID 独立选择工作区。</summary>
    public List<TestPilotProject> Projects { get; set; } = new();
    public string ActiveProjectId { get; set; } = "local";
    [JsonIgnore]
    public TestPilotWorkspace Workspace
    {
        get => Projects.FirstOrDefault(project => project.Id == ActiveProjectId)?.Workspace ?? Projects[0].Workspace;
        set
        {
            var project = Projects.FirstOrDefault(candidate => candidate.Id == ActiveProjectId);
            if (project is null) Projects.Add(new TestPilotProject { Id = ActiveProjectId, Workspace = value });
            else project.Workspace = value;
        }
    }
    public bool McpEnabled { get; set; }
}
