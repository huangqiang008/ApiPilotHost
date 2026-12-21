using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    /// <summary>仅继承专用于公共认证头或动态签名头的整值占位符。</summary>
    internal static Dictionary<string, string> InheritedHeaders(TestPilotPlan plan, TestPilotEnvironment? environment,
        List<TestPilotOperation>? apis = null)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (environment is null || plan.Parameters is null || plan.Steps is null || plan.Parameters.Any(p => p is null) || plan.Steps.Any(s => s is null || s.Input is null || s.Assertions is null)) return result;
        foreach (var parameter in plan.Parameters.Where(p => p.Value is null))
        {
            // 收集同一参数的所有引用。正文或断言复用的参数仍需用户填写。
            var headers = new List<string>(); var invalid = false;
            foreach (var step in plan.Steps)
            {
                foreach (var group in step.Input)
                {
                    if (!FindVariables(group.Value).Contains(parameter.Name, StringComparer.OrdinalIgnoreCase)) continue;
                    if (group.Key != "headers" || group.Value is not JsonObject fields) { invalid = true; break; }
                    foreach (var field in fields)
                    {
                        if (!FindVariables(field.Value).Contains(parameter.Name, StringComparer.OrdinalIgnoreCase)) continue;
                        var activeSigning = environment.Signing != null &&
                            (step.ApiSnapshot ?? apis?.Find(a => a.Id.Equals(step.ApiId, StringComparison.OrdinalIgnoreCase))) is { } api &&
                            SigningScripts.Applies(environment.Signing, api.Path, step.AuthRole) ? environment.Signing : null;
                        var supplied = environment.Signing?.Generates(field.Key) == true
                            ? activeSigning != null
                            : string.IsNullOrEmpty(step.AuthRole) && !Exempt(environment, step) &&
                              (IsLoginHeader(environment, field.Key)
                                  ? AutomaticLogin(environment, step, activeSigning, "{{" + parameter.Name + "}}") != null
                                  : SensitiveHeaders.Contains(field.Key));
                        if (!supplied || field.Value?.ToString() != "{{" + parameter.Name + "}}") { invalid = true; break; }
                        headers.Add(field.Key);
                    }
                }
                if (step.Transition is { } rule && FindVariables(rule.From).Concat(FindVariables(rule.To))
                    .Contains(parameter.Name, StringComparer.OrdinalIgnoreCase)) invalid = true;
                if (step.Assertions.Any(a => a is null || FindVariables(JsonNode.Parse(a.Expected.GetRawText())).Contains(parameter.Name, StringComparer.OrdinalIgnoreCase))) invalid = true;
            }
            if (invalid || headers.Count == 0) continue;
            if (headers.All(h => environment.Signing?.Generates(h) == true) || headers.All(h => IsLoginHeader(environment, h)))
            {
                result[parameter.Name] = headers[0];
                continue;
            }
            // 同一参数可供多个头使用。所有值必须非空、无需二次渲染且逐字符一致，才可用首个头作为绑定来源。
            var values = headers.Select(name => environment.Headers.GetValueOrDefault(name)).ToArray();
            if (values.Any(v => string.IsNullOrWhiteSpace(v) || FindVariables(JsonValue.Create(v)).Any()) || values.Distinct(StringComparer.Ordinal).Count() != 1) continue;
            result[parameter.Name] = headers[0];
        }
        return result;
    }

    /// <summary>将可继承的值绑定到临时计划。没有需要绑定的参数时直接返回原对象，调用方应按只读方式使用。</summary>
    private static TestPilotPlan BindEnvironmentInputs(TestPilotPlan plan, TestPilotEnvironment? environment,
        List<TestPilotOperation> apis, TestPilotDataRow? row, out HashSet<string> generatedParameters)
    {
        var bindings = InheritedHeaders(plan, environment, apis);
        if (row != null) foreach (var key in row.Values.Select(pair => pair.Key)) bindings.Remove(key);
        // 签名和自动登录令牌只在发送时生成，不把临时值绑定到计划或运行变量。
        generatedParameters = bindings.Where(p => environment?.Signing?.Generates(p.Value) == true || IsLoginHeader(environment, p.Value))
            .Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (bindings.Values.Any(h => IsLoginHeader(environment, h)))
        {
            // 旧计划的空 Token 占位符只从执行副本移除，让发送时按需取令牌。
            plan = plan.WithParameters(plan.Parameters);
            plan.Steps = plan.Steps.Select(step =>
            {
                if (step.Input["headers"] is not JsonObject fields) return step;
                var keys = fields.Where(h => IsLoginHeader(environment, h.Key) &&
                    bindings.Any(b => h.Value?.ToString() == "{{" + b.Key + "}}" && IsLoginHeader(environment, b.Value)))
                    .Select(h => h.Key).ToList();
                if (keys.Count == 0) return step;
                var copy = step.WithAssertions();
                copy.Input = step.Input.DeepClone().AsObject();
                foreach (var key in keys) copy.Input["headers"]!.AsObject().Remove(key);
                return copy;
            }).ToList();
        }
        foreach (var key in generatedParameters) bindings.Remove(key);
        if (bindings.Count == 0) return plan;
        // 只在临时副本中填入环境值，保留原计划的 null，切换环境后才能重新绑定。
        return plan.WithParameters(plan.Parameters.Select(p => bindings.TryGetValue(p.Name, out var header)
            ? p.WithValue(JsonValue.Create(environment!.Headers[header])) : p).ToList());
    }

    private static bool IsLoginHeader(TestPilotEnvironment? env, string name) =>
        env?.Authentication?.Login is { } login && login.Account("") != null &&
        login.HeaderName.Equals(name, StringComparison.OrdinalIgnoreCase);
}
