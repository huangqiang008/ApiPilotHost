namespace TestPilot.Api.Requests.Environments;

public sealed class SaveEnvironmentRequest
{
    public string Name { get; init; } = "";
    public string BaseUrl { get; init; } = "";
    public Dictionary<string, string> Headers { get; init; } = new();
    public Dictionary<string, string> Variables { get; init; } = new();
    public List<RoleCredentialRequest> RoleCredentials { get; init; } = new();
    public RequestSigningInput? Signing { get; init; }
    public EnvironmentAuthInput? Authentication { get; init; }
}

public sealed record EnvironmentAuthInput(string[] ExemptApiIds, LoginSettingsInput? Login, bool NoDefault = false);
public sealed record LoginSettingsInput(string ApiId, string TokenPath, string? SuccessPath, string? SuccessValue,
    string HeaderName, string Prefix, int LifetimeMinutes, LoginAccountInput[] Accounts);
public sealed record LoginAccountInput(string Role, System.Text.Json.Nodes.JsonObject? Input);

public sealed record RequestSigningInput(bool? Enabled, string? PathPrefix, string? Secret,
    string? Script = null, string? ExcludedSuffix = null, bool ClearSecret = false);

public sealed record CheckSigningRequest(string Script, bool NamesOnly = false);
