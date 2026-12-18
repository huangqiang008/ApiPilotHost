namespace TestPilot.Api.Requests.Projects;

public sealed class DirectoryRequest
{
    public string ProjectId { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Mode { get; set; } = "groups";
    public string? ApiId { get; set; }
    public string? Category { get; set; }
    public string? GenerationId { get; set; }
    public string? Search { get; set; }
    public string? Status { get; set; }
    public DateTimeOffset? From { get; set; }
    public DateTimeOffset? Until { get; set; }
    public int Offset { get; set; }
}
