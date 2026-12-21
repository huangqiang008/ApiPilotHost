using System.Text.Json.Nodes;

namespace TestPilot.Api.Models.Environments;

/// <summary>只保存获取令牌所需的配置。空角色代表默认身份。</summary>
public sealed record EnvironmentAuth(string[] ExemptApiIds, LoginSettings? Login, bool NoDefault = false)
{
    internal bool Exempt(string apiId) => Login?.ApiId.Equals(apiId, StringComparison.OrdinalIgnoreCase) == true ||
        ExemptApiIds.Contains(apiId, StringComparer.OrdinalIgnoreCase);
}

public sealed record LoginSettings(string ProjectId, string ApiId, string Method, string Path, string? ContentType,
    string TokenPath, string? SuccessPath, string? SuccessValue, string HeaderName, string Prefix, int LifetimeMinutes,
    LoginAccount[] Accounts)
{
    internal LoginAccount? Account(string? role) =>
        Accounts.FirstOrDefault(a => a.Role.Equals(role ?? "", StringComparison.OrdinalIgnoreCase));

    internal const string ChangedMessage = "自动登录接口已移除或变更，请在项目设置中重新确认登录接口和参数。";

    internal bool Matches(string projectId, TestPilotOperation? api) =>
        ProjectId == projectId && api?.Id == ApiId && api.Method == Method && api.Path == Path &&
        api.RequestContentType?.Split(';')[0].Trim().ToLowerInvariant() == ContentType;
}

public sealed record LoginAccount(string Role, JsonObject Input);
