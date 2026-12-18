using System.Text.Json;

namespace TestPilot.Api.Services.Mcp.Tools;

internal sealed class ExecutionTool(IExecutionService executions, IResultService results)
{
    internal async Task<object> HandleAsync(JsonElement args, CancellationToken ct)
    {
        var projectId = ToolArguments.RequiredString(args, "project_id");
        var executionAction = ToolArguments.RequiredString(args, "action");
        if (executionAction == "stop")
        {
            var id = ToolArguments.RequiredString(args, "execution_id");
            var stopped = await executions.StopAsync(id, ct, projectId);
            return new { stopped, status = stopped ? "stopping" : (await executions.GetAsync(id, ct, projectId))?.Status ?? "not_found" };
        }
        if (executionAction != "get") throw new ArgumentException("action须为get/stop。");
        if (args.TryGetProperty("execution_id", out var eid)) return await executions.GetAsync(eid.GetString()!, ct, projectId) ?? throw new KeyNotFoundException("任务不存在。");
        return await results.GetRunAsync(ToolArguments.RequiredString(args, "run_id"), ct, projectId) ?? throw new KeyNotFoundException("执行记录不存在或已清理。");
    }
}
