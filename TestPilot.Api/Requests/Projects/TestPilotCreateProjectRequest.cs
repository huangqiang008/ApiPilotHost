namespace TestPilot.Api.Requests.Projects;

/// <summary>新建或编辑项目请求。</summary>
public sealed class TestPilotCreateProjectRequest
{
    /// <summary>源码工作区目录或 .csproj 文件，可选；编辑时留空解除绑定。</summary>
    public string? SourcePath { get; set; }
    public string? SourceMode { get; set; }
    /// <summary>编辑时传项目列表中的版本，新建时省略。</summary>
    public string? Revision { get; set; }
    /// <summary>项目名称。</summary>
    public string Name { get; set; } = "";
}
