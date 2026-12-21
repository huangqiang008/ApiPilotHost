using System.Text.Json;

namespace TestPilot.Api.Services.Mcp.Tools;

internal sealed class McpToolDispatcher(
    ScanTool scanTool,
    GetApisTool getApisTool,
    DescriptionsTool descriptionsTool,
    ExecuteTool executeTool,
    ExecutionTool executionTool,
    PlanGenerationService generation,
    IPlanService plans,
    IProjectRepository projects)
{
    internal async Task<object?> DispatchAsync(string name, JsonElement args, CancellationToken ct)
    {
        // 仅接受旧版别名，工具目录只列出新名称。
        if (name.StartsWith("apiverify_", StringComparison.Ordinal))
            name = "testpilot_" + name["apiverify_".Length..];
        return name switch
        {
            "testpilot_list_projects" => new
            {
                projects = (await projects.ProjectSummariesAsync(ct)).Select(p =>
                    new { projectId = p.Id, p.Name, p.SourceMode, p.SourcePath, p.ApiCount, p.PlanCount })
            },
            "testpilot_scan_apis" => await scanTool.HandleAsync(args, ct),
            "testpilot_get_apis" => await getApisTool.HandleAsync(args, ct),
            "testpilot_complete_descriptions" => await descriptionsTool.HandleAsync(args, ct),
            "testpilot_get_plan_context" => await generation.ContextAsync(args, ct),
            "testpilot_save_plans" => await generation.SaveAsync(args, ct),
            "testpilot_validate_plan" => await plans.ValidateAsync(ToolArguments.RequiredString(args, "plan_id"), ct, ToolArguments.RequiredString(args, "project_id"), ToolArguments.RowIds(args)) ?? throw new KeyNotFoundException("计划不存在。"),
            "testpilot_execute_plan" => await executeTool.HandleAsync(args, ct),
            "testpilot_execution" => await executionTool.HandleAsync(args, ct),
            _ => throw new ArgumentException("当前版本不支持此MCP工具，请刷新工具列表。")
        };
    }
}
