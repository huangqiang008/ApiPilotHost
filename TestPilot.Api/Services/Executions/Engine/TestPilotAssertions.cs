using System.Net;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    /// <summary>先按 Kind 取得实际值，再按 Operator 比较，单条断言出错时记录错误并继续检查其他断言。</summary>
    /// <remarks>Kind 为 contains 时实际值是原始正文是否包含指定文本的布尔结果。Operator 为 contains 时检查数组成员或字符串子串。</remarks>
    private static TestPilotAssertionResult EvaluateAssertion(
        TestPilotAssertion assertion,
        HttpStatusCode statusCode,
        JsonNode? body,
        string responseText, Dictionary<string, JsonNode>? values)
    {
        try
        {
            if (assertion.Kind == "contains")
            {
                var text = assertion.Expected.ValueKind == JsonValueKind.String ? assertion.Expected.GetString() : null;
                if (string.IsNullOrEmpty(text)) throw new InvalidOperationException("全文包含的期望值必须为非空字符串。");
                var hit = responseText.Contains(text, StringComparison.Ordinal);
                return new TestPilotAssertionResult { Message = assertion.Message, Actual = JsonSerializer.SerializeToElement(hit),
                    Passed = assertion.Operator == "notEquals" ? !hit : assertion.Operator is "equals" or "contains" && hit };
            }
            JsonNode? actual = assertion.Kind switch
            {
                "httpStatus" => JsonValue.Create((int)statusCode),
                "jsonPath" => !string.IsNullOrWhiteSpace(responseText) || body is not null
                    ? TryReadJsonPath(body, assertion.Path ?? "", out var found, values) ? found
                        : throw new InvalidOperationException("响应缺少路径 " + assertion.Path)
                    : throw new InvalidOperationException("响应正文为空。"),
                _ => throw new InvalidOperationException($"不支持的断言类型：{assertion.Kind}。")
            };
            var expected = JsonNode.Parse(assertion.Expected.GetRawText());
            if (assertion.Operator == "arrayLength")
                actual = actual is JsonArray items ? JsonValue.Create(items.Count)
                    : throw new InvalidOperationException("响应路径不是数组 " + assertion.Path);
            var passed = assertion.Operator switch
            {
                "equals" or "arrayLength" => TestPilotJson.DeepEquals(actual, expected),
                "notEquals" => !TestPilotJson.DeepEquals(actual, expected),
                "contains" => actual is JsonArray array && array.Any(item => TestPilotJson.DeepEquals(item, expected)) ||
                              actual is JsonValue text && text.TryGetValue<string>(out var value) && value.Contains(expected?.ToString() ?? "", StringComparison.Ordinal),
                "exists" => actual is not null,
                "greaterThan" => TryGetDecimal(actual, out var left) && TryGetDecimal(expected, out var right) && left > right,
                _ => throw new InvalidOperationException($"不支持的断言操作符：{assertion.Operator}。")
            };
            return new TestPilotAssertionResult
            {
                Message = assertion.Message,
                Passed = passed,
                Actual = actual?.AsJsonElement()
            };
        }
        catch (Exception exception)
        {
            return new TestPilotAssertionResult { Message = assertion.Message, Passed = false, Error = exception.Message };
        }
    }

    private static bool TryGetDecimal(JsonNode? value, out decimal result)
    {
        result = 0;
        if (value is not JsonValue scalar) return false;
        if (scalar.TryGetValue<decimal>(out result)) return true;
        return decimal.TryParse(scalar.ToJsonString(), NumberStyles.Number, CultureInfo.InvariantCulture, out result);
    }
}
