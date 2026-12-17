using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

/// <summary>单计划输入补丁。允许切换环境、按参数名赋值和按步骤 ID 调整角色，拒绝未声明字段以防误提交整份计划。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ApiVerifyPreparationRequest
{
    public string ProjectId { get; set; } = "";
    public string Revision { get; set; } = "";
    public string EnvironmentId { get; set; } = "";
    public Dictionary<string, JsonNode?> Values { get; set; } = new();
    public string? EnvironmentRevision { get; set; }
    /// <summary>键为步骤 ID。省略的步骤保留角色，空字符串恢复默认认证，anonymous 明确排除公共认证。</summary>
    public Dictionary<string, string> AuthRoles { get; set; } = new();
}

/// <summary>集中准备的一条计划修改。使用该计划自身的版本，仅携带用户修改的参数。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ApiVerifyPreparationItem
{
    public string PlanId { get; set; } = "";
    public string Revision { get; set; } = "";
    public string EnvironmentId { get; set; } = "";
    public Dictionary<string, JsonNode?> Values { get; set; } = new();
}

/// <summary>同一项目下的一次集中保存。所有条目共享环境版本，任一条冲突时整批不提交。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ApiVerifyPreparationBatchRequest
{
    public string ProjectId { get; set; } = "";
    public string EnvironmentRevision { get; set; } = "";
    public List<ApiVerifyPreparationItem> Items { get; set; } = new();
}

public sealed partial class ApiVerifyController
{
    // 计划按条校验版本，环境由多个计划共用，单独校验。编辑无关计划不会使本次输入失效。
    private static string PreparationRevision(ApiVerifyPlan plan) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan, JsonOptions)));
    internal static string PreparationEnvironmentRevision(ApiVerifyWorkspace workspace) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(workspace.Environments, JsonOptions)));

    /// <summary>在传入计划上应用环境、输入和可选的步骤角色，再校验文件和计划结构。</summary>
    /// <remarks>此方法先修改对象再校验。调用方应传入工作区写入副本，并将异常传出写回调以放弃整次提交。</remarks>
    private static void ApplyPreparation(ApiVerifyPlan plan, string revision, string environmentId, Dictionary<string, JsonNode?> values, ApiVerifyWorkspace workspace,
        Dictionary<string, string>? authRoles = null)
    {
        if (revision != PreparationRevision(plan)) throw new InvalidOperationException("计划已被智能体或其他页面修改，请刷新后重新填写：" + plan.Name);
        var unsupported = ApiVerifyCompactPolicy.Unsupported(plan);
        if (unsupported.Count > 0) throw new ArgumentException(string.Join("；", unsupported));
        if (values is null || values.Keys.Any(k => !plan.Parameters.Any(p => p.Name == k))) throw new ArgumentException("只能填写计划已声明的参数。");
        if (authRoles is not null)
        {
            var environment = workspace.Environments.FirstOrDefault(e => e.Id == environmentId);
            foreach (var (stepId, role) in authRoles)
            {
                var step = plan.Steps.FirstOrDefault(s => s.Id == stepId);
                if (step is null || step.Kind == "manual") throw new ArgumentException("只能修改已有接口步骤的执行角色。");
                if (role is null || role.Length > 80 || role != role.Trim() || role.Any(char.IsControl)) throw new ArgumentException("执行角色名称无效。");
                // 切换到未配置原角色的环境时，允许保留原角色名，执行前再提示补齐。新选择的命名角色须存在于目标环境。
                if (!string.IsNullOrEmpty(role) && !ApiVerifyRoleCredentials.IsAnonymous(role) &&
                    ApiVerifyRoleCredentials.Find(environment, role) is null && !string.Equals(step.AuthRole, role, StringComparison.Ordinal))
                    throw new ArgumentException($"角色“{role}”不在所选环境中，请先到设置添加角色token。");
                step.AuthRole = role;
            }
        }
        plan.EnvironmentId = environmentId;
        // 未提交的参数保留原值，显式提交 null 才会清空。集中准备页靠这个区别保留已上传文件。
        foreach (var parameter in plan.Parameters) if (values.TryGetValue(parameter.Name, out var value))
        {
            if (value is JsonObject marker && marker["storedFile"]?.ToString() == "true" && !marker.ContainsKey("base64") &&
                parameter.Value is JsonObject old && old.ContainsKey("base64") && marker["fileName"]?.ToString() == old["fileName"]?.ToString()) continue;
            parameter.Value = value?.DeepClone();
        }
        foreach (var parameter in plan.Parameters.Where(p => p.Value is not null && (p.Type == "file" || p.Value is JsonObject obj && obj.ContainsKey("base64") && obj.ContainsKey("fileName")))) ApiVerifyRunner.ValidateFileValues(parameter.Value);
        // 保存时检查结构。缺少业务输入等就绪问题随响应返回，用户仍能保存部分进度。
        var errors = ApiVerifyRunner.ValidateForStorage(plan, workspace);
        if (errors.Count > 0) throw new ArgumentException(plan.Name + "：" + string.Join("；", errors));
        plan.UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>返回当前项目全部计划的准备信息，供集中编辑和按就绪状态筛选使用。</summary>
    [HttpGet("preparations")]
    public async Task<IActionResult> Preparations(CancellationToken ct)
    {
        var workspace = await store.ReadPlanningAsync(ct);
        return Ok(PreparationOverview(workspace));
    }

    /// <summary>构造集中准备页的参数视图。文件内容虽不展示，版本仍按完整计划计算，替换同名文件也会改变版本。</summary>
    private static object PreparationOverview(ApiVerifyWorkspace workspace) => new
    {
        projectId = workspace.ProjectId, environmentRevision = PreparationEnvironmentRevision(workspace),
        environments = workspace.Environments.Select(e => new { e.Id, e.Name, e.BaseUrl }),
        maxFileBytes = ApiVerifyUploadLimits.MaxFileBytes, maxPreparationBytes = ApiVerifyUploadLimits.MaxPreparationBytes,
        items = workspace.Plans.Select(plan => new
        {
            planId = plan.Id, plan.Name, plan.Category, plan.EnvironmentId, plan.UpdatedAt, revision = PreparationRevision(plan),
            // 文件内容保留在计划中，集中准备页只需要文件名和类型，不能把这里的占位对象当作文件重新提交。
            parameters = plan.Parameters.Select(p => new { p.Name, p.Description, p.Type, p.Choices,
                value = p.Value is JsonObject file && file.ContainsKey("base64") && file.ContainsKey("fileName")
                    ? new JsonObject { ["fileName"] = file["fileName"]?.DeepClone(), ["contentType"] = file["contentType"]?.DeepClone(), ["storedFile"] = true } : p.Value }),
            inheritedHeaders = ApiVerifyRunner.InheritedHeaders(plan, workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId)),
            unsupported = ApiVerifyCompactPolicy.Unsupported(plan), errors = ApiVerifyRunner.ValidateForExecution(plan, workspace),
            pendingConfirmations = plan.Design?.PendingConfirmations ?? new()
        })
    };

    /// <summary>先核对项目和共享的环境版本，再逐条检查计划版本。拒绝重复计划 ID，防止同批次多次覆盖同一份输入。</summary>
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

    /// <summary>一次提交所选计划，返回完整准备视图。前端只合并已保存的条目，以保留其他未提交草稿。</summary>
    [HttpPut("preparations")]
    [RequestSizeLimit(ApiVerifyUploadLimits.MaxPreparationBytes)]
    public async Task<IActionResult> SavePreparations([FromBody] ApiVerifyPreparationBatchRequest request, CancellationToken ct)
    {
        try
        {
            var result = await store.WriteAsync(s =>
            {
                // 整批共用一个工作区副本，任何一条版本冲突或校验失败都会撤销本批修改。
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

    // 读取和保存返回同一结构。环境选项只传角色名和配置状态，不带环境凭据。
    private static object SinglePreparation(ApiVerifyWorkspace workspace, ApiVerifyPlan plan) => new
    {
        projectId = workspace.ProjectId, plan = plan.WithoutFileContents(), revision = PreparationRevision(plan),
        executionRevision = ApiVerifyExecutions.SingleRevision(workspace, plan),
        environmentRevision = PreparationEnvironmentRevision(workspace),
        environments = workspace.Environments.Select(e => new
        {
            e.Id, e.Name, e.BaseUrl,
            roleCredentials = e.RoleCredentials.Select(c => new { c.Role, hasToken = !string.IsNullOrWhiteSpace(c.Token) })
        }),
        maxFileBytes = ApiVerifyUploadLimits.MaxFileBytes, maxPreparationBytes = ApiVerifyUploadLimits.MaxPreparationBytes,
        inheritedHeaders = ApiVerifyRunner.InheritedHeaders(plan, workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId)),
        unsupported = ApiVerifyCompactPolicy.Unsupported(plan), errors = ApiVerifyRunner.ValidateForExecution(plan, workspace)
    };

    /// <summary>从同一份快照返回计划、环境选项、版本和就绪信息。</summary>
    [HttpGet("plans/{id}/preparation")]
    public async Task<IActionResult> Preparation(string id, CancellationToken ct)
    {
        var workspace = await store.ReadPlanningAsync(ct);
        var plan = workspace.Plans.FirstOrDefault(p => p.Id == id);
        if (plan is null) return NotFound();
        return Ok(SinglePreparation(workspace, plan));
    }

    /// <summary>按请求中的项目 ID 保存单条计划输入，返回更新后的计划、版本和执行阻塞项。</summary>
    /// <remarks>版本冲突返回 409，客户端应重新读取并核对草稿，不能只替换版本号后重试。</remarks>
    [HttpPut("plans/{id}/preparation")]
    [RequestSizeLimit(ApiVerifyUploadLimits.MaxPreparationBytes)]
    public async Task<IActionResult> SavePreparation(string id, [FromBody] ApiVerifyPreparationRequest request, CancellationToken ct)
    {
        try
        {
            var result = await store.WriteAsync(s =>
            {
                if (s.ActiveProjectId != request.ProjectId) throw new InvalidOperationException("项目已切换，请刷新后重试。");
                var workspace = s.Workspace;
                var plan = workspace.Plans.FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("计划不存在。");
                if (request.AuthRoles is null) throw new ArgumentException("执行角色配置不能为null。");
                // 旧客户端保存普通参数时可能没有环境版本。修改步骤角色依赖环境中的角色列表，此时必须核对版本。
                if ((request.AuthRoles.Count > 0 && request.EnvironmentRevision is null) ||
                    (request.EnvironmentRevision is not null && request.EnvironmentRevision != PreparationEnvironmentRevision(workspace)))
                    throw new InvalidOperationException("环境配置已变化，请刷新后重新选择执行角色。");
                ApplyPreparation(plan, request.Revision, request.EnvironmentId, request.Values, workspace, request.AuthRoles);
                return SinglePreparation(workspace, plan);
            }, ct);
            return Ok(result);
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException e) { return BadRequest(new { error = e.Message }); }
        catch (FormatException) { return BadRequest(new { error = "文件Base64内容无效，请重新选择文件。" }); }
        catch (InvalidOperationException e) { return Conflict(new { error = e.Message }); }
    }
}
