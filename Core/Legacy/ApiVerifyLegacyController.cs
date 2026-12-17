using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    /// <summary>旧版清空接口目录入口，当前返回 410。网页统一使用 maintenance/delete 保留计划快照并清理目录。</summary>
    [HttpDelete("projects/{id}/apis")]
    public async Task<IActionResult> ClearProjectApis(string id, CancellationToken cancellationToken)
    {
        var result = await store.WriteAsync(state =>
        {
            var project = state.Projects.FirstOrDefault(candidate => candidate.Id == id);
            if (project is null) return (Found: false, Removed: 0);
            var workspace = project.Workspace;
            foreach (var plan in workspace.Plans) ApiVerifyPlanSnapshot.Ensure(plan, workspace);
            var removed = workspace.Apis.Count;
            workspace.Apis.Clear();
            workspace.Schemas = JsonSerializer.SerializeToElement(new { });
            workspace.ApiCatalogInitialized = true;
            project.UpdatedAt = workspace.UpdatedAt = DateTimeOffset.UtcNow;
            return (Found: true, Removed: removed);
        }, cancellationToken);
        return result.Found ? Ok(new { removed = result.Removed }) : NotFound();
    }

    /// <summary>
    /// 旧版文件扫描入口，当前返回 410。首次初始化由 Program.cs 读取文档，日常扫描使用 MCP 预览与提交。
    /// </summary>
    [HttpPost("apis/scan")]
    [RequestSizeLimit(MaxJsonDocumentBytes)]
    public async Task<IActionResult> ScanCurrentApi(CancellationToken cancellationToken)
    {
        try
        {
            var source = HttpContext.RequestServices.GetRequiredService<IApiVerifyOpenApiSource>();
            using var document = await source.LoadAsync(cancellationToken);
            var result = await store.WriteAsync(state => ApiVerifyOpenApiImporter.Import(state.Workspace, document.RootElement), cancellationToken);
            return Ok(new { added = result.Added, updated = result.Updated, total = result.Added + result.Updated });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "ApiVerify OpenAPI scan failed");
            return Problem(title: "扫描 OpenAPI 失败", detail: exception.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// 旧版 OpenAPI 文档导入入口，当前返回 410。模型解析与目录合并逻辑见 ApiVerifyOpenApiImporter。
    /// </summary>
    [HttpPost("apis/import")]
    [RequestSizeLimit(MaxJsonDocumentBytes)]
    public async Task<IActionResult> ImportOpenApi([FromBody] JsonElement document, CancellationToken cancellationToken)
    {
        try
        {
            var result = await store.WriteAsync(state => ApiVerifyOpenApiImporter.Import(state.Workspace, document), cancellationToken);
            return Ok(new { added = result.Added, updated = result.Updated, total = result.Added + result.Updated });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "ApiVerify OpenAPI import failed");
            return Problem(title: "导入 OpenAPI 失败", detail: exception.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    /// 旧版接口备注和标签编辑入口，当前返回 410。
    /// </summary>
    [HttpPatch("apis/notes")]
    public async Task<IActionResult> UpdateApiNotes([FromQuery] string id, [FromBody] ApiVerifyApiNotesRequest request, CancellationToken cancellationToken)
    {
        if (request.Notes?.Length > 4000 || request.Tags is null || request.Tags.Any(tag => tag is null || tag.Length > 64))
            return BadRequest(new { error = "API 备注最多 4000 字符，每个标签最多 64 字符。" });

        var changed = await store.WriteAsync(state =>
        {
            var api = state.Workspace.Apis.FirstOrDefault(candidate => candidate.Id == id);
            if (api is null) return false;
            api.Notes = request.Notes ?? "";
            api.Tags = request.Tags.Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList();
            return true;
        }, cancellationToken);
        return changed ? NoContent() : NotFound();
    }

    /// <summary>
    /// 旧版单接口试调入口，当前返回 410。工作台通过已保存的计划发起请求。
    /// </summary>
    [HttpPost("apis/try")]
    [RequestSizeLimit(300_000)]
    public async Task<IActionResult> TryApi([FromQuery] string id, [FromBody] ApiVerifyTryRequest request, CancellationToken cancellationToken)
    {
        try { return Ok(await runner.TryApiAsync(id, request.EnvironmentId, request.Input, cancellationToken)); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException exception) { return BadRequest(new { error = exception.Message }); }
    }

    /// <summary>
    /// 旧版整份计划保存入口，当前返回 410。计划结构由 MCP 保存，网页仅更新允许编辑的执行输入。
    /// </summary>
    [HttpPut("plans/{id}")]
    [RequestSizeLimit(8_000_000)]
    public async Task<IActionResult> SavePlan(string id, [FromBody] ApiVerifyPlan plan, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 100 || plan.Steps is null || plan.Steps.Any(s => s is null) || plan.Steps.Count > 100)
            return BadRequest(new { error = "计划 ID 或步骤数量无效。" });
        plan.Id = id;
        plan.Source = string.Equals(plan.Source, "ai", StringComparison.OrdinalIgnoreCase) ? "ai" : "manual";
        plan.Name = (plan.Name ?? "").Trim();
        plan.Description ??= "";
        if (plan.Name.Length > 120 || plan.Description.Length > 4000)
            return BadRequest(new { error = "计划名称或说明过长。" });

        var result = await store.WriteAsync(state =>
        {
            if (plan.Steps.Any(step => !string.IsNullOrWhiteSpace(step.PreScript) || !string.IsNullOrWhiteSpace(step.PostScript)))
                return (Saved: false, Errors: new List<string> { "此计划含 JavaScript 脚本。为避免任意代码在本机执行，请使用结构化 input、Extract 和 Assertions 编排；MCP 导入脚本不会运行。" });
            var existing = state.Workspace.Plans.FirstOrDefault(item => item.Id == id);
            if (existing?.NeedsReview == true) { plan.NeedsReview = true; plan.ReviewReasons = existing.ReviewReasons; }
            if (existing is not null) ApiVerifyPlanSnapshot.Inherit(plan, existing);
            if (existing is not null) plan.CreatedAt = existing.CreatedAt;
            plan.UpdatedAt = DateTimeOffset.UtcNow;
            plan.CreatedAt = existing?.CreatedAt ?? plan.UpdatedAt;
            var errors = ApiVerifyRunner.ValidateForStorage(plan, state.Workspace);
            if (errors.Count > 0) return (Saved: false, Errors: errors);
            ApiVerifyPlanSnapshot.Ensure(plan, state.Workspace);
            if (existing is null) state.Workspace.Plans.Insert(0, plan);
            else state.Workspace.Plans[state.Workspace.Plans.IndexOf(existing)] = plan;
            return (Saved: true, Errors: errors);
        }, cancellationToken);
        return result.Saved ? Ok(plan) : BadRequest(new { errors = result.Errors });
    }

    /// <summary>
    /// 旧版单计划删除入口，当前返回 410。现用清理入口统一检查任务和生成记录的关联关系。
    /// </summary>
    [HttpDelete("plans/{id}")]
    public async Task<IActionResult> DeletePlan(string id, CancellationToken cancellationToken)
    {
        var removed = await store.WriteAsync(state => state.Workspace.Plans.RemoveAll(plan => plan.Id == id) > 0, cancellationToken);
        return removed ? NoContent() : NotFound();
    }

    /// <summary>
    /// 旧版服务端生成入口，当前返回 410。现用 MCP 通过读取上下文和保存计划两个操作完成生成。
    /// </summary>
    [HttpPost("ai/generate-plan")]
    public async Task<IActionResult> GeneratePlan([FromBody] ApiVerifyGenerateRequest request, CancellationToken cancellationToken)
    {
        try { return Ok(await ai.GenerateAsync(request, cancellationToken)); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "ApiVerify AI plan generation failed");
            return Problem(title: "AI 生成计划失败", detail: exception.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>
    /// 旧版同步执行入口，当前返回 410。网页和 MCP 共用 ApiVerifyExecutions 启动后台任务。
    /// </summary>
    [HttpPost("plans/{id}/execute")]
    public async Task<IActionResult> ExecutePlan(string id, CancellationToken cancellationToken)
    {
        try { return Ok(await runner.RunAsync(id, cancellationToken)); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (InvalidOperationException exception) { return BadRequest(new { error = exception.Message }); }
    }

    /// <summary>
    /// 旧版 AI 服务配置查询入口，当前返回 410。
    /// </summary>
    [HttpGet("ai/config")]
    public Task<ApiVerifyAiConfigurationStatus> GetAiConfiguration(CancellationToken cancellationToken) =>
        ai.GetConfigurationAsync(cancellationToken);

    /// <summary>
    /// 旧版 AI 服务配置写入入口，当前返回 410。当前 MCP 使用调用方的模型。
    /// </summary>
    [HttpPut("ai/config")]
    public async Task<IActionResult> SaveAiConfiguration([FromBody] ApiVerifyAiConfigurationRequest request, CancellationToken cancellationToken)
    {
        try { return Ok(await ai.SaveConfigurationAsync(request, cancellationToken)); }
        catch (ArgumentException exception) { return BadRequest(new { error = exception.Message }); }
    }

    // 此处保留旧路由签名。ApiVerifyLocalOnlyAttribute 对已撤下的操作返回 410。
    /// <summary>旧版项目导出入口，当前返回 410。导出副本的字段处理见 ApiVerifyBackups.ExportAsync。</summary>
    [HttpGet("projects/{id}/backup")]
    public async Task<IActionResult> ExportProject(string id, [FromQuery] bool includeSecrets, CancellationToken ct)
    {
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyBackups>().ExportAsync(id, includeSecrets, ct)); }
        catch (KeyNotFoundException) { return NotFound(); }
    }

    /// <summary>旧版导入预览入口，当前返回 410。预览阶段只检查格式和冲突，不提交项目。</summary>
    [HttpPost("backups/preview")]
    [RequestSizeLimit(8_000_000)]
    public async Task<IActionResult> PreviewBackup([FromBody] ApiVerifyImportRequest request, CancellationToken ct)
    {
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyBackups>().PreviewAsync(request, ct)); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or JsonException) { return BadRequest(new { error = e.Message }); }
    }

    /// <summary>旧版导入确认入口，当前返回 410。原流程依据之前生成的预览 ID 定位目标项目。</summary>
    [HttpPost("backups/{id}/apply")]
    public async Task<IActionResult> ApplyBackup(string id, CancellationToken ct)
    {
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyBackups>().ApplyAsync(id, ct)); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return Conflict(new { error = e.Message }); }
    }

    /// <summary>旧版报告差异入口，当前返回 410。比较逻辑按步骤匹配两个已保存的报告。</summary>
    [HttpGet("runs/{id}/compare")]
    public async Task<IActionResult> CompareRuns(string id, [FromQuery] string baselineId, CancellationToken ct)
    {
        var workspace = await store.ReadAsync(s => s.Workspace, ct);
        var current = workspace.Runs.FirstOrDefault(r => r.Id == id);
        var baseline = workspace.Runs.FirstOrDefault(r => r.Id == baselineId);
        if (current is null || baseline is null) return NotFound();
        return Ok(ApiVerifyReports.Compare(baseline, current));
    }

    /// <summary>旧版网页扫描预览入口，当前返回 410。MCP 通过 ApiVerifyScans.PrepareAsync 创建预览。</summary>
    [HttpPost("scans/preview")]
    public async Task<IActionResult> PreviewScan([FromBody] ApiVerifyScanRequest request, CancellationToken ct)
    {
        var source = request.SourcePath ?? await store.ReadAsync(s => s.Projects.First(p => p.Id == s.ActiveProjectId).SourcePath, ct);
        if (string.IsNullOrWhiteSpace(source)) return BadRequest(new { error = "请先绑定源码或提供 sourcePath。" });
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyScans>().PrepareAsync(source, ct)); }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidOperationException) { return BadRequest(new { error = e.Message }); }
    }

    /// <summary>旧版网页扫描确认入口，当前返回 410。MCP 直接调用 ApiVerifyScans.ApplyAsync。</summary>
    [HttpPost("scans/{id}/apply")]
    public async Task<IActionResult> ApplyScan(string id, CancellationToken ct)
    {
        try { return Ok(await HttpContext.RequestServices.GetRequiredService<ApiVerifyScans>().ApplyAsync(id, ct)); }
        catch (InvalidOperationException e) { return Conflict(new { error = e.Message }); }
    }

    /// <summary>旧版手动复查入口，当前返回 410。MCP 保存时通过 adopt_latest_apis 显式采纳新定义。</summary>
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

    /// <summary>旧版测试集保存入口，当前返回 410。现用批量执行只创建临时测试集。</summary>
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

    /// <summary>旧版测试集删除入口，当前返回 410。该操作只删除组合关系，保留成员计划。</summary>
    [HttpDelete("suites/{id}")]
    public async Task<IActionResult> DeleteSuite(string id, CancellationToken ct) =>
        await store.WriteAsync(s => s.Workspace.Suites.RemoveAll(x => x.Id == id) > 0, ct) ? NoContent() : NotFound();

    /// <summary>旧版测试集预检入口，当前返回 410。批量执行仍复用 ApiVerifySuites.Preflight。</summary>
    [HttpPost("suites/{id}/validate")]
    public async Task<IActionResult> ValidateSuite(string id, CancellationToken ct)
    {
        var workspace = await store.ReadAsync(s => s.Workspace, ct);
        var suite = workspace.Suites.FirstOrDefault(s => s.Id == id);
        if (suite is null) return NotFound();
        var items = ApiVerifySuites.Preflight.Check(suite, workspace);
        return Ok(new { valid = items.All(i => i.Errors.Count == 0), items });
    }

    /// <summary>旧版同步测试集入口，当前返回 410。批量执行改由后台任务驱动同一执行服务。</summary>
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

/// <summary>
/// 接口的业务备注和标签。
/// </summary>
public sealed class ApiVerifyApiNotesRequest
{
    /// <summary>业务备注。</summary>
    public string Notes { get; set; } = "";
    /// <summary>标签。</summary>
    public List<string> Tags { get; set; } = new List<string>();
}
