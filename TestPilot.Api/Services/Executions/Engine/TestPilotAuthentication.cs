using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    private static BusinessException InvalidAuth(string message) => new(FailureKind.Invalid, message);

    internal static EnvironmentAuth? ConfigureAuthentication(EnvironmentAuthInput? input, TestPilotEnvironment? old,
        TestPilotEnvironment env, TestPilotWorkspace workspace)
    {
        if (input == null)
        {
            if (old?.Authentication?.Login != null)
                throw InvalidAuth("此环境已使用自动登录，请刷新页面后保存完整认证配置。");
            return old?.Authentication;
        }
        if (input.ExemptApiIds == null || input.ExemptApiIds.Length > 500 ||
            input.ExemptApiIds.Any(id => !workspace.Apis.Exists(a => a.Id == id)))
            throw InvalidAuth("免认证接口须来自当前项目，最多选择 500 个。");
        var exempt = input.ExemptApiIds.Distinct().ToArray();
        if (input.Login is not { } spec) return exempt.Length == 0 && !input.NoDefault ? null : new(exempt, null, input.NoDefault);
        var api = workspace.Apis.SingleOrDefault(a => a.Id == spec.ApiId) ?? throw InvalidAuth("请从当前项目选择登录接口。");
        if (api.Method is not ("POST" or "GET") || api.Path.IndexOfAny(['{', '}', '?', '#', '\\']) >= 0 ||
            !Uri.TryCreate(new Uri(env.BaseUrl), "/" + api.Path.TrimStart('/'), out var uri) ||
            !IsSameOrigin(new Uri(env.BaseUrl), uri) || api.Path.StartsWith("//"))
            throw InvalidAuth("自动登录支持固定路径的 GET 或 POST 接口。");
        var media = api.RequestContentType?.Split(';')[0].Trim().ToLowerInvariant();
        if (media != null && !media.Contains("json") && media is not ("application/x-www-form-urlencoded" or "multipart/form-data"))
            throw InvalidAuth("登录请求体支持 JSON、普通表单及 multipart 文本字段。");
        if (!ValidPath(spec.TokenPath) || spec.TokenPath.Contains("{{") ||
            !string.IsNullOrEmpty(spec.SuccessPath) && (!ValidPath(spec.SuccessPath) || spec.SuccessPath.Contains("{{") ||
                string.IsNullOrEmpty(spec.SuccessValue)) || spec.LifetimeMinutes is < 1 or > 43200)
            throw InvalidAuth("请检查 Token 路径、登录成功条件和有效期（1–43200 分钟）。");
        var probe = new TestPilotEnvironment { RoleCredentials = [new() { Role = "login", HeaderName = spec.HeaderName, Prefix = spec.Prefix }] };
        if (TestPilotRoleCredentials.CheckConfiguration(probe).Count > 0 || env.Signing?.Generates(spec.HeaderName) == true ||
            spec.HeaderName.ToLowerInvariant() is "connection" or "transfer-encoding" or "proxy-authorization")
            throw InvalidAuth("自动登录请求头或前缀无效。");
        if (spec.Accounts is not { Length: > 0 and <= 51 }) throw InvalidAuth("请配置自动登录账号。");
        var accounts = new List<LoginAccount>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in spec.Accounts)
        {
            if (item?.Role == null || !names.Add(item.Role)) throw InvalidAuth("登录身份无效或重复。");
            if (item.Role.Length > 0)
            {
                var role = TestPilotRoleCredentials.Find(env, item.Role) ?? throw InvalidAuth("自动登录角色不存在。");
                if (role.Token.Length > 0) throw InvalidAuth("自动登录角色不能同时设置固定 Token。");
                role.HeaderName = spec.HeaderName;
                role.Prefix = spec.Prefix;
            }
            else if (input.NoDefault || env.Headers.ContainsKey(spec.HeaderName) || env.Headers.ContainsKey("token"))
                throw InvalidAuth("公共自动登录不能同时设置同名固定请求头或公共 Token。");
            var fields = item.Input;
            if (fields == null)
            {
                var previous = old?.Authentication?.Login;
                if (previous == null || old!.BaseUrl != env.BaseUrl || !previous.Matches(workspace.ProjectId, api) ||
                    previous.Account(item.Role) is not { } saved)
                    throw InvalidAuth("首次配置或变更服务地址、登录接口、角色后，请重新填写登录参数。");
                fields = saved.Input;
            }
            ValidateLoginInput(api, env, fields, workspace, spec.HeaderName);
            accounts.Add(new(item.Role, fields));
        }
        return new(exempt, new(workspace.ProjectId, api.Id, api.Method, api.Path, media, spec.TokenPath,
            spec.SuccessPath, spec.SuccessValue, spec.HeaderName, spec.Prefix, spec.LifetimeMinutes, accounts.ToArray()), input.NoDefault);
    }

    private static void ValidateLoginInput(TestPilotOperation api, TestPilotEnvironment env, JsonObject fields,
        TestPilotWorkspace workspace, string tokenHeader)
    {
        if (fields.ToJsonString().Length > 65536 || fields.Any(p => p.Key is not ("body" or "query" or "headers") ||
            p.Value is not JsonObject) || fields.Count == 0 || fields.All(p => p.Value!.AsObject().Count == 0))
            throw InvalidAuth("请填写登录参数，支持 body、query、headers 对象，每个账号最多 64 KB。");
        if (fields["headers"] is JsonObject headers && headers.Any(h => string.IsNullOrWhiteSpace(h.Key) ||
            h.Key.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_') || h.Value is not JsonValue ||
            h.Value.ToString().Any(char.IsControl) || h.Key.ToLowerInvariant() is "host" or "connection" or "transfer-encoding" ||
            h.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) || env.Signing?.Generates(h.Key) == true))
            throw InvalidAuth("登录请求头无效，不能覆盖传输头或签名头。");
        if (fields["body"] is { } body)
        {
            if (api.Method == "GET" || api.RequestContentType == null) throw InvalidAuth("所选登录接口没有请求体。");
            if (api.RequestContentType.Contains("json", StringComparison.OrdinalIgnoreCase) && api.RequestSchema is { } schema &&
                !ValidateJsonSchema(body, schema, workspace.Schemas, api.Id, out _))
                throw InvalidAuth("登录请求体不符合接口定义，请检查必填字段和类型。");
        }
        else if (api.RequestBodyRequired) throw InvalidAuth("登录接口需要填写请求体。");
        foreach (var p in api.Parameters.Where(p => p.Required))
        {
            if (p.In == "header" && (p.Name.Equals(tokenHeader, StringComparison.OrdinalIgnoreCase) ||
                env.Headers.ContainsKey(p.Name) && !IsCredentialHeader(env, p.Name) ||
                env.Signing?.Generates(p.Name) == true && SigningScripts.Applies(env.Signing, api.Path, null))) continue;
            if (fields[p.In == "header" ? "headers" : p.In]?[p.Name] == null)
                throw InvalidAuth($"请填写登录参数 {p.Name}。");
        }
    }

    private static bool Exempt(TestPilotEnvironment? env, TestPilotStep step) =>
        env?.Authentication is { } auth && (auth.Exempt(step.ApiId) ||
            auth.NoDefault && string.IsNullOrEmpty(step.AuthRole));

    private static LoginSettings? AutomaticLogin(TestPilotEnvironment? env, TestPilotStep step,
        RequestSigning? activeSigning, string? ignoredPlaceholder = null)
    {
        var login = env?.Authentication?.Login;
        if (login?.Account(step.AuthRole) == null || Exempt(env, step) || TestPilotRoleCredentials.IsAnonymous(step.AuthRole))
            return null;
        // 故意无效的令牌、显式空头和前序提取的凭据仍由步骤控制。
        if (step.Input["auth"] != null || step.Input["headers"] is JsonObject headers && headers.Any(h =>
            h.Key.Equals(login.HeaderName, StringComparison.OrdinalIgnoreCase)
                ? ignoredPlaceholder == null || h.Value?.ToString() != ignoredPlaceholder
                : SensitiveHeaders.Contains(h.Key) && activeSigning?.Generates(h.Key) != true)) return null;
        return login;
    }
}
