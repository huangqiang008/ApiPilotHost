using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    /// <summary>
    /// 只检查计划能否执行。网页通过 executions 启动任务，MCP 使用 apiverify_execute_plan。
    /// </summary>
    [HttpPost("plans/{id}/validate")]
    public async Task<IActionResult> ValidatePlan(string id, CancellationToken cancellationToken)
    {
        var result = await ValidateCurrentPlanAsync(id, cancellationToken);
        return result is null ? NotFound() : Ok(result);
    }

    private async Task<object?> ValidateCurrentPlanAsync(string id, CancellationToken ct)
    {
        var workspace = await store.ReadPlanningAsync(ct, id);
        var plan = workspace.Plans.FirstOrDefault();
        if (plan is null) return null;
        var errors = ApiVerifyRunner.ValidateForExecution(plan, workspace);
        var environment = workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId);
        return new { workspace.ProjectId, planId = id, plan.Name, plan.EnvironmentId, environment?.BaseUrl,
            revision = ApiVerifyExecutions.SingleRevision(workspace, plan), valid = errors.Count == 0, errors };
    }
}
