using System.Text.Json.Nodes;

namespace TestPilot.Api.Models.Plans;

public sealed record AttachmentSpec(string Format, string? Sheet = null);
public sealed record SetupLookup(string MatchesPath, string IdPath, string CreateStepId);
public sealed record TemplateCopy(string SourceId, string Version, string[] Setup, string[] Cleanup,
    Dictionary<string, string> Fingerprints, Dictionary<string, string> Parameters,
    Dictionary<string, string>? TargetParameters = null);
public sealed record SetupTemplate(string Name, string LastStepId);
public sealed record StateTransition(string BeforeStepId, string AfterStepId, string Path,
    JsonNode From, JsonNode To, bool Rejected = false);
