using System.Text.Json.Nodes;

namespace TestPilot.Api.Dtos.Preparations;

public sealed record ProfileDraft(string Name, JsonObject Variables, Dictionary<string, string> Headers, string? DefaultRole);
public sealed record ReuseRequest(string ProjectId, string EnvironmentId, string Action, string[] PlanIds,
    string? Id = null, int Version = 0, ProfileDraft? Draft = null, Dictionary<string, string>? Parameters = null,
    bool UseRole = false, string? PreviewRevision = null);
public sealed record ReusePreview(string Revision, List<string> Changes, bool Saved);
