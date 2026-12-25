namespace TestPilot.Api.Dtos.Preparations;

public sealed record PreparationItemDto(string PlanId, string Name, string Category, string EnvironmentId, DateTimeOffset UpdatedAt,
    string Revision, IEnumerable<TestPilotPlanParameter> Parameters, Dictionary<string, string> InheritedHeaders,
    List<string> Unsupported, List<string> Errors, List<string> PendingConfirmations,
    IEnumerable<ParameterSourceDto> ParameterSources, int? DataRowsVersion, List<TestPilotDataRow> DataRows, IEnumerable<InputOrigin> Origins);

public sealed record ParameterSourceDto(string ApiId, System.Text.Json.Nodes.JsonNode? Body,
    System.Text.Json.JsonElement? RequestSchema);
