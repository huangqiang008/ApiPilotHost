using System.Text.Json;

namespace TestPilot.Api.Services.Mcp.Tools;

internal sealed class ExecuteTool(IExecutionService executions)
{
    internal async Task<object> HandleAsync(JsonElement args, CancellationToken ct)
    {
        var execution = await executions.StartAsync(new() { DataRowIds = ToolArguments.RowIds(args), TargetId = ToolArguments.RequiredString(args, "plan_id"),
            ProjectId = ToolArguments.RequiredString(args, "project_id"), Revision = ToolArguments.RequiredString(args, "revision") }, ct);
        return new { executionId = execution.Id, execution.Status, execution.Name };
    }
}
