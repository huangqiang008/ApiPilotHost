using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ApiVerifyPreparationRequest
{
    public string ProjectId { get; set; } = "";
    public string Revision { get; set; } = "";
    public string EnvironmentId { get; set; } = "";
    public Dictionary<string, JsonNode?> Values { get; set; } = new();
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ApiVerifyPreparationItem
{
    public string PlanId { get; set; } = "";
    public string Revision { get; set; } = "";
    public string EnvironmentId { get; set; } = "";
    public Dictionary<string, JsonNode?> Values { get; set; } = new();
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ApiVerifyPreparationBatchRequest
{
    public string ProjectId { get; set; } = "";
    public string EnvironmentRevision { get; set; } = "";
    public List<ApiVerifyPreparationItem> Items { get; set; } = new();
}

public sealed partial class ApiVerifyController
{
    private static string PreparationRevision(ApiVerifyPlan plan) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan, JsonOptions)));
    internal static string PreparationEnvironmentRevision(ApiVerifyWorkspace workspace) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(workspace.Environments, JsonOptions)));

    private static void ApplyPreparation(ApiVerifyPlan plan, string revision, string environmentId, Dictionary<string, JsonNode?> values, ApiVerifyWorkspace workspace)
    {
        if (revision != PreparationRevision(plan)) throw new InvalidOperationException("计划已被智能体或其他页面修改，请刷新后重新填写：" + plan.Name);
        var unsupported = ApiVerifyCompactPolicy.Unsupported(plan);
        if (unsupported.Count > 0) throw new ArgumentException(string.Join("；", unsupported));
        if (values is null || values.Keys.Any(k => !plan.Parameters.Any(p => p.Name == k))) throw new ArgumentException("只能填写计划已声明的参数。");
        plan.EnvironmentId = environmentId;
        foreach (var parameter in plan.Parameters) if (values.TryGetValue(parameter.Name, out var value)) parameter.Value = value?.DeepClone();
        foreach (var parameter in plan.Parameters.Where(p => p.Value is not null && (p.Type == "file" || p.Value is JsonObject obj && obj.ContainsKey("base64") && obj.ContainsKey("fileName")))) ApiVerifyRunner.ValidateFileValues(parameter.Value);
        var errors = ApiVerifyRunner.ValidateForStorage(plan, workspace);
        if (errors.Count > 0) throw new ArgumentException(plan.Name + "：" + string.Join("；", errors));
        plan.UpdatedAt = DateTimeOffset.UtcNow;
    }

    [HttpGet("preparations")]
    public async Task<IActionResult> Preparations(CancellationToken ct)
    {
        var workspace = await store.ReadAsync(s => s.Workspace, ct);
        return Ok(PreparationOverview(workspace));
    }

    private static object PreparationOverview(ApiVerifyWorkspace workspace) => new
    {
        projectId = workspace.ProjectId, environmentRevision = PreparationEnvironmentRevision(workspace),
        environments = workspace.Environments.Select(e => new { e.Id, e.Name, e.BaseUrl }),
        maxFileBytes = ApiVerifyUploadLimits.MaxFileBytes, maxPreparationBytes = ApiVerifyUploadLimits.MaxPreparationBytes,
        items = workspace.Plans.Select(plan => new
        {
            planId = plan.Id, plan.Name, plan.Category, plan.EnvironmentId, plan.UpdatedAt, revision = PreparationRevision(plan),
            parameters = plan.Parameters.Select(p => new { p.Name, p.Description, p.Type, p.Choices,
                value = p.Value is JsonObject file && file.ContainsKey("base64") && file.ContainsKey("fileName")
                    ? new JsonObject { ["fileName"] = file["fileName"]?.DeepClone(), ["contentType"] = file["contentType"]?.DeepClone(), ["storedFile"] = true } : p.Value }),
            inheritedHeaders = ApiVerifyRunner.InheritedHeaders(plan, workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId)),
            unsupported = ApiVerifyCompactPolicy.Unsupported(plan), errors = ApiVerifyRunner.ValidateForExecution(plan, workspace),
            pendingConfirmations = plan.Design?.PendingConfirmations ?? new()
        })
    };

    internal static void ApplyPreparations(ApiVerifyPreparationBatchRequest request, ApiVerifyWorkspace workspace)
    {
        if (workspace.ProjectId != request.ProjectId) throw new InvalidOperationException("当前项目已切换，请重新读取执行准备。");
        if (request.EnvironmentRevision != PreparationEnvironmentRevision(workspace)) throw new InvalidOperationException("环境配置已变化，请重新读取执行准备。");
        if (request.Items is null || request.Items.Count is < 1 or > 50 || request.Items.Any(i => i is null) || request.Items.Select(i => i.PlanId).Distinct().Count() != request.Items.Count)
            throw new ArgumentException("每次保存1–50条不同计划。");
        foreach (var item in request.Items)
        {
            var plan = workspace.Plans.FirstOrDefault(p => p.Id == item.PlanId) ?? throw new KeyNotFoundException("计划不存在于当前项目。");
            ApplyPreparation(plan, item.Revision, item.EnvironmentId, item.Values, workspace);
        }
    }

    [HttpPut("preparations")]
    [RequestSizeLimit(ApiVerifyUploadLimits.MaxPreparationBytes)]
    public async Task<IActionResult> SavePreparations([FromBody] ApiVerifyPreparationBatchRequest request, CancellationToken ct)
    {
        try
        {
            var result = await store.WriteAsync(s =>
            {
                ApplyPreparations(request, s.Workspace);
                return PreparationOverview(s.Workspace);
            }, ct);
            return Ok(result);
        }
        catch (KeyNotFoundException e) { return NotFound(new { error = e.Message }); }
        catch (ArgumentException e) { return BadRequest(new { error = e.Message }); }
        catch (FormatException) { return BadRequest(new { error = "文件Base64内容无效，请重新选择文件。" }); }
        catch (InvalidOperationException e) { return Conflict(new { error = e.Message }); }
    }

    [HttpGet("plans/{id}/preparation")]
    public async Task<IActionResult> Preparation(string id, CancellationToken ct)
    {
        var workspace = await store.ReadAsync(s => s.Workspace, ct);
        var plan = workspace.Plans.FirstOrDefault(p => p.Id == id);
        if (plan is null) return NotFound();
        return Ok(new { projectId = workspace.ProjectId, revision = PreparationRevision(plan), maxFileBytes = ApiVerifyUploadLimits.MaxFileBytes, maxPreparationBytes = ApiVerifyUploadLimits.MaxPreparationBytes, inheritedHeaders = ApiVerifyRunner.InheritedHeaders(plan, workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId)), unsupported = ApiVerifyCompactPolicy.Unsupported(plan), errors = ApiVerifyRunner.ValidateForExecution(plan, workspace) });
    }

    [HttpPut("plans/{id}/preparation")]
    [RequestSizeLimit(ApiVerifyUploadLimits.MaxPreparationBytes)]
    public async Task<IActionResult> SavePreparation(string id, [FromBody] ApiVerifyPreparationRequest request, CancellationToken ct)
    {
        try
        {
            var result = await store.WriteAsync(s =>
            {
                var workspace = s.Projects.FirstOrDefault(p => p.Id == request.ProjectId)?.Workspace ?? throw new KeyNotFoundException("项目不存在。");
                var plan = workspace.Plans.FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("计划不存在。");
                ApplyPreparation(plan, request.Revision, request.EnvironmentId, request.Values, workspace);
                return new { plan, revision = PreparationRevision(plan), errors = ApiVerifyRunner.ValidateForExecution(plan, workspace) };
            }, ct);
            return Ok(result);
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException e) { return BadRequest(new { error = e.Message }); }
        catch (FormatException) { return BadRequest(new { error = "文件Base64内容无效，请重新选择文件。" }); }
        catch (InvalidOperationException e) { return Conflict(new { error = e.Message }); }
    }
}
