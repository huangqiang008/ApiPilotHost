using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

internal static class TestPilotRoleCredentials
{
    internal static bool IsAnonymous(string? role) => string.Equals(role, "anonymous", StringComparison.OrdinalIgnoreCase);

    internal static TestPilotRoleCredential? Find(TestPilotEnvironment? environment, string? role) =>
        environment?.RoleCredentials?.FirstOrDefault(c => c?.Role?.Equals(role, StringComparison.OrdinalIgnoreCase) == true);

    // 生成计划只需要角色和请求头信息，具体 token 由执行时选定的环境提供。
    internal static object Describe(TestPilotEnvironment environment) => environment.RoleCredentials.Select(c =>
        new { c.Role, c.HeaderName, c.Prefix, configured = Configured(environment, c) });

    internal static bool Configured(TestPilotEnvironment? environment, TestPilotRoleCredential c) =>
        !string.IsNullOrWhiteSpace(c.Token) || environment?.Authentication?.Login?.Account(c.Role) != null;

    /// <summary>校验一个环境中的角色定义。名称按大小写不敏感的规则去重，允许先保存空 token。</summary>
    internal static List<string> CheckConfiguration(TestPilotEnvironment environment)
    {
        var errors = new List<string>();
        if (environment.RoleCredentials is null || environment.RoleCredentials.Count > 50)
            return new() { "角色凭据须为列表，最多50个角色。" };
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in environment.RoleCredentials)
        {
            if (c is null || string.IsNullOrWhiteSpace(c.Role) || c.Role.Length > 80 || c.Role != c.Role.Trim() ||
                c.Role.Any(char.IsControl) || IsAnonymous(c.Role) || !roles.Add(c.Role))
            { errors.Add("角色名不能为空、重复、包含控制字符或使用保留名 anonymous，最多80字。"); continue; }
            if (string.IsNullOrWhiteSpace(c.HeaderName) || c.HeaderName.Length > 128 ||
                c.HeaderName.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || "!#$%&'*+-.^_`|~".Contains(ch))) ||
                c.HeaderName.Equals("Host", StringComparison.OrdinalIgnoreCase) || c.HeaderName.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) ||
                c.Prefix is null || c.Token is null || c.Prefix.Length > 100 || c.Token.Length > 8000 ||
                (c.Prefix + c.Token).Any(char.IsControl) || (c.Prefix + c.Token).Contains("{{"))
                errors.Add($"角色 {c.Role} 的认证请求头、前缀或token无效；token须直接填写真实值，可留空待补。");
            else
            {
                using var request = new HttpRequestMessage();
                if (!request.Headers.TryAddWithoutValidation(c.HeaderName, "probe")) errors.Add($"角色 {c.Role} 的认证请求头无效。");
            }
        }
        return errors;
    }
}

public sealed partial class TestPilotRunner
{
    /// <summary>识别内置认证头以及当前环境中任一角色声明的自定义头。切换角色时需要排除其他角色使用的头。</summary>
    private static bool IsCredentialHeader(TestPilotEnvironment environment, string name) => SensitiveHeaders.Contains(name) ||
        IsLoginHeader(environment, name) ||
        environment.RoleCredentials?.Any(c => c?.HeaderName?.Equals(name, StringComparison.OrdinalIgnoreCase) == true) == true;

    /// <summary>检查角色可用性及认证输入是否冲突。校验阶段和发送阶段共用该方法，避免准备页和执行器采用不同规则。</summary>
    private static List<string> CheckStepRole(TestPilotStep step, TestPilotEnvironment? environment, bool forExecution,
        RequestSigning? activeSigning = null)
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(step.AuthRole)) return errors;
        if (step.AuthRole.Length > 80 || step.AuthRole != step.AuthRole.Trim() || step.AuthRole.Any(char.IsControl))
            errors.Add($"步骤 {step.Name} 的执行角色名称无效。");
        // 允许先保存尚未配置凭据的角色，执行前再检查。anonymous 是保留名称，无需配置凭据。
        if (forExecution && MissingRole(environment, step))
            errors.Add(RoleMessage(step.AuthRole));
        if (step.Input["auth"] is not null || step.Input["cookies"] is System.Text.Json.Nodes.JsonObject cookies && cookies.Count > 0 ||
            step.Input["headers"] is System.Text.Json.Nodes.JsonObject headers && headers.Any(h =>
                activeSigning?.Generates(h.Key) != true &&
                (SensitiveHeaders.Contains(h.Key) || environment is not null && IsCredentialHeader(environment, h.Key))))
            errors.Add($"步骤 {step.Name} 已选择执行角色，不能同时指定认证头、auth或cookies；失效token场景请留空authRole并显式设置输入。");
        return errors;
    }

    private static string RoleMessage(string role) =>
        $"需要角色“{role}”的token，请在项目设置的执行环境中配置固定 Token 或自动登录。";

    private static bool MissingRole(TestPilotEnvironment? environment, TestPilotStep step) =>
        !string.IsNullOrEmpty(step.AuthRole) && !Exempt(environment, step) && !TestPilotRoleCredentials.IsAnonymous(step.AuthRole) &&
        (TestPilotRoleCredentials.Find(environment, step.AuthRole) is not { } credential ||
            !TestPilotRoleCredentials.Configured(environment, credential));

    private static bool ExplicitIdentity(TestPilotPlan plan, TestPilotStep step, TestPilotEnvironment env, List<TestPilotOperation> apis)
    {
        if (step.Input["auth"] != null || step.Input["cookies"] != null) return true;
        if (step.Input["headers"] is not JsonObject headers) return false;
        foreach (var (_, value) in headers.Where(h => IsCredentialHeader(env, h.Key)))
        {
            if (!InheritedHeaders(plan, env, apis).Any(p => value?.ToString() == "{{" + p.Key + "}}" &&
                !plan.DataRows.Any(r => r.Values.ContainsKey(p.Key)))) return true;
        }
        return false;
    }

    // 仅识别完整的环境前提，保留带有其他业务要求的自由文本。
    internal static IEnumerable<string> PendingIssues(TestPilotPlan plan, TestPilotWorkspace workspace)
    {
        if (plan.Design?.PendingConfirmations is not { Count: > 0 } pending) yield break;
        var env = workspace.Environments.Find(e => e.Id == plan.EnvironmentId);
        var roles = plan.Steps.Where(s => !Exempt(env, s) && !TestPilotRoleCredentials.IsAnonymous(s.AuthRole))
            .Select(s => s.AuthRole).Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var text in pending)
        {
            var rule = text?.Trim().TrimEnd('。', '.');
            if (env != null && roles.Any(r => rule == $"环境需配置{r}" || rule == $"环境需配置 {r}")) continue;
            var role = roles.Find(r => rule == $"环境需配置{r}，必须是不同于分享者的接收账号" ||
                rule == $"账号须不同：默认、{r}");
            if (env == null || role == null || roles.Count != 1 ||
                !plan.Steps.Any(s => string.IsNullOrEmpty(s.AuthRole) && !Exempt(env, s)) ||
                plan.Steps.Any(s => ExplicitIdentity(plan, s, env, workspace.Apis)))
            {
                yield return "业务预期待确认：" + text;
                continue;
            }
            if (TestPilotRoleCredentials.Find(env, role) is not { } credential || !TestPilotRoleCredentials.Configured(env, credential))
                continue; // 由缺少角色的统一提示阻止执行。
            var login = env.Authentication?.Login;
            var primary = login?.Account("");
            var other = login?.Account(role);
            var token = env.Headers.GetValueOrDefault(credential.HeaderName);
            if (primary == null && string.IsNullOrWhiteSpace(token))
                yield return $"请先配置默认账号，以核对与角色“{role}”的身份。";
            else if (primary != null && other != null && JsonNode.DeepEquals(primary.Input, other.Input) ||
                primary == null && other == null && (token == credential.Token || token == credential.Prefix + credential.Token))
                yield return $"默认账号和角色“{role}”使用了相同凭据，请配置不同账号。";
            else if (plan.IdentityConfirmation != RevisionHash.Identity(workspace, env, plan))
                yield return $"账号待核对：默认账号和角色“{role}”必须是不同账号。";
        }
    }
}
