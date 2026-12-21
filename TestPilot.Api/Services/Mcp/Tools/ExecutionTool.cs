using System.Text.Json;

namespace TestPilot.Api.Services.Mcp.Tools;

internal sealed class ExecutionTool(IExecutionService executions, IResultService results, IRegressionService regression)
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
        if (executionAction == "record_diagnosis")
            return await regression.SaveDiagnosisAsync(projectId, ToolArguments.RequiredString(args,"run_id"),
                args.GetProperty("diagnosis").Deserialize<Diagnosis>(ContractJson.Options)!,
                ToolArguments.RequiredString(args,"revision"),ct);
        if (executionAction != "get")
        {
            string? Optional(string key) => args.TryGetProperty(key,out var field) ? field.GetString() : null;
            return await regression.QueryAsync(new(projectId,executionAction,executionAction == "audit" ? Optional("plan_id") : Optional("run_id") ?? Optional("batch_id") ?? Optional("generation_id"),
                Optional("baseline_id"),args.TryGetProperty("ignore",out var fields) ? fields.Deserialize<string[]>() : null,
                Optional("mode"),Optional("from"),Optional("to"),args.TryGetProperty("offset",out var start) ? start.GetInt32() : 0),ct);
        }
        if (args.TryGetProperty("batch_id", out var bid))
        {
            var id = bid.GetString()!;
            var batch = (await results.BatchesAsync(ct, projectId)).FirstOrDefault(b => b.Id == id)
                ?? throw new KeyNotFoundException("批次不存在。");
            var lines = (await results.CoverageAsync(id, ct, projectId))?.Lines ?? [];
            var offset = args.TryGetProperty("offset", out var position) ? position.GetInt32() : 0;
            return new { batch, total = lines.Count, offset, lines = lines.Skip(offset).Take(100) };
        }
        if (args.TryGetProperty("execution_id", out var eid)) return await executions.GetAsync(eid.GetString()!, ct, projectId) ?? throw new KeyNotFoundException("任务不存在。");
        return await results.GetRunAsync(ToolArguments.RequiredString(args, "run_id"), ct, projectId) ?? throw new KeyNotFoundException("执行记录不存在或已清理。");
    }
}
