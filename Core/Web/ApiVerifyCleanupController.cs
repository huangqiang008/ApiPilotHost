using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

/// <summary>指定当前项目和清理类别。All 覆盖整个类别，不能同时指定 ID。GenerationIds 只适用于计划清理。</summary>
public sealed class ApiVerifyCleanupRequest
{
    public string ProjectId { get; set; } = "";
    public string Kind { get; set; } = "";
    public List<string> Ids { get; set; } = new();
    public List<string> GenerationIds { get; set; } = new();
    public bool All { get; set; }
}

public sealed partial class ApiVerifyController
{
    /// <summary>统一清理项目内容。校验错误返回 400，目标已变化或存在活动任务等冲突返回 409。</summary>
    [HttpPost("maintenance/delete")]
    public async Task<IActionResult> Cleanup([FromBody] ApiVerifyCleanupRequest request, CancellationToken ct)
    {
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>().CleanupAsync(request, ct)); }
        catch (ArgumentException e) { return BadRequest(new { error = e.Message }); }
        catch (InvalidOperationException e) { return Conflict(new { error = e.Message }); }
    }
}
