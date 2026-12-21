using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    /// <summary>仅当未填参数只用作无角色步骤的敏感请求头整值，且对应的环境头值固定且一致时，才允许继承。</summary>
    internal static Dictionary<string, string> InheritedHeaders(TestPilotPlan plan, TestPilotEnvironment? environment)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (environment is null || plan.Parameters is null || plan.Steps is null || plan.Parameters.Any(p => p is null) || plan.Steps.Any(s => s is null || s.Input is null || s.Assertions is null)) return result;
        foreach (var parameter in plan.Parameters.Where(p => p.Value is null))
        {
            // 收集同一参数的所有引用。只要它还出现在正文、断言或带角色的步骤中，就不能自动填入环境凭据。
            var headers = new List<string>(); var invalid = false;
            foreach (var step in plan.Steps)
            {
                foreach (var group in step.Input)
                {
                    if (!FindVariables(group.Value).Contains(parameter.Name, StringComparer.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrEmpty(step.AuthRole)) { invalid = true; break; }
                    if (group.Key != "headers" || group.Value is not JsonObject fields) { invalid = true; break; }
                    foreach (var field in fields)
                    {
                        if (!FindVariables(field.Value).Contains(parameter.Name, StringComparer.OrdinalIgnoreCase)) continue;
                        if (!SensitiveHeaders.Contains(field.Key) || field.Value?.ToString() != "{{" + parameter.Name + "}}") { invalid = true; break; }
                        headers.Add(field.Key);
                    }
                }
                if (step.Transition is { } rule && FindVariables(rule.From).Concat(FindVariables(rule.To))
                    .Contains(parameter.Name, StringComparer.OrdinalIgnoreCase)) invalid = true;
                if (step.Assertions.Any(a => a is null || FindVariables(JsonNode.Parse(a.Expected.GetRawText())).Contains(parameter.Name, StringComparer.OrdinalIgnoreCase))) invalid = true;
            }
            if (invalid || headers.Count == 0) continue;
            // 同一参数可供多个头使用。所有值必须非空、无需二次渲染且逐字符一致，才可用首个头作为绑定来源。
            var values = headers.Select(name => environment.Headers.GetValueOrDefault(name)).ToArray();
            if (values.Any(v => string.IsNullOrWhiteSpace(v) || FindVariables(JsonValue.Create(v)).Any()) || values.Distinct(StringComparer.Ordinal).Count() != 1) continue;
            result[parameter.Name] = headers[0];
        }
        return result;
    }

    /// <summary>将可继承的值绑定到临时计划。没有需要绑定的参数时直接返回原对象，调用方应按只读方式使用。</summary>
    private static TestPilotPlan BindEnvironmentInputs(TestPilotPlan plan, TestPilotEnvironment? environment, TestPilotDataRow? row = null)
    {
        var bindings = InheritedHeaders(plan, environment);
        if (row != null) foreach (var key in row.Values.Select(pair => pair.Key)) bindings.Remove(key);
        if (bindings.Count == 0) return plan;
        // 只在临时副本中填入环境值，保留原计划的 null，切换环境后才能重新绑定。
        return plan.WithParameters(plan.Parameters.Select(p => bindings.TryGetValue(p.Name, out var header)
            ? p.WithValue(JsonValue.Create(environment!.Headers[header])) : p).ToList());
    }
}
