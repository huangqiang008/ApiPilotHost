using System.Text.Json;
using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyRunner
{
    internal static Dictionary<string, string> InheritedHeaders(ApiVerifyPlan plan, ApiVerifyEnvironment? environment)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (environment is null || plan.Parameters is null || plan.Steps is null || plan.Parameters.Any(p => p is null) || plan.Steps.Any(s => s is null || s.Input is null || s.Assertions is null)) return result;
        foreach (var parameter in plan.Parameters.Where(p => p.Value is null))
        {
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
                        if (!SensitiveHeaders.Contains(field.Key) || field.Value?.ToString() != "{{" + parameter.Name + "}}") { invalid = true; break; }
                        headers.Add(field.Key);
                    }
                }
                if (step.Assertions.Any(a => FindVariables(JsonNode.Parse(a.Expected.GetRawText())).Contains(parameter.Name, StringComparer.OrdinalIgnoreCase))) invalid = true;
            }
            if (invalid || headers.Count == 0) continue;
            var values = headers.Select(name => environment.Headers.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value).ToArray();
            if (values.Any(v => string.IsNullOrWhiteSpace(v) || FindVariables(JsonValue.Create(v)).Any()) || values.Distinct(StringComparer.Ordinal).Count() != 1) continue;
            result[parameter.Name] = headers[0];
        }
        return result;
    }

    private static ApiVerifyPlan BindEnvironmentInputs(ApiVerifyPlan plan, ApiVerifyEnvironment? environment)
    {
        var bindings = InheritedHeaders(plan, environment);
        if (bindings.Count == 0) return plan;
        var copy = JsonSerializer.Deserialize<ApiVerifyPlan>(JsonSerializer.Serialize(plan))!;
        foreach (var parameter in copy.Parameters)
            if (bindings.TryGetValue(parameter.Name, out var header)) parameter.Value = JsonValue.Create(environment!.Headers.First(h => h.Key.Equals(header, StringComparison.OrdinalIgnoreCase)).Value);
        return copy;
    }
}
