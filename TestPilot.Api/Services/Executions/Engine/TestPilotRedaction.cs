using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    /// <summary>就地处理步骤 URL 的敏感查询参数、响应体和断言实际值。运行变量在生成结果字典时单独处理。</summary>
    /// <remarks>依赖字段名称识别敏感值，不能推断自由文本或单独标量的业务含义。新增报告字段时需检查进度和最终报告两条路径。</remarks>
    private static void RedactStep(TestPilotStepResult step)
    {
        if (step.Url.Length > 0 && Uri.TryCreate(step.Url, UriKind.Absolute, out var uri))
        {
            var builder = new UriBuilder(uri);
            if (!string.IsNullOrEmpty(builder.UserName)) builder.UserName = "***";
            if (!string.IsNullOrEmpty(builder.Password)) builder.Password = "***";
            var parts = builder.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(part =>
                {
                    var split = part.Split('=', 2);
                    var key = WebUtility.UrlDecode(split[0]);
                    return SensitiveNames.Contains(key) ? split[0] + "=***" : part;
                });
            builder.Query = string.Join("&", parts);
            step.Url = builder.Uri.ToString();
        }
        if (step.ResponseBody is { } response)
        {
            var redacted = RedactNode(JsonNode.Parse(response.GetRawText()));
            step.ResponseBody = redacted?.AsJsonElement().Clone();
        }
        for (var assertionIndex = 0; assertionIndex < step.Assertions.Count; assertionIndex++)
        {
            var assertion = step.Assertions[assertionIndex];
            if (assertion.Actual is { } actual)
            {
                var redacted = RedactNode(JsonNode.Parse(actual.GetRawText()));
                assertion.Actual = redacted?.AsJsonElement().Clone();
            }
        }
    }

    private static JsonNode? RedactNode(JsonNode? node, string? propertyName = null)
    {
        if (node is JsonObject obj)
        {
            var clone = new JsonObject();
            foreach (var pair in obj)
                clone[pair.Key] = SensitiveNames.Contains(pair.Key)
                    ? JsonValue.Create("***")
                    : RedactNode(pair.Value, pair.Key);
            return clone;
        }
        if (node is JsonArray array)
        {
            var clone = new JsonArray();
            foreach (var item in array) clone.Add(RedactNode(item));
            return clone;
        }
        return node?.DeepClone();
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";
}
