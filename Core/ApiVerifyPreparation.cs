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

public sealed partial class ApiVerifyController
{
    private static string PreparationRevision(ApiVerifyPlan plan) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan, JsonOptions)));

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
                if (request.Revision != PreparationRevision(plan)) throw new InvalidOperationException("计划已被智能体或其他页面修改，请刷新后重新填写。");
                var unsupported = ApiVerifyCompactPolicy.Unsupported(plan);
                if (unsupported.Count > 0) throw new ArgumentException(string.Join("；", unsupported));
                if (request.Values is null || request.Values.Keys.Any(k => !plan.Parameters.Any(p => p.Name == k))) throw new ArgumentException("只能填写计划已声明的参数。");
                plan.EnvironmentId = request.EnvironmentId;
                foreach (var parameter in plan.Parameters) if (request.Values.TryGetValue(parameter.Name, out var value)) parameter.Value = value?.DeepClone();
                foreach (var parameter in plan.Parameters.Where(p => p.Type == "file" && p.Value is not null)) ApiVerifyRunner.ValidateFileValues(parameter.Value);
                var errors = ApiVerifyRunner.ValidateForStorage(plan, workspace);
                if (errors.Count > 0) throw new ArgumentException(string.Join("；", errors));
                plan.UpdatedAt = DateTimeOffset.UtcNow;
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
