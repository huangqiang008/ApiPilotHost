namespace TestPilot.Api.Models.Projects;

/// <summary>
/// 本机 API 项目及其独立工作区摘要。
/// </summary>
public sealed class TestPilotProject
{
    /// <summary>项目稳定标识。</summary>
    public string Id { get; set; } = "local";
    /// <summary>项目名称。</summary>
    public string Name { get; set; } = "本地项目";
    /// <summary>源码工作区目录或 .csproj 文件。</summary>
    public string? SourcePath { get; set; }
    /// <summary>项目工作区数据。</summary>
    private TestPilotWorkspace? workspace;
    internal Func<TestPilotWorkspace>? Loader { get; set; }
    internal bool Loaded => workspace != null;
    public TestPilotWorkspace Workspace
    {
        get => workspace ??= Loader?.Invoke() ?? new TestPilotWorkspace();
        set => workspace = value;
    }
    /// <summary>项目创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>最近更新时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
