using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Preparations;

internal sealed partial class PreparationService(IPlanningRepository store) : IPreparationService
{
    /// <summary>在传入计划上应用环境、输入和可选的步骤角色，再校验文件和计划结构。</summary>
    /// <remarks>此方法先修改对象再校验。调用方应传入工作区写入副本，并将异常传出写回调以放弃整次提交。</remarks>
    private static void ApplyPreparation(TestPilotPlan plan, string revision, string environmentId, Dictionary<string, JsonNode?> values, TestPilotWorkspace workspace,
        Dictionary<string, string>? authRoles = null, List<TestPilotDataRow>? rows = null, int? rowsVersion = null,
        bool confirmConversion = false, string[]? inherit = null)
    {
        if (revision != RevisionHash.Plan(workspace.ProjectId, plan)) throw new InvalidOperationException("计划已被智能体或其他页面修改，请刷新后重新填写：" + plan.Name);
        if (rows != null)
        {
            if (rowsVersion != 1 || plan.DataRowsVersion is not (null or 1))
                throw new ArgumentException("仅支持 dataRowsVersion=1。");
            if (plan.DataRows.Count > 0 && plan.DataRowsVersion == null && !confirmConversion)
                throw new ArgumentException("请先预览并确认旧数据转换。");
            plan.DataRowsVersion = rowsVersion;
            plan.DataRows = rows;
        }
        var unsupported = TestPilotCompactPolicy.Unsupported(plan);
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
                if (!string.IsNullOrEmpty(role) && !TestPilotRoleCredentials.IsAnonymous(role) &&
                    TestPilotRoleCredentials.Find(environment, role) is null && !string.Equals(step.AuthRole, role, StringComparison.Ordinal))
                    throw new ArgumentException($"角色“{role}”不在所选环境中，请先到设置添加角色token。");
                step.AuthRole = role;
            }
        }
        plan.EnvironmentId = environmentId;
        if (inherit?.Any(name => string.IsNullOrEmpty(name) || !values.TryGetValue(name, out var value) ||
            value != null || plan.Profile?.Parameters.ContainsKey(name) != true) == true)
            throw new ArgumentException("仅可恢复已有绑定的空参数。");
        // 未提交的参数保留原值，显式提交 null 才会清空。集中准备页靠这个区别保留已上传文件。
        foreach (var parameter in plan.Parameters) if (values.TryGetValue(parameter.Name, out var value))
        {
            if (value is JsonObject marker && marker["storedFile"]?.ToString() == "true" && !marker.ContainsKey("base64") &&
                parameter.Value is JsonObject old && old.ContainsKey("base64") && marker["fileName"]?.ToString() == old["fileName"]?.ToString()) continue;
            if (value == null && inherit?.Contains(parameter.Name) != true) plan.Profile?.Parameters.Remove(parameter.Name);
            parameter.Value = value?.DeepClone();
        }
        foreach (var parameter in plan.Parameters.Where(p => p.Value is not null && (p.Type == "file" || p.Value is JsonObject obj && obj.ContainsKey("base64") && obj.ContainsKey("fileName")))) TestPilotRunner.ValidateFileValues(parameter.Value);
        // 保存时检查结构。缺少业务输入等就绪问题随响应返回，用户仍能保存部分进度。
        var errors = TestPilotRunner.ValidateForStorage(plan, workspace);
        if (errors.Count > 0) throw new ArgumentException(plan.Name + "：" + string.Join("；", errors));
        plan.UpdatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>返回当前项目全部计划的准备信息，供集中编辑和按就绪状态筛选使用。</summary>
    public async Task<PreparationOverviewDto> PreparationsAsync(CancellationToken ct, string projectId)
    {
        var workspace = await store.ReadPlanningAsync(ct, projectId);
        return PreparationOverview(workspace);
    }

    /// <summary>构造集中准备页的参数视图。文件内容虽不展示，版本仍按完整计划计算，替换同名文件也会改变版本。</summary>
    private static PreparationOverviewDto PreparationOverview(TestPilotWorkspace workspace) => new(
        workspace.ProjectId, RevisionHash.Environment(workspace),
        workspace.Environments.Select(e => new EnvironmentOptionDto(e.Id, e.Name, e.BaseUrl)),
        TestPilotUploadLimits.MaxFileBytes, TestPilotUploadLimits.MaxPreparationBytes,
        workspace.Plans.Select(plan => new PreparationItemDto(
            plan.Id, plan.Name, plan.Category, plan.EnvironmentId, plan.UpdatedAt, RevisionHash.Plan(workspace.ProjectId, plan),
            plan.Parameters.Select(p => p.WithoutFileContents()),
            TestPilotRunner.InheritedHeaders(plan, workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId), workspace.Apis),
            TestPilotCompactPolicy.Unsupported(plan), TestPilotRunner.ValidateForExecution(plan, workspace),
            plan.Design?.PendingConfirmations ?? new(),
            ParameterSources(plan, workspace), plan.DataRowsVersion, plan.DataRows, TestPilotRunner.Origins(plan, workspace))));

    // 参数类型推断只需要占位符所在的结构和请求模型，不向集中准备页发送实际请求值。
    private static IEnumerable<ParameterSourceDto> ParameterSources(TestPilotPlan plan, TestPilotWorkspace workspace)
    {
        var names = plan.Parameters.Where(p => string.IsNullOrEmpty(p.Type) || p.Type == "auto")
            .Select(p => "{{" + p.Name + "}}").ToHashSet(StringComparer.Ordinal);
        if (names.Count == 0) yield break;
        JsonNode? Placeholders(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                var body = new JsonObject();
                foreach (var (key, child) in obj)
                    if (Placeholders(child) is { } match) body[key] = match;
                return body.Count > 0 ? body : null;
            }
            if (node is JsonArray array)
            {
                var items = new JsonArray();
                foreach (var child in array)
                    if (Placeholders(child) is { } match) items.Add(match);
                return items.Count > 0 ? items : null;
            }
            return node is JsonValue value && value.TryGetValue<string>(out var text) && names.Contains(text)
                ? value.DeepClone() : null;
        }
        foreach (var step in plan.Steps)
            if (Placeholders(step.Input["body"]) is { } body)
                yield return new ParameterSourceDto(step.ApiId, body,
                    step.ApiSnapshot?.RequestSchema ?? workspace.Apis.FirstOrDefault(a => a.Id == step.ApiId)?.RequestSchema);
    }

    /// <summary>先核对项目和共享的环境版本，再逐条检查计划版本。拒绝重复计划 ID，防止同批次多次覆盖同一份输入。</summary>
    internal static void ApplyPreparations(TestPilotPreparationBatchRequest request, TestPilotWorkspace workspace)
    {
        if (workspace.ProjectId != request.ProjectId) throw new InvalidOperationException("当前项目已切换，请重新读取执行准备。");
        if (request.EnvironmentRevision != RevisionHash.Environment(workspace)) throw new InvalidOperationException("环境配置已变化，请重新读取执行准备。");
        if (request.Items is null || request.Items.Count is < 1 or > 50 || request.Items.Any(i => i is null) || request.Items.Select(i => i.PlanId).Distinct().Count() != request.Items.Count)
            throw new ArgumentException("每次保存1–50条不同计划。");
        foreach (var item in request.Items)
        {
            var plan = workspace.Plans.FirstOrDefault(p => p.Id == item.PlanId) ?? throw new KeyNotFoundException("计划不存在于当前项目。");
            ApplyPreparation(plan, item.Revision, item.EnvironmentId, item.Values, workspace, rows: item.DataRows, rowsVersion: item.DataRowsVersion, confirmConversion: item.ConfirmConversion);
        }
    }

    /// <summary>一次提交所选计划，返回完整准备视图。前端只合并已保存的条目，以保留其他未提交草稿。</summary>
    public async Task<PreparationOverviewDto> SavePreparationsAsync(TestPilotPreparationBatchRequest request, CancellationToken ct)
    {
        try
        {
            var result = await store.WriteWorkspaceAsync(request.ProjectId, workspace =>
            {
                // 整批共用一个工作区副本，任何一条版本冲突或校验失败都会撤销本批修改。
                ApplyPreparations(request, workspace);
                return PreparationOverview(workspace);
            }, ct);
            return result;
        }
        catch (KeyNotFoundException e) { throw new BusinessException(FailureKind.Missing, e.Message); }
        catch (ArgumentException e) { throw new BusinessException(FailureKind.Invalid, e.Message); }
        catch (FormatException) { throw new BusinessException(FailureKind.Invalid, "文件Base64内容无效，请重新选择文件。"); }
        catch (InvalidOperationException e) { throw new BusinessException(FailureKind.Conflict, e.Message); }
    }

    // 读取和保存返回同一结构。环境选项只传角色名和配置状态，不带环境凭据。
    private static PreparationDto SinglePreparation(TestPilotWorkspace workspace, TestPilotPlan plan) => new(
        workspace.ProjectId, plan.WithoutFileContents(), RevisionHash.Plan(workspace.ProjectId, plan),
        TestPilotExecutions.SingleRevision(workspace, plan), RevisionHash.Environment(workspace),
        workspace.Environments.Select(e => new PreparationEnvironmentDto(e.Id, e.Name, e.BaseUrl,
            e.RoleCredentials.Select(c => new RoleStatusDto(c.Role, TestPilotRoleCredentials.Configured(e, c))))),
        TestPilotUploadLimits.MaxFileBytes, TestPilotUploadLimits.MaxPreparationBytes,
        TestPilotRunner.InheritedHeaders(plan, workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId), workspace.Apis),
        TestPilotCompactPolicy.Unsupported(plan), TestPilotRunner.ValidateForExecution(plan, workspace),
        // 轻量工作区不带接口定义，只为缺少快照的旧步骤补充所引用的接口。
        workspace.Apis.Where(a => plan.Steps.Any(s => s.ApiSnapshot == null && s.ApiId == a.Id)));

    /// <summary>从同一份快照返回计划、环境选项、版本和就绪信息。</summary>
    public async Task<PreparationDto?> PreparationAsync(string id, CancellationToken ct, string projectId)
    {
        var workspace = await store.ReadPlanningAsync(ct, projectId, id);
        var plan = workspace.Plans.FirstOrDefault(p => p.Id == id);
        if (plan is null) return null;
        return SinglePreparation(workspace, plan);
    }

    /// <summary>按请求中的项目 ID 保存单条计划输入，返回更新后的计划、版本和执行阻塞项。</summary>
    /// <remarks>版本冲突返回 409，客户端应重新读取并核对草稿，不能只替换版本号后重试。</remarks>
    public async Task<PreparationDto> SavePreparationAsync(string id, TestPilotPreparationRequest request, CancellationToken ct)
    {
        try
        {
            var result = await store.WriteWorkspaceAsync(request.ProjectId, workspace =>
            {
                var plan = workspace.Plans.FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("计划不存在。");
                if (request.AuthRoles is null) throw new ArgumentException("执行角色配置不能为null。");
                // 旧客户端保存普通参数时可能没有环境版本。修改步骤角色依赖环境中的角色列表，此时必须核对版本。
                if (((request.AuthRoles.Count > 0 || request.DataRows != null) && request.EnvironmentRevision is null) ||
                    (request.EnvironmentRevision is not null && request.EnvironmentRevision != RevisionHash.Environment(workspace)))
                    throw new InvalidOperationException("环境配置已变化，请刷新后重新选择执行角色。");
                ApplyPreparation(plan, request.Revision, request.EnvironmentId, request.Values, workspace, request.AuthRoles, request.DataRows, request.DataRowsVersion, request.ConfirmConversion, request.InheritParameters);
                return SinglePreparation(workspace, plan);
            }, ct);
            return result;
        }
        catch (KeyNotFoundException e) { throw new BusinessException(FailureKind.Missing, e.Message); }
        catch (ArgumentException e) { throw new BusinessException(FailureKind.Invalid, e.Message); }
        catch (FormatException) { throw new BusinessException(FailureKind.Invalid, "文件Base64内容无效，请重新选择文件。"); }
        catch (InvalidOperationException e) { throw new BusinessException(FailureKind.Conflict, e.Message); }
    }
}
