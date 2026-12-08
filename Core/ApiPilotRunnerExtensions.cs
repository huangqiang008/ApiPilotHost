using System.Diagnostics;
using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiPilot;

public sealed partial class ApiPilotRunner
{
    private async Task<ApiPilotStepResult> ExecuteStepAsync(ApiPilotStep step, ApiPilotOperation api,
        ApiPilotEnvironment environment, Dictionary<string, string> variables, CancellationToken ct,
        Dictionary<string, JsonNode>? parameterValues = null)
    {
        if (step.Poll is not { } poll) return await SendStepAsync(step, api, environment, variables, ct, parameterValues);
        var clock = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(poll.TimeoutMs);
        ApiPilotStepResult? result = null;
        try
        {
            for (var attempt = 1; attempt <= poll.MaxAttempts; attempt++)
            {
                result = await SendStepAsync(step, api, environment, variables, timeout.Token, parameterValues);
                result.Attempts = attempt;
                if (result.StatusCode is null || result.StatusCode is < 200 or >= 300) break;
                var actual = result.ResponseBody is { } body ? ReadJsonPath(JsonNode.Parse(body.GetRawText()), poll.Path) : null;
                if (poll.FailureValues.Any(value => ApiPilotJson.DeepEquals(value, actual)))
                { result.Passed = false; result.Error = "异步任务返回失败状态。"; break; }
                if (ApiPilotJson.DeepEquals(actual, poll.Equals)) break;
                result.Passed = false; result.Error = "轮询未达到期望状态。";
                if (attempt < poll.MaxAttempts) await Task.Delay(poll.IntervalMs, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result ??= new ApiPilotStepResult { StepId = step.Id, ApiId = api.Id, Name = step.Name, Scenario = step.Scenario, Method = api.Method };
            result.Passed = false; result.Error = "等待异步任务超时。";
        }
        result!.ElapsedMs = clock.ElapsedMilliseconds;
        return result;
    }

    private static void ValidateFileValues(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            if (obj.ContainsKey("base64"))
            {
                var name = obj["fileName"]?.GetValue<string>();
                var base64 = obj["base64"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.IndexOfAny(new[] { '\r', '\n', '"' }) >= 0 ||
                    base64 is null || base64.Length > 1_400_000 || Convert.FromBase64String(base64).Length > 1_000_000)
                    throw new ArgumentException("上传文件需有效文件名和 base64 内容，单文件最多1MB。");
                if (!System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(obj["contentType"]?.ToString() ?? "application/octet-stream", out _))
                    throw new ArgumentException("文件 MIME 类型无效。");
            }
            else foreach (var property in obj) ValidateFileValues(property.Value);
        }
        if (node is JsonArray array) foreach (var item in array) ValidateFileValues(item);
    }
}
