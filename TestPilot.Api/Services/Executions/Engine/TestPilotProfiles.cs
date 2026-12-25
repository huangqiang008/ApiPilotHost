using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    private static string[] PreparationSecrets(TestPilotEnvironment environment)
    {
        static IEnumerable<string> LoginValues(JsonNode? node)
        {
            if (node is JsonObject obj) return obj.SelectMany(pair => LoginValues(pair.Value));
            if (node is JsonArray array) return array.SelectMany(LoginValues);
            return node is JsonValue scalar && scalar.TryGetValue<string>(out var text) && text.Length > 0 ? [text] : [];
        }
        return Secrets(environment).Concat(environment.Authentication?.Login?.Accounts
            .SelectMany(account => LoginValues(account.Input)) ?? []).Distinct().ToArray();
    }

    internal static void CheckProfile(SharedProfile profile, TestPilotEnvironment environment)
    {
        if (string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 80 || profile.Name.Any(char.IsControl) ||
            profile.Variables == null || profile.Headers == null || profile.DefaultRole?.Length > 80 ||
            profile.DefaultRole?.Any(char.IsControl) == true || TestPilotRoleCredentials.IsAnonymous(profile.DefaultRole))
            throw new ArgumentException("请填写有效配置名称、普通变量、普通头和默认角色。");
        bool Blocked(string name) => SensitiveRequestName(name) || IsCredentialHeader(environment, name) ||
            environment.Signing?.Generates(name) == true ||
            environment.Authentication?.Login?.HeaderName.Equals(name, StringComparison.OrdinalIgnoreCase) == true ||
            Regex.IsMatch(name, "cookie|credential|password|secret|base64|token|api[-_]?key", RegexOptions.IgnoreCase);
        var secrets = PreparationSecrets(environment);
        bool Safe(string value) => Mask(value, secrets) == value && !value.Any(char.IsControl) && !value.Contains("{{") &&
            !Regex.IsMatch(value, @"^(Bearer |Basic |data:|eyJ[\w-]+\.)", RegexOptions.IgnoreCase);
        if (!Safe(profile.Name) || profile.DefaultRole != null && !Safe(profile.DefaultRole))
            throw new ArgumentException("共享配置名称或角色不应包含敏感值或模板。");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in profile.Variables)
        {
            if (value is JsonObject reference && reference.Count == 1 && reference["environment"] is JsonValue source &&
                source.TryGetValue<string>(out var field) && environment.Variables.TryGetValue(field, out var resolved) && Safe(resolved) && !Blocked(field) &&
                !Blocked(name) && Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_.-]{0,79}\z") && keys.Add(name)) continue;
            if (!keys.Add(name) || !Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_.-]{0,79}\z") || Blocked(name) ||
                value is not JsonValue scalar || !Safe(scalar.ToString()))
                throw new ArgumentException("共享变量仅支持非敏感标量，禁止凭据、文件、嵌套值或模板。");
        }
        keys.Clear();
        using var request = new HttpRequestMessage();
        foreach (var (name, value) in profile.Headers)
        {
            if (!keys.Add(name) || Blocked(name) || name.Length > 128 ||
                Regex.IsMatch(name, "^(Host|Content-.*|Connection|Upgrade|Transfer-Encoding|Expect|TE|Trailer|Proxy-.*|Accept-Encoding)$", RegexOptions.IgnoreCase) ||
                string.IsNullOrWhiteSpace(value) || !Safe(value) || !request.Headers.TryAddWithoutValidation(name, value))
                throw new ArgumentException("共享请求头重复、不合法或由认证、签名及客户端管理。");
        }
    }

    // 先给临时参数填默认值，再走原数据组展开和类型校验。原计划及工作区均保持不变。
    internal static (TestPilotPlan Plan, TestPilotWorkspace Workspace) ResolveProfile(TestPilotPlan plan, TestPilotWorkspace workspace)
    {
        if (plan.Profile is not { } binding) return (plan, workspace);
        if (binding.ProjectId != workspace.ProjectId || binding.EnvironmentId != plan.EnvironmentId || binding.Parameters == null)
            throw new ArgumentException("共享配置不属于当前项目或环境，请重新绑定或解除。");
        var profile = workspace.Profiles.SingleOrDefault(p => p.Id == binding.Id && p.EnvironmentId == binding.EnvironmentId && p.Version == binding.Version)
            ?? throw new ArgumentException("未找到已绑定的共享配置版本，请检查备份。");
        var original = workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId)
            ?? throw new ArgumentException("绑定的执行环境已移除。");
        CheckProfile(profile, original);
        var env = JsonSerializer.Deserialize<TestPilotEnvironment>(JsonSerializer.SerializeToUtf8Bytes(original))!;
        foreach (var (key, value) in profile.Headers) env.Headers[key] = value;
        var parameters = plan.Parameters.ToList();
        foreach (var (name, key) in binding.Parameters)
        {
            var i = parameters.FindIndex(p => p.Name == name);
            if (i < 0 || parameters[i].Type == "file" || SensitiveRequestName(name) || string.IsNullOrEmpty(key) ||
                !profile.Variables.TryGetPropertyValue(key, out var value))
                throw new ArgumentException($"参数 {name} 无法绑定此共享变量。");
            bool UsesCredential(JsonNode? node) => FindVariables(node).Contains(name, StringComparer.OrdinalIgnoreCase);
            if (plan.Steps.Any(s => UsesCredential(s.Input["auth"]) || UsesCredential(s.Input["cookies"]) ||
                s.Input["headers"] is JsonObject hs && hs.Any(h => (IsCredentialHeader(env, h.Key) || SensitiveRequestName(h.Key)
                    || env.Signing?.Generates(h.Key) == true) && UsesCredential(h.Value))))
                throw new ArgumentException($"认证或签名输入 {name} 不能绑定共享值。");
            if (parameters[i].Value != null) continue;
            if (value is JsonObject reference)
            {
                var text = env.Variables[reference["environment"]!.GetValue<string>()];
                if (text.Contains("{{")) throw new ArgumentException("共享配置不能递归引用环境模板。");
                try
                {
                    value = parameters[i].Type is "number" or "integer" or "boolean" ? JsonNode.Parse(text) : JsonValue.Create(text);
                }
                catch (JsonException) { throw new ArgumentException($"环境变量类型与 {name} 不匹配。"); }
                if (value == null) throw new ArgumentException($"环境变量 {name} 待补。");
            }
            parameters[i] = parameters[i].WithValue(value!.DeepClone());
        }
        var copy = plan.WithParameters(parameters);
        if (binding.UseRole)
        {
            if (string.IsNullOrWhiteSpace(profile.DefaultRole)) throw new ArgumentException("此配置未声明默认角色。");
            copy.Steps = plan.Steps.Select(s =>
            {
                if (!string.IsNullOrEmpty(s.AuthRole) || env.Authentication?.Exempt(s.ApiId) == true) return s;
                if (env.Authentication?.NoDefault == true || s.Input.ContainsKey("auth") || s.Input.ContainsKey("cookies") ||
                    s.Input["headers"] is JsonObject fields && fields.Any(h => IsCredentialHeader(env, h.Key) || SensitiveRequestName(h.Key)))
                    throw new ArgumentException($"步骤 {s.Id} 禁用默认身份或已指定认证输入，请显式选择身份。");
                var step = s.WithAssertions();
                step.AuthRole = profile.DefaultRole;
                return step;
            }).ToList();
        }
        return (copy, workspace.WithEnvironment(env));
    }
}
