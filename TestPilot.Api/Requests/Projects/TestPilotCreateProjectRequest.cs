namespace TestPilot.Api.Requests.Projects;

/// <summary>新建或编辑项目请求。</summary>
public sealed class TestPilotCreateProjectRequest
{
    /// <summary>源码工作区目录或 .csproj 文件，可选；编辑时留空解除绑定。</summary>
    public string? SourcePath { get; set; }
    /// <summary>项目名称。</summary>
    public string Name { get; set; } = "";
}
