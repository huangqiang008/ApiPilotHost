using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    private static IEnumerable<string> CheckResources(TestPilotPlan plan, TestPilotWorkspace workspace, TestPilotEnvironment? environment)
    {
        TestPilotOperation? Api(TestPilotStep s) => s.ApiSnapshot ?? workspace.Apis.Find(a => a.Id == s.ApiId);
        var targets = new HashSet<string>();
        foreach (var step in plan.Steps)
        {
            if (step.Resource is not { } setup) continue;
            string variable = setup.IdVariable;
            var extract = step.Extract.Find(e => e.Name == variable);
            if (string.IsNullOrWhiteSpace(setup.Name) || setup.Name.Length > 100 ||
                setup.Policy is not ("manual" or "always" or "keep") ||
                string.IsNullOrWhiteSpace(variable) || SensitiveNames.Contains(variable) ||
                environment?.Variables.ContainsKey(variable) == true ||
                Api(step)?.Method != "POST" || step.Kind != "api" || step.AlwaysRun || step.AllowInvalidInput ||
                extract == null || string.IsNullOrWhiteSpace(extract.JsonPath) ||
                extract.JsonPath.Split('.', '[', ']').Any(SensitiveNames.Contains) ||
                plan.Steps.SelectMany(s => s.Extract).Count(e => string.Equals(e.Name, variable, StringComparison.OrdinalIgnoreCase)) != 1 ||
                !step.Assertions.Any(a => a.Kind == "httpStatus" && a.Operator == "equals" &&
                    a.Expected.ValueKind == System.Text.Json.JsonValueKind.Number && a.Expected.TryGetInt32(out var code) && code is >= 200 and < 300))
                yield return $"步骤 {step.Id} 的资源须由明确成功的 POST 创建，提取唯一、非凭据的新 ID，并声明保留策略。";
            if (setup.Policy == "keep")
            {
                if (setup.CleanupStepId != null) yield return $"步骤 {step.Id} 保留资源时不能绑定清理步骤。";
                continue;
            }
            var clean = plan.Steps.Find(s => s.Id == setup.CleanupStepId);
            if (clean == null || !targets.Add(clean.Id) || plan.Steps.IndexOf(clean) <= plan.Steps.IndexOf(step) ||
                !clean.AlwaysRun || clean.AllowInvalidInput || clean.Kind != "api" || clean.Resource != null ||
                clean.Extract.Count > 0 || Api(clean)?.Method is not ("DELETE" or "POST") ||
                clean.Input.Count != 1 || !clean.Input.Any(p => p.Key is "path" or "body" or "query" &&
                    p.Value is JsonObject fields && fields.Count == 1 && fields.First().Value?.ToString() == "{{" + variable + "}}" &&
                    (p.Key != "path" || Api(clean) is { } operation &&
                        operation.Path.Contains("{" + fields.First().Key + "}", StringComparison.Ordinal) &&
                        operation.Parameters.Any(a => a.In.Equals("path", StringComparison.OrdinalIgnoreCase) && a.Name == fields.First().Key))) ||
                clean.Assertions.Count == 0 || clean.Assertions.Any(a => FindVariables(JsonNode.Parse(a.Expected.GetRawText())).Any(v => v != variable)))
                yield return $"步骤 {step.Id} 需要独立的后续 alwaysRun 清理步骤，仅允许用新 ID 作为单个路径、查询或正文字段。";
        }
    }

    private static CreatedResource Track(TestPilotStep step, string? rowId, TestPilotStepResult result,
        Dictionary<string, JsonNode> values, string[] secrets)
    {
        var setup = step.Resource!;
        var value = values.GetValueOrDefault(setup.IdVariable);
        var key = value?.ToString();
        bool known = result.Passed && result.StatusCode is >= 200 and < 300 && value is JsonValue &&
            (value.GetValueKind() == JsonValueKind.String || value.GetValueKind() == JsonValueKind.Number && key != null && key.All(char.IsAsciiDigit)) &&
            key is { Length: > 0 and <= 128 } && Regex.IsMatch(key, @"\A[\p{L}\p{N}_-]+\z") &&
            key.Any(c => c != '0') && !key.StartsWith('-') && Mask(key, secrets) == key;
        return new(Guid.NewGuid().ToString("N"), setup.Name, step.Id, rowId, known ? value!.ToJsonString() : null,
            DateTimeOffset.UtcNow, !known ? "unknown" : setup.Policy == "keep" ? "kept" : "pending",
            setup.CleanupStepId, known ? null : "创建未确认或未获得安全 ID，请人工核对。");
    }

    internal async Task<TestPilotStepResult> CleanAsync(TestPilotStep step, TestPilotOperation api, TestPilotEnvironment env,
        string variable, string key, CancellationToken ct, JsonElement schemas = default)
    {
        var values = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase) { [variable] = JsonNode.Parse(key)! };
        var result = await ExecuteStepAsync(step, api, env, PlanVariables(env, values), ct, values, schemas);
        RedactStep(result, Secrets(env));
        return result;
    }
}
