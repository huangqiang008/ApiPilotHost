using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyRunner
{
    private async Task<ApiVerifyStepResult> ExecuteStepAsync(ApiVerifyStep step, ApiVerifyOperation api,
        ApiVerifyEnvironment environment, Dictionary<string, string> variables, CancellationToken ct,
        Dictionary<string, JsonNode>? parameterValues = null)
    {
        if (step.Poll is not { } poll) return await SendStepAsync(step, api, environment, variables, ct, parameterValues);
        var clock = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(poll.TimeoutMs);
        ApiVerifyStepResult? result = null;
        try
        {
            for (var attempt = 1; attempt <= poll.MaxAttempts; attempt++)
            {
                result = await SendStepAsync(step, api, environment, variables, timeout.Token, parameterValues);
                result.Attempts = attempt;
                if (result.StatusCode is null || result.StatusCode is < 200 or >= 300) break;
                var actual = result.ResponseBody is { } body ? ReadJsonPath(JsonNode.Parse(body.GetRawText()), poll.Path) : null;
                if (poll.FailureValues.Any(value => ApiVerifyJson.DeepEquals(value, actual)))
                { result.Passed = false; result.Error = "异步任务返回失败状态。"; break; }
                if (ApiVerifyJson.DeepEquals(actual, poll.Equals)) break;
                result.Passed = false; result.Error = "轮询未达到期望状态。";
                if (attempt < poll.MaxAttempts) await Task.Delay(poll.IntervalMs, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result ??= new ApiVerifyStepResult { StepId = step.Id, ApiId = api.Id, Name = step.Name, Scenario = step.Scenario, Method = api.Method };
            result.Passed = false; result.Error = "等待异步任务超时。";
        }
        result!.ElapsedMs = clock.ElapsedMilliseconds;
        return result;
    }

    internal static void ValidateFileValues(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            if (obj.ContainsKey("base64"))
            {
                var name = obj["fileName"]?.GetValue<string>();
                var base64 = obj["base64"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(Path.GetFileName(name)) || name.Length > 200 || name.IndexOfAny(new[] { '\r', '\n', '"' }) >= 0 ||
                    base64 is null || base64.Length > ApiVerifyUploadLimits.MaxBase64Characters || Convert.FromBase64String(base64).Length > ApiVerifyUploadLimits.MaxFileBytes)
                    throw new ArgumentException("上传文件需有效文件名和 base64 内容，单文件最多50MB（50,000,000字节）。");
                if (!System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(obj["contentType"]?.ToString() ?? "application/octet-stream", out _))
                    throw new ArgumentException("文件 MIME 类型无效。");
            }
            else foreach (var property in obj) ValidateFileValues(property.Value);
        }
        if (node is JsonArray array) foreach (var item in array) ValidateFileValues(item);
    }

    private static void ValidateMultipartBody(JsonNode body, JsonElement schema, JsonElement schemas, bool allowInvalid, int depth = 0)
    {
        if (depth > 40) throw new ArgumentException("multipart schema嵌套超过限制。");
        if (body is JsonValue template && template.TryGetValue<string>(out var text) && VarRegex.IsMatch(text)) return;
        if (schema.ValueKind != JsonValueKind.Object) return;
        if (schema.TryGetProperty("$ref", out var reference))
        {
            const string prefix = "#/components/schemas/";
            var path = reference.GetString() ?? "";
            if (!path.StartsWith(prefix) || schemas.ValueKind != JsonValueKind.Object ||
                !schemas.TryGetProperty(path[prefix.Length..].Replace("~1", "/").Replace("~0", "~"), out var target))
                throw new ArgumentException("无法解析multipart schema引用：" + path);
            ValidateMultipartBody(body, target, schemas, allowInvalid, depth + 1); return;
        }
        if (schema.TryGetProperty("allOf", out var all))
            foreach (var part in all.EnumerateArray()) ValidateMultipartBody(body, part, schemas, allowInvalid, depth + 1);
        if (body is not JsonObject fields) throw new ArgumentException("multipart/form-data请求体必须是对象。");
        if (!allowInvalid && schema.TryGetProperty("required", out var required))
            foreach (var name in required.EnumerateArray().Select(p => p.GetString()!))
                if (fields[name] is null) throw new ArgumentException("缺少multipart必填字段：" + name);
        if (!schema.TryGetProperty("properties", out var properties)) return;
        foreach (var property in properties.EnumerateObject())
        {
            if (fields[property.Name] is not { } value) continue;
            if (value is JsonValue placeholder && placeholder.TryGetValue<string>(out var expression) && VarRegex.IsMatch(expression)) continue;
            if (property.Value.TryGetProperty("format", out var format) && format.GetString() == "binary" && !allowInvalid &&
                (value is not JsonObject file || file["fileName"] is null || file["base64"] is null))
                throw new ArgumentException("文件字段 " + property.Name + " 需要选择文件（fileName/base64），不能填写本机路径或普通字符串。");
        }
    }
}
