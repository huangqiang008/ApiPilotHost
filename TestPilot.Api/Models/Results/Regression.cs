namespace TestPilot.Api.Models.Results;

public sealed record RegressionRequest(string ProjectId, string Action, string? Target = null,
    string? Baseline = null, string[]? Ignore = null, string? Mode = null, string? From = null,
    string? To = null, int Offset = 0);

public sealed record TestPoint(string Id, string Title, string Expected, List<string> SourceIds);
public sealed record PointCheck(string PointId, string StepId, int AssertionIndex, string? RowId = null);
public sealed record ResourceSetup(string Name, string IdVariable, string Policy, string? CleanupStepId = null);
public sealed record CreatedResource(string Id, string Name, string StepId, string? RowId, string? Key,
    DateTimeOffset CreatedAt, string Status, string? CleanupStepId, string? Detail = null);
public sealed record CleanupRequest(string ProjectId, string RunId, string ResourceId, string Revision);
public sealed record Diagnosis(string Category, string Evidence, string Recommendation);
