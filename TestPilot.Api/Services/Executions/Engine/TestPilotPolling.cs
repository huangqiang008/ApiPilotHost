using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    /// <summary>无轮询配置时只执行一次。轮询时保留最后一次结果，并把耗时改为包含重试间隔的总耗时。</summary>
    private async Task<TestPilotStepResult> ExecuteStepAsync(TestPilotStep step, TestPilotOperation api,
        TestPilotEnvironment environment, Dictionary<string, string> variables, CancellationToken ct,
        Dictionary<string, JsonNode>? parameterValues = null, JsonElement schemas = default)
    {
        // 每次发送只读取入步变量。全部断言完成后才发布提取值，中间轮询结果不能进入后续请求。
        var (result, publish) = step.Poll is { } poll
            ? await PollAsync(step, api, environment, variables, ct, parameterValues, poll, schemas)
            : (await SendStepAsync(step, api, environment, variables, ct, parameterValues, schemas: schemas), true);
        if (ct.IsCancellationRequested || step.Extract.Count == 0) return result;
        var response = publish && result.ResponseBody is { } body ? JsonNode.Parse(body.GetRawText()) : null;
        var inputs = step.Extract.Any(e => e.JsonPath.Contains("[?", StringComparison.Ordinal)) && parameterValues is not null
            ? new Dictionary<string, JsonNode>(parameterValues, StringComparer.OrdinalIgnoreCase) : parameterValues;
        foreach (var extraction in step.Extract)
        {
            if (TryReadJsonPath(response, extraction.JsonPath, out var value, inputs) && value is not null)
            {
                variables[extraction.Name] = GetScalarText(value);
                if (parameterValues is not null) parameterValues[extraction.Name] = value;
                continue;
            }
            variables.Remove(extraction.Name);
            parameterValues?.Remove(extraction.Name);
            result.Passed = false;
            result.Error ??= $"无法提取 {extraction.Name}，响应路径 {extraction.JsonPath} 缺失或为空。";
        }
        return result;
    }

    private async Task<(TestPilotStepResult, bool)> PollAsync(TestPilotStep step, TestPilotOperation api,
        TestPilotEnvironment environment, Dictionary<string, string> variables, CancellationToken ct,
        Dictionary<string, JsonNode>? parameterValues, TestPilotPoll poll, JsonElement schemas)
    {
        var clock = Stopwatch.StartNew();
        // 所有尝试和间隔共用轮询总时限。单次请求仍受 SendStepAsync 的请求超时限制。
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(poll.TimeoutMs);
        TestPilotStepResult? result = null;
        try
        {
            for (var attempt = 1; attempt <= poll.MaxAttempts; attempt++)
            {
                result = await SendStepAsync(step, api, environment, variables, timeout.Token, parameterValues, schemas: schemas);
                result.Attempts = attempt;
                timeout.Token.ThrowIfCancellationRequested();
                // 传输失败或非 2xx 响应直接结束。只有成功收到 2xx 响应才读取任务状态并判断是否继续。
                if (result.StatusCode is null || result.StatusCode is < 200 or >= 300) break;
                JsonNode? actual = null;
                var found = result.ResponseBody is { } body && TryReadJsonPath(JsonNode.Parse(body.GetRawText()), poll.Path, out actual, parameterValues);
                // 失败值优先于目标值。命中目标仅结束等待，仍保留最后一次请求本身的断言结果。
                if (found && poll.FailureValues.Any(value => TestPilotJson.DeepEquals(value, actual)))
                { result.Passed = false; result.Error = "异步任务返回失败状态。"; break; }
                if (found && TestPilotJson.DeepEquals(actual, poll.Equals)) { result.ElapsedMs = clock.ElapsedMilliseconds; return (result, true); }
                result.Passed = false; result.Error = "轮询未达到期望状态。";
                if (attempt < poll.MaxAttempts) await Task.Delay(poll.IntervalMs, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && result != null)
        {
            result.Passed = false;
            result.Error = "轮询取消，后续请求和清理已停止，可能残留测试数据。";
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            errorLogger?.LogError(ex, "步骤 {StepId} 轮询超时", step.Id);
            result ??= new TestPilotStepResult { StepId = step.Id, ApiId = api.Id, Name = step.Name, Scenario = step.Scenario, AuthRole = step.AuthRole, Method = api.Method };
            result.Passed = false; result.Error = "等待异步任务超时。";
        }
        // 超时或耗尽尝试时，最后一个 pending 响应仅供报告查看，不产生可用变量。
        result!.ElapsedMs = clock.ElapsedMilliseconds;
        return (result, false);
    }
}
