using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    /// <summary>就地处理步骤 URL 的敏感查询参数、响应体和断言实际值。运行变量在生成结果字典时单独处理。</summary>
    /// <remarks>依赖字段名称识别敏感值，不能推断自由文本或单独标量的业务含义。新增报告字段时需检查进度和最终报告两条路径。</remarks>
    private static string[] Secrets(TestPilotEnvironment environment) =>
        environment.Headers.Where(h => IsCredentialHeader(environment, h.Key)).Select(h => h.Value)
            .Concat(environment.RoleCredentials.Select(c => c.Token))
            .Append(environment.Signing?.Secret ?? "")
            .Concat(environment.Variables.Where(p => SensitiveNames.Contains(p.Key)).Select(p => p.Value))
            .Where(s => !string.IsNullOrEmpty(s)).Distinct().OrderByDescending(s => s.Length).ToArray();

    internal static Diagnosis RedactDiagnosis(Diagnosis note,IEnumerable<TestPilotEnvironment> environments)
    {
        var secrets = environments.SelectMany(Secrets).Distinct().ToArray();
        return new(Mask(note.Category,secrets), Mask(note.Evidence,secrets), Mask(note.Recommendation,secrets));
    }

    private static string Mask(string value, string[] secrets)
    {
        foreach (var secret in secrets)
            if (value == secret || secret.Length >= 4) value = value.Replace(secret, "***", StringComparison.Ordinal);
        return value;
    }

    private static string[] RedactStep(TestPilotStepResult step, string[] secrets)
    {
        if (step.SigningValues is { } values)
            secrets = values.Concat(secrets).Distinct().OrderByDescending(s => s.Length).ToArray();
        step.SigningValues = null;
        if (step.LoginToken is { } token && !secrets.Contains(token))
            secrets = [token, .. secrets];
        step.LoginToken = null;
        var stepSecrets = step.RequestSecrets is { Length: > 0 } extra
            ? extra.Concat(secrets).Distinct().OrderByDescending(s => s.Length).ToArray() : secrets;
        step.RequestSecrets = null;
        if (step.Url.Length > 0 && Uri.TryCreate(step.Url, UriKind.Absolute, out var uri))
        {
            var builder = new UriBuilder(uri);
            if (!string.IsNullOrEmpty(builder.UserName)) builder.UserName = "***";
            if (!string.IsNullOrEmpty(builder.Password)) builder.Password = "***";
            if (step.Request?["path"] is JsonObject path)
                foreach (var (key, node) in path)
                {
                    var value = node?.ToString();
                    if (string.IsNullOrEmpty(value)) continue;
                    var safe = SensitiveRequestName(key) ? "***" : Mask(value, stepSecrets);
                    if (safe != value) builder.Path = builder.Path.Replace(Uri.EscapeDataString(value), "***", StringComparison.Ordinal);
                }
            var parts = builder.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(part =>
                {
                    var split = part.Split('=', 2);
                    var key = WebUtility.UrlDecode(split[0]);
                    var value = split.Length == 2 ? WebUtility.UrlDecode(split[1]) : "";
                    return SensitiveRequestName(key) || Mask(value, stepSecrets) != value ? split[0] + "=***" : part;
                });
            builder.Query = string.Join("&", parts);
            step.Url = builder.Uri.ToString();
        }
        step.Url = Mask(step.Url, stepSecrets);
        if (step.Request != null) step.Request = RedactNode(step.Request, stepSecrets, request: true)!.AsObject();
        if (step.Error != null) step.Error = Mask(step.Error, stepSecrets);
        if (step.ResponseBody is { } response)
        {
            var redacted = RedactNode(JsonNode.Parse(response.GetRawText()), stepSecrets);
            step.ResponseBody = redacted?.AsJsonElement().Clone();
        }
        for (var assertionIndex = 0; assertionIndex < step.Assertions.Count; assertionIndex++)
        {
            var assertion = step.Assertions[assertionIndex];
            if (assertion.GroupName != null) assertion.GroupName = Mask(assertion.GroupName, stepSecrets);
            if (assertion.Path?.Split('.', '[', ']').Any(SensitiveNames.Contains) == true)
            {
                assertion.Actual = assertion.Expected = JsonSerializer.SerializeToElement("***");
                continue;
            }
            if (assertion.Expected is { } expected)
                assertion.Expected = RedactNode(JsonNode.Parse(expected.GetRawText()), stepSecrets)?.AsJsonElement();
            if (assertion.Actual is { } actual)
            {
                var redacted = RedactNode(JsonNode.Parse(actual.GetRawText()), stepSecrets);
                assertion.Actual = redacted?.AsJsonElement().Clone();
            }
        }
        return secrets;
    }

    private static JsonNode? RedactNode(JsonNode? node, string[] secrets, bool request = false)
    {
        if (node is JsonObject obj)
        {
            var clone = new JsonObject();
            foreach (var pair in obj)
                clone[pair.Key] = (request ? SensitiveRequestName(pair.Key) || pair.Key.Equals("base64", StringComparison.OrdinalIgnoreCase) : SensitiveNames.Contains(pair.Key))
                    ? JsonValue.Create("***")
                    : RedactNode(pair.Value, secrets, request);
            return clone;
        }
        if (node is JsonArray array)
        {
            var clone = new JsonArray();
            foreach (var item in array) clone.Add(RedactNode(item, secrets, request));
            return clone;
        }
        if (node is JsonValue value && value.TryGetValue<string>(out var text)) return JsonValue.Create(Mask(text, secrets));
        return node?.DeepClone();
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";
}
