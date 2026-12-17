using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    /// <summary>接受单计划或临时批次。返回后台任务的初始信息，最终结果需用任务 ID 继续查询。</summary>
    [HttpPost("executions")]
    public async Task<IActionResult> StartExecution([FromBody] ApiVerifyExecutionRequest request, CancellationToken ct)
    {
        if (request.Kind is not ("plan" or "batch")) return BadRequest(new { error = "请选择单条或批量执行计划。" });
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>().StartAsync(request, ct)); }
        catch (ApiVerifyExecutions.Conflict e) { return Conflict(new { error = e.Message }); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { return BadRequest(new { error = e.Message }); }
    }

    /// <summary>一次返回全部计划的就绪错误和批量版本。页面确认后原样提交版本及有序的计划 ID，启动时再次校验。</summary>
    [HttpGet("executions/batch-preparation")]
    public async Task<IActionResult> BatchPreparation(CancellationToken ct)
    {
        var workspace = await store.ReadPlanningAsync(ct);
        return Ok(new { projectId = workspace.ProjectId, revision = ApiVerifyExecutions.BatchRevision(workspace),
            items = workspace.Plans.Select(plan => new { planId = plan.Id, plan.Name, plan.Category, steps = plan.Steps.Count,
                environment = workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId) is { } env ? env.Name + " · " + env.BaseUrl : "未配置环境",
                errors = ApiVerifyRunner.ValidateForExecution(plan, workspace) }) });
    }

    /// <summary>按任务 ID 获取进度和结果，非当前项目的任务与不存在的任务均返回 404。</summary>
    [HttpGet("executions/{id}")]
    public async Task<IActionResult> GetExecution(string id, CancellationToken ct) =>
        await HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>().GetAsync(id, ct) is { } result ? Ok(result) : NotFound();

    /// <summary>请求停止任务。204 表示请求已处理，页面仍需轮询，直到任务退出 running 状态。</summary>
    [HttpPost("executions/{id}/stop")]
    public async Task<IActionResult> StopExecution(string id, CancellationToken ct)
    {
        var service = HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>();
        if (await service.StopAsync(id, ct)) return NoContent();
        return await service.GetAsync(id, ct) is null ? NotFound() : Conflict(new { error = "任务已结束或正在停止。" });
    }
}
