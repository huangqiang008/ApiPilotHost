using System.Text.Json.Nodes;

namespace TestPilot.Api.Models.Plans;

public sealed record SharedProfile(string Id, string EnvironmentId, int Version, string Name,
    JsonObject Variables, Dictionary<string, string> Headers, string? DefaultRole, DateTimeOffset CreatedAt);

public sealed record ProfileBinding(string ProjectId, string EnvironmentId, string Id, int Version,
    Dictionary<string, string> Parameters, bool UseRole);
