namespace TestPilot.Api.Dtos.Projects;

/// <summary>项目列表中的轻量摘要。</summary>
public sealed class TestPilotProjectSummary
{
    /// <summary>项目标识。</summary>
    public string Id { get; set; } = "";
    /// <summary>项目名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>绑定的源码目录或项目文件。</summary>
    internal string? Binding { get; set; }
    public string? SourcePath => ProjectSource.PathOf(Binding);
    public string SourceMode => ProjectSource.Mode(Binding);
    /// <summary>当前项目数据文件所在的目录。</summary>
    public string DataDirectory { get; set; } = "";
    /// <summary>接口数量。</summary>
    public int ApiCount { get; set; }
    /// <summary>计划数量。</summary>
    public int PlanCount { get; set; }
    /// <summary>环境数量。</summary>
    public int EnvironmentCount { get; set; }
    /// <summary>执行记录数量。</summary>
    public int RunCount { get; set; }
    /// <summary>项目名称及源码绑定的编辑版本。</summary>
    public string Revision => RevisionHash.Project(Id, Name, Binding);
    /// <summary>是否为新标签页首次打开的默认项目。</summary>
    public bool Active { get; set; }
}
