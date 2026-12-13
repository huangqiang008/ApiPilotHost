using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using System.Text;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    [HttpGet("projects/{id}/backup")]
    public async Task<IActionResult> ExportProject(string id, [FromQuery] bool includeSecrets, CancellationToken ct)
    {
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyBackups>().ExportAsync(id, includeSecrets, ct)); }
        catch (KeyNotFoundException) { return NotFound(); }
    }

    [HttpPost("backups/preview")]
    [RequestSizeLimit(8_000_000)]
    public async Task<IActionResult> PreviewBackup([FromBody] ApiVerifyImportRequest request, CancellationToken ct)
    {
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyBackups>().PreviewAsync(request, ct)); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or JsonException) { return BadRequest(new { error = e.Message }); }
    }

    [HttpPost("backups/{id}/apply")]
    public async Task<IActionResult> ApplyBackup(string id, CancellationToken ct)
    {
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyBackups>().ApplyAsync(id, ct)); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return Conflict(new { error = e.Message }); }
    }

    [HttpGet("runs/{id}/report")]
    public async Task<IActionResult> Report(string id, [FromQuery] string format, CancellationToken ct)
    {
        var run = await store.ReadAsync(s => s.Workspace.Runs.FirstOrDefault(r => r.Id == id), ct);
        if (run is null) return NotFound();
        return format switch
        {
            "html" => File(Encoding.UTF8.GetBytes(ApiVerifyReports.Html(run)), "text/html; charset=utf-8", "apiverify-report.html"),
            _ => BadRequest(new { error = "当前版本仅导出HTML报告。" })
        };
    }

    [HttpGet("runs/{id}/compare")]
    public async Task<IActionResult> CompareRuns(string id, [FromQuery] string baselineId, CancellationToken ct)
    {
        var workspace = await store.ReadAsync(s => s.Workspace, ct);
        var current = workspace.Runs.FirstOrDefault(r => r.Id == id);
        var baseline = workspace.Runs.FirstOrDefault(r => r.Id == baselineId);
        if (current is null || baseline is null) return NotFound();
        return Ok(ApiVerifyReports.Compare(baseline, current));
    }
    [HttpPost("executions")]
    public async Task<IActionResult> StartExecution([FromBody] ApiVerifyExecutionRequest request, CancellationToken ct)
    {
        if (request.Kind is not ("plan" or "batch")) return BadRequest(new { error = "请选择单条或批量执行计划。" });
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>().StartAsync(request, ct)); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { return BadRequest(new { error = e.Message }); }
    }

    [HttpGet("executions/batch-preparation")]
    public async Task<IActionResult> BatchPreparation(CancellationToken ct)
    {
        var workspace = await store.ReadAsync(s => s.Workspace, ct);
        return Ok(new { projectId = workspace.ProjectId, revision = ApiVerifyExecutions.BatchRevision(workspace),
            items = workspace.Plans.Select(plan => new { planId = plan.Id, plan.Name, plan.Category, steps = plan.Steps.Count,
                environment = workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId) is { } env ? env.Name + " · " + env.BaseUrl : "未配置环境",
                errors = ApiVerifyRunner.ValidateForExecution(plan, workspace) }) });
    }

    [HttpGet("executions/{id}")]
    public async Task<IActionResult> GetExecution(string id, CancellationToken ct) =>
        await HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>().GetAsync(id, ct) is { } result ? Ok(result) : NotFound();

    [HttpPost("executions/{id}/stop")]
    public async Task<IActionResult> StopExecution(string id, CancellationToken ct) =>
        await HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>().StopAsync(id, ct) ? NoContent() : NotFound();
    [HttpPost("scans/preview")]
    public async Task<IActionResult> PreviewScan([FromBody] ApiVerifyScanRequest request, CancellationToken ct)
    {
        var source = request.SourcePath ?? await store.ReadAsync(s => s.Projects.First(p => p.Id == s.ActiveProjectId).SourcePath, ct);
        if (string.IsNullOrWhiteSpace(source)) return BadRequest(new { error = "请先绑定源码或提供 sourcePath。" });
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyScans>().PrepareAsync(source, ct)); }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidOperationException) { return BadRequest(new { error = e.Message }); }
    }

    [HttpPost("scans/{id}/apply")]
    public async Task<IActionResult> ApplyScan(string id, CancellationToken ct)
    {
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyScans>().ApplyAsync(id, ct)); }
        catch (InvalidOperationException e) { return Conflict(new { error = e.Message }); }
    }

    [HttpPost("plans/{id}/review")]
    public async Task<IActionResult> ReviewPlan(string id, CancellationToken ct)
    {
        var error = await store.WriteAsync(s =>
        {
            var plan = s.Workspace.Plans.FirstOrDefault(p => p.Id == id);
            if (plan is null) return "not-found";
            var missing = plan.Steps.Where(step => step.Kind != "manual" && !s.Workspace.Apis.Any(a => a.Id == step.ApiId)).Select(step => step.ApiId).ToList();
            if (missing.Count > 0) return "接口已移除，请先修改或移除对应步骤：" + string.Join("；", missing);
            foreach (var step in plan.Steps)
            {
                if (s.Workspace.Apis.FirstOrDefault(a => a.Id == step.ApiId) is { } api) step.ApiSnapshot = ApiVerifyPlanSnapshot.Clone(api);
            }
            plan.SchemasSnapshot = s.Workspace.Schemas.Clone();
            plan.NeedsReview = false; plan.ReviewReasons.Clear(); plan.UpdatedAt = DateTimeOffset.UtcNow;
            return "";
        }, ct);
        return error == "" ? NoContent() : error == "not-found" ? NotFound() : BadRequest(new { error });
    }
    [HttpGet("overview")]
    public async Task<IActionResult> GetOverview(CancellationToken ct)
    {
        var workspace = await store.ReadAsync(s => s.Workspace, ct);
        var plans = workspace.Plans.Select(p =>
        {
            var latest = workspace.Runs.FirstOrDefault(r => r.PlanId == p.Id);
            return new { p.Id, p.Name, p.Category, steps = p.Steps.Count,
                pendingParameters = (p.DataRows.Count == 0 ? new[] { p } : p.DataRows.Where(r => r.Enabled).Select(r => ApiVerifyDataRows.Materialize(p, r)))
                    .Sum(row => row.Parameters.Count(x => x.Value is null || x.Value.ToString().Trim().Length == 0)),
                dataRows = p.DataRows.Count, enabledDataRows = p.DataRows.Count(r => r.Enabled),
                manualSteps = p.Steps.Count(s => s.Kind == "manual"),
                errors = ApiVerifyRunner.ValidateForExecution(p, workspace),
                latestRun = latest is null ? null : new { latest.Id, latest.Passed, latest.Status, latest.ElapsedMs, latest.StartedAt,
                    stale = p.NeedsReview || latest.StartedAt < p.UpdatedAt } };
        }).ToList();
        var designed = workspace.Plans.SelectMany(p => p.Steps).Where(s => s.Kind != "manual").Select(s => s.ApiId).ToHashSet();
        var latestRuns = workspace.Plans.Where(p => !p.NeedsReview).Select(p => workspace.Runs.FirstOrDefault(r => r.PlanId == p.Id && r.StartedAt >= p.UpdatedAt)).Where(r => r is not null).ToList();
        var passed = latestRuns.SelectMany(r => r!.Steps).Where(s => s.Passed && !s.Skipped).Select(s => s.ApiId).ToHashSet();
        return Ok(new { workspace.ProjectId, apiCount = workspace.Apis.Count, planCount = plans.Count, suiteCount = workspace.Suites.Count,
            designedApiCount = workspace.Apis.Count(a => designed.Contains(a.Id)), passedApiCount = workspace.Apis.Count(a => passed.Contains(a.Id)),
            pendingParameters = plans.Sum(p => p.pendingParameters), manualSteps = plans.Sum(p => p.manualSteps),
            readyPlans = plans.Count(p => p.errors.Count == 0), plans,
            apis = workspace.Apis.Select(a => new { a.Id, a.Name, designed = designed.Contains(a.Id), passed = passed.Contains(a.Id) }) });
    }
    [HttpPut("suites/{id}")]
    public async Task<IActionResult> SaveSuite(string id, [FromBody] ApiVerifySuite suite, CancellationToken ct)
    {
        if (id.Length is < 1 or > 100 || string.IsNullOrWhiteSpace(suite.Name) || suite.Name.Length > 120 ||
            suite.PlanIds is null || suite.PlanIds.Count is < 1 or > 50 || suite.PlanIds.Distinct().Count() != suite.PlanIds.Count)
            return BadRequest(new { error = "测试集需有名称、1–50 条不重复的计划。" });
        suite.Id = id;
        var saved = await store.WriteAsync(state =>
        {
            if (suite.PlanIds.Any(id => !state.Workspace.Plans.Any(p => p.Id == id))) return false;
            state.Workspace.Suites.RemoveAll(s => s.Id == id);
            state.Workspace.Suites.Add(suite);
            return true;
        }, ct);
        return saved ? Ok(suite) : BadRequest(new { error = "测试集引用了不存在的计划。" });
    }

    [HttpDelete("suites/{id}")]
    public async Task<IActionResult> DeleteSuite(string id, CancellationToken ct) =>
        await store.WriteAsync(s => s.Workspace.Suites.RemoveAll(x => x.Id == id) > 0, ct) ? NoContent() : NotFound();

    [HttpPost("suites/{id}/validate")]
    public async Task<IActionResult> ValidateSuite(string id, CancellationToken ct)
    {
        var workspace = await store.ReadAsync(s => s.Workspace, ct);
        var suite = workspace.Suites.FirstOrDefault(s => s.Id == id);
        if (suite is null) return NotFound();
        var items = ApiVerifySuites.Check(suite, workspace);
        return Ok(new { valid = items.All(i => i.Errors.Count == 0), items });
    }

    [HttpPost("suites/{id}/execute")]
    public async Task<IActionResult> ExecuteSuite(string id, CancellationToken ct)
    {
        var workspace = await store.ReadAsync(s => s.Workspace, ct);
        var suite = workspace.Suites.FirstOrDefault(s => s.Id == id);
        if (suite is null) return NotFound();
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifySuites>().RunAsync(suite, workspace, ct)); }
        catch (InvalidOperationException e) { return BadRequest(new { error = e.Message }); }
    }
}
