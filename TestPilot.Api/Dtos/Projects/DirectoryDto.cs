namespace TestPilot.Api.Dtos.Projects;

public sealed record DirectoryGroup(string Name, int Total, int Failed);
public sealed record DirectoryItem(string Id, string Name, string Category, int StepCount = 0,
    bool Unsupported = false, DateTimeOffset? StartedAt = null, string? Status = null, long ElapsedMs = 0,
    string? Method = null, string? Path = null);

public sealed class DirectoryDto
{
    public TestPilotOperation? Api { get; init; }
    public int Total { get; init; }
    public List<DirectoryGroup> Groups { get; init; } = [];
    public List<DirectoryItem> Items { get; init; } = [];
    public List<string> Ids { get; init; } = [];
}
