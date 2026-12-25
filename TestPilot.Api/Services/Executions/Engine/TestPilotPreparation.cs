using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    private static bool PrivateInput(string key) => SensitiveRequestName(key) ||
        Regex.IsMatch(key, "pass(word|wd)?|secret|token|cookie|credential|login|phone|mobile|email|captcha|otp|verifyCode|smsCode|account|username|api[-_]?key", RegexOptions.IgnoreCase);

    // 只有同一接口、调用身份和字段的整值输入才可推断为同一用途。
    private static string? ReuseKey(TestPilotPlan plan, TestPilotPlanParameter parameter, TestPilotEnvironment env, List<TestPilotOperation> apis)
    {
        if (PrivateInput(parameter.Name) || plan.NeedsReview || plan.Profile?.UseRole == true ||
            plan.Profile?.Parameters.ContainsKey(parameter.Name) == true ||
            plan.DataRows.Count > 0 && !plan.DataRows.Any(r => r.Enabled && !r.Values.ContainsKey(parameter.Name))) return null;
        var uses = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var step in plan.Steps)
        {
            foreach (var (location, input) in step.Input)
            {
                if (!FindVariables(input).Contains(parameter.Name, StringComparer.OrdinalIgnoreCase)) continue;
                var api = step.ApiSnapshot ?? apis.Find(a => a.Id.Equals(step.ApiId, StringComparison.OrdinalIgnoreCase));
                if (location is not ("body" or "query" or "path") || step.AllowInvalidInput || step.AlwaysRun ||
                    api == null || api.Method.ToUpperInvariant() is "DELETE" or "PATCH" or "PUT" ||
                    env.Authentication?.Login?.ApiId == step.ApiId || ExplicitIdentity(plan, step, env, apis) ||
                    plan.DataRows.Any(r => r.AllowInvalidInputSteps.Contains(step.Id))) return null;
                if (input is not JsonObject fields) return null;
                foreach (var (field, value) in fields)
                {
                    if (!FindVariables(value).Contains(parameter.Name, StringComparer.OrdinalIgnoreCase)) continue;
                    if (PrivateInput(field) || value?.ToString() != "{{" + parameter.Name + "}}") return null;
                    uses.Add(JsonSerializer.Serialize(new[] { step.ApiId, step.AuthRole, location, field }));
                }
            }
        }
        return uses.Count == 0 ? null : JsonSerializer.Serialize(new { parameter.Name, parameter.Type, uses });
    }

    internal static void PrepareInputs(TestPilotWorkspace w, TestPilotEnvironment env, List<TestPilotPlan> targets, List<string> changes)
    {
        var secrets = PreparationSecrets(env);
        bool Safe(JsonNode? value) => value switch
        {
            JsonObject obj => obj.All(p => !PrivateInput(p.Key) && p.Key != "base64" && Safe(p.Value)),
            JsonArray array => array.All(Safe),
            JsonValue v when v.TryGetValue<string>(out var text) =>
                !string.IsNullOrWhiteSpace(text) && !text.Contains("{{") && Mask(text, secrets) == text &&
                !Regex.IsMatch(text, @"^(Bearer |Basic |data:|eyJ[\w-]+\.)", RegexOptions.IgnoreCase),
            _ => true
        };
        var sources = w.Plans.Where(p => p.EnvironmentId == env.Id && TestPilotCompactPolicy.Unsupported(p).Count == 0)
            .SelectMany(plan => plan.Parameters.Where(p => p.Value != null)
                .Select(p => (plan.Id, plan.Name, Parameter: p, Key: ReuseKey(plan, p, env, w.Apis))))
            .Where(x => x.Key != null).ToLookup(x => x.Key!);
        var profiles = w.Profiles.Where(p => p.EnvironmentId == env.Id)
            .GroupBy(p => p.Id).Select(g => g.MaxBy(p => p.Version)!).Where(p => p.Headers.Count == 0).ToList();
        foreach (var plan in targets.Where(p => TestPilotCompactPolicy.Unsupported(p).Count == 0))
        {
            var details = new List<string>();
            var before = plan.Profile;
            var parameters = plan.Parameters.ToList();
            foreach (var p in parameters.Where(p => p.Value == null))
            {
                if (ReuseKey(plan, p, env, w.Apis) is not { } key) continue;
                var profilesForKey = (before == null ? profiles : w.Profiles.Where(v => v.EnvironmentId == env.Id &&
                    v.Id == before.Id && v.Version == before.Version)).Where(v => v.Variables.ContainsKey(p.Name)).ToList();
                if (p.Type != "file" && profilesForKey.Count > 0)
                {
                    if (profilesForKey.Count != 1 || plan.Profile != null && plan.Profile.Id != profilesForKey[0].Id) continue;
                    var profile = profilesForKey[0];
                    var mapping = new Dictionary<string, string>(plan.Profile?.Parameters ?? []) { [p.Name] = p.Name };
                    plan.Profile = new(w.ProjectId, env.Id, profile.Id, profile.Version, mapping, false);
                    details.Add($"{p.Name} ← 共享配置 {profile.Name} v{profile.Version}");
                    continue;
                }
                var matches = sources[key].Where(source => source.Id != plan.Id).ToList();
                var value = matches.Count > 0 ? matches[0].Parameter.Value : p.Choices.Count == 1 ? p.Choices[0] : null;
                if (value == null || matches.Any(m => !JsonNode.DeepEquals(m.Parameter.Value, value)) ||
                    p.Choices.Count > 0 && !p.Choices.Any(c => JsonNode.DeepEquals(c, value))) continue;
                if (p.Type == "file")
                {
                    if (matches.Count == 0 || value is not JsonObject file || !file.ContainsKey("base64")) continue;
                    ValidateFileValues(file);
                }
                else if (!Safe(value)) continue;
                plan.Parameters[plan.Parameters.IndexOf(p)] = p.WithValue(value.DeepClone());
                var origin = matches.Count == 0 ? "唯一可选值" : $"计划「{matches[0].Name}」";
                details.Add($"{p.Name} ← {origin}" + (p.Type == "file" ? $" 的文件 {value["fileName"]}" : ""));
            }
            if (details.Count == 0) continue;
            if (ValidateForStorage(plan, w).Count > 0)
            {
                plan.Parameters = parameters;
                plan.Profile = before;
                continue;
            }
            plan.UpdatedAt = DateTimeOffset.UtcNow;
            changes.Add($"「{plan.Name}」{string.Join("，", details)}");
        }
    }
}
