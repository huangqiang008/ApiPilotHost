namespace TestPilot.Api.Dtos.Environments;

public sealed record EnvironmentDto(
    string Id,
    string Name,
    string BaseUrl,
    Dictionary<string, string> Headers,
    Dictionary<string, string> Variables,
    List<TestPilotRoleCredential> RoleCredentials,
    RequestSigningDto? Signing,
    EnvironmentAuthDto? Authentication)
{
    internal static EnvironmentDto From(TestPilotEnvironment source) => new(
        source.Id,
        source.Name,
        source.BaseUrl,
        source.Headers,
        source.Variables,
        source.RoleCredentials,
        RequestSigningDto.From(source.Signing),
        EnvironmentAuthDto.From(source.Authentication));
}

public sealed record EnvironmentAuthDto(string[] ExemptApiIds, LoginSettingsDto? Login, bool NoDefault)
{
    internal static EnvironmentAuthDto? From(EnvironmentAuth? auth) => auth == null ? null :
        new(auth.ExemptApiIds, auth.Login is not { } login ? null :
            new(login.ApiId, login.TokenPath, login.SuccessPath, login.SuccessValue, login.HeaderName,
                login.Prefix, login.LifetimeMinutes, login.Accounts.Select(a => a.Role).ToArray()), auth.NoDefault);
}
public sealed record LoginSettingsDto(string ApiId, string TokenPath, string? SuccessPath, string? SuccessValue,
    string HeaderName, string Prefix, int LifetimeMinutes, string[] Roles);

public sealed record LoginTestDto(bool Passed, string Message);

public sealed record RequestSigningDto(string PathPrefix, string ExcludedSuffix, string[] HeaderNames, string Script, bool HasSecret)
{
    internal static RequestSigningDto? From(RequestSigning? signing) => signing == null ? null :
        new(signing.PathPrefix, signing.Rule.ExcludedSuffix, signing.Rule.HeaderNames, signing.Rule.Source, signing.Secret.Length > 0);
}
