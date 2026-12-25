using System.Security.Cryptography;
using System.Text.Json;

namespace TestPilot.Api.Services.Plans.Generation;

internal sealed class PlanGenerationService(IProjectRepository store)
{
    // 版本覆盖生成计划所用的定义、环境及已有设计。仅新增执行报告不会让编辑中的计划过期。
    private static string WorkspaceRevision(TestPilotWorkspace workspace, string? sourcePath) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { workspace.ProjectId, sourcePath, workspace.Apis, workspace.Schemas, workspace.Environments, workspace.Plans, workspace.Profiles, workspace.Generations }, ContractJson.Options)));

    /// <summary>组合当前项目、计划摘要、来源材料和版本，供调用方设计或维护计划。</summary>
    /// <remarks>源码检索和计划详情按需加载。仅需已有计划时可以保留已删除接口的快照，检索源码时必须选择现存接口。</remarks>
    internal async Task<object> ContextAsync(JsonElement args, CancellationToken ct)
    {
        var project = await store.ReadProjectAsync(ToolArguments.RequiredString(args, "project_id"), ct);
        var w = project.Workspace;
        var id = args.TryGetProperty("plan_id", out var p) ? p.GetString() : null;
        var plan = id is null ? null : w.Plans.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("计划不存在。");
        var keyword = args.TryGetProperty("keyword", out var k) ? k.GetString() : null;
        var envId = args.TryGetProperty("environment_id", out var e) ? e.GetString() : plan?.EnvironmentId;
        var generationId = args.TryGetProperty("generation_id", out var gid) ? gid.GetString() : plan?.GenerationId;
        var generation = generationId is null ? null : w.Generations.FirstOrDefault(g => g.Id == generationId) ?? throw new KeyNotFoundException("生成记录不存在。");
        var hasCases = args.TryGetProperty("test_cases", out var tc) && !string.IsNullOrWhiteSpace(tc.GetString()) || args.TryGetProperty("test_case_files", out var tcf) && tcf.GetArrayLength() > 0;
        var mode = TestPilotGenerationPolicy.ResolveMode(args.TryGetProperty("generation_mode", out var gm) ? gm.GetString() : null, hasCases);
        // 回看历史生成记录时若未提供新测例且未指定模式，沿用原模式，避免将已有用例误标为开发自测。
        if (!hasCases && !args.TryGetProperty("generation_mode", out _) && generation is not null) mode = generation.Mode;
        var references = args.TryGetProperty("reference_material", out var rm) ? rm.GetString() ?? "" : "";
        var changes = args.TryGetProperty("changes", out var ch) ? ch.GetString() ?? "" : "";
        if (references.Length > 100_000 || changes.Length > 30_000) throw new ArgumentException("需求/设计摘录最多100000字，变更范围最多30000字，请缩小范围。");
        // 普通列表查询不读取源码。显式指定生成目的、资料或模式会进入源码上下文分支，并要求有效的环境和接口范围。
        var wantsSource = args.TryGetProperty("include_source", out var inc) && inc.ValueKind == JsonValueKind.True || args.TryGetProperty("goal", out _) || hasCases || args.TryGetProperty("generation_mode", out _) || references.Length > 0 || changes.Length > 0;
        TestPilotPlanContext.Context? context = null;
        var apiIds = args.TryGetProperty("api_ids", out var selected) ? selected.Deserialize<List<string>>(ContractJson.Options) ?? throw new ArgumentException("api_ids不能为空") : plan?.Steps.Where(s => s.Kind != "manual").Select(s => s.ApiId).Distinct().ToList();
        var apis = apiIds is null || apiIds.Count == 0 ? w.Apis : w.Apis.Where(a => apiIds.Contains(a.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        var definitions = wantsSource || plan is not null
            ? new { apis, Schemas = TestPilotSchemaReferences.Collect(apis, w.Schemas) } : null;
        if (wantsSource)
        {
            if (apiIds?.Any(id => !w.Apis.Any(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) == true) throw new ArgumentException("所选接口已移除。先按plan_id读取原计划，再用api_ids指定现有接口获取源码上下文。");
            if (apis.Count is < 1 or > 250) throw new ArgumentException("请选择1–250个接口。");
            if (!w.Environments.Any(x => x.Id == envId)) throw new ArgumentException("请提供有效environment_id。");
            if (JsonSerializer.SerializeToUtf8Bytes(definitions, ContractJson.Options).Length > 128_000) throw new ArgumentException("接口定义过大，请用api_ids缩小范围。");
            context = TestPilotPlanContext.Read(new() { EnvironmentId = envId!, Goal = args.TryGetProperty("goal", out var goal) ? goal.GetString() ?? "" : "", TestCases = args.TryGetProperty("test_cases", out var cases) ? cases.GetString() ?? "" : "", TestCaseFiles = args.TryGetProperty("test_case_files", out var files) ? files.Deserialize<List<string>>() ?? new() : new(), PreferSourceCode = true }, project.SourcePath, apis, definitions!.Schemas, includeSourceWithCases: true);
        }
        return new
        {
            mode = "client_ai",
            completed = false,
            projectId = project.Id,
            sourceMode = ProjectSource.Mode(project.SourcePath),
            sourcePath = ProjectSource.PathOf(project.SourcePath),
            revision = WorkspaceRevision(w, project.SourcePath),
            environmentId = envId,
            generationMode = mode,
            referenceMaterial = references,
            changes,
            goal = args.TryGetProperty("goal", out var userGoal) ? userGoal.GetString() : null,
            generation,
            generations = w.Generations.Select(g => new { g.Id, g.Mode, g.Goal, g.Summary, gaps = g.Gaps.Count, g.CreatedAt }),
            setupTemplates = SetupTemplates.List(w),
            profiles = w.Profiles.Select(p => new { p.Id, p.Name, p.EnvironmentId, p.Version, p.DefaultRole, variables = p.Variables.Select(v => v.Key) }),
            plans = w.Plans.Where(x => string.IsNullOrWhiteSpace(keyword) || (x.Name + x.Description).Contains(keyword, StringComparison.OrdinalIgnoreCase)).Select(x => new { x.Id, x.Name, x.Category, steps = x.Steps.Count, x.DataRowsVersion, groups = x.DataRows.Count, x.UpdatedAt }),
            plan = plan?.WithoutFileContents(),
            environments = w.Environments.Select(x => new { x.Id, x.Name, x.BaseUrl, variableNames = x.Variables.Keys, headerNames = x.Headers.Keys,
                signing = x.Signing is { } signing
                    ? new { signing.PathPrefix, signing.Rule.ExcludedSuffix, signing.Rule.HeaderNames } : null,
                roles = TestPilotRoleCredentials.Describe(x),
                noDefault = x.Authentication?.NoDefault == true, exemptApiIds = x.Authentication?.ExemptApiIds,
                autoLogin = x.Authentication?.Login is { } login
                    ? new { login.ApiId, login.HeaderName, login.Prefix, roles = login.Accounts.Select(a => a.Role) } : null }),
            definitions,
            context,
            // 仅浏览列表时省去编排细节。选定环境、接口或历史记录后仍可直接设计或维护计划。
            instruction = !wantsSource && plan is null && generation is null && envId is null && apiIds is null
                ? TestPilotCompactPolicy.ListInstructions
                : TestPilotCompactPolicy.Instructions
        };
    }

    /// <summary>把一批新建或修改的计划和可选的生成记录写入指定项目，返回保存后的版本。</summary>
    /// <remarks>同一批次共享生成记录。只维护已有计划时保留原有来源关系，不能将其他项目的记录 ID 直接关联进来。</remarks>
    internal async Task<object> SaveAsync(JsonElement args, CancellationToken ct)
    {
        var projectId = ToolArguments.RequiredString(args, "project_id"); var revision = ToolArguments.RequiredString(args, "revision");
        var plans = args.GetProperty("plans").Deserialize<List<TestPilotPlan>>(ContractJson.Options) ?? throw new ArgumentException("plans不能为null。");
        var generation = args.TryGetProperty("generation", out var gen) ? gen.Deserialize<TestPilotGeneration>(ContractJson.Options) ?? throw new ArgumentException("generation不能为null。") : null;
        if (generation is not null) { TestPilotGenerationPolicy.Validate(generation); generation.Id = "gen_" + Guid.NewGuid().ToString("N"); generation.CreatedAt = DateTimeOffset.UtcNow; }
        var append = args.TryGetProperty("append_assertions", out var supplement);
        var refresh = args.TryGetProperty("refresh_setup", out var targetId);
        if (refresh && (append || plans.Count != 0 || generation != null || targetId.ValueKind != JsonValueKind.String ||
            args.TryGetProperty("supplement_batch_id", out _) || args.TryGetProperty("adopt_latest_apis", out _)))
            throw new ArgumentException("更新模板时仅传 plans=[] 和 refresh_setup 指定目标计划。");
        if (append && (plans.Count != 0 || generation != null || args.TryGetProperty("supplement_batch_id", out _) ||
            args.TryGetProperty("adopt_latest_apis", out _)))
            throw new ArgumentException("追加断言时仅传 plans=[] 和 append_assertions，不能同时修改其他内容。");
        if (plans.Count > 50 || plans.Count == 0 && generation is null && !append && !refresh || plans.Any(p => p is null || p.Steps is null || p.Parameters is null || p.Coverage is null || p.DataRows is null || p.Parameters.Any(x => x is null) || p.Coverage.Any(x => x is null) || p.Steps.Any(s => s is null)) || plans.Sum(p => p.Steps.Count) > 500) throw new ArgumentException("每批最多50条有效计划，总计最多500步；无计划时须保存生成范围摘要及来源。");
        // 普通编辑沿用已有快照和复查状态。显式采纳最新接口时，才按当前目录重新建立整份计划的快照。
        var adopt = args.TryGetProperty("adopt_latest_apis", out var a) && a.ValueKind == JsonValueKind.True;
        var preview = args.TryGetProperty("preview_only",out var dryRun) && dryRun.ValueKind==JsonValueKind.True;
        var prepare = args.TryGetProperty("auto_prepare", out var automatic) && automatic.ValueKind == JsonValueKind.True;
        if (prepare && (append || refresh || args.TryGetProperty("supplement_batch_id", out _)))
            throw new ArgumentException("自动准备仅用于普通计划生成或维护，不能与补测、追加断言或模板更新混用。");
        return await store.WriteAsync<object>(state =>
        {
            var project = state.Projects.FirstOrDefault(p => p.Id == projectId) ?? throw new KeyNotFoundException("项目不存在。");
            var workspace = project.Workspace;
            // 在写锁内核对版本，保证读取上下文后发生的变更会被检测到。冲突后需要重新取得上下文。
            if (revision != WorkspaceRevision(workspace, project.SourcePath)) throw new InvalidOperationException("项目或计划已变化，请重新获取上下文再保存。");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var planInputs = args.GetProperty("plans");
            foreach (var (plan, index) in plans.Select((p, index) => (p, index)))
            {
                if (string.IsNullOrWhiteSpace(plan.Id)) plan.Id = "plan_" + Guid.NewGuid().ToString("N");
                if (!ContractJson.IsSafeId(plan.Id) || !ids.Add(plan.Id)) throw new ArgumentException("计划ID非法或重复。");
                TestPilotCompactPolicy.Prepare(plan);
                var existing = workspace.Plans.FirstOrDefault(p => p.Id == plan.Id);
                plan.IdentityConfirmation = existing?.IdentityConfirmation;
                if (planInputs[index].TryGetProperty("useSetupFrom", out var template))
                {
                    if (existing != null || !preview && !args.TryGetProperty("preview_revision", out _))
                        throw new ArgumentException("复用模板仅用于新计划，请先预览并确认。");
                    SetupTemplates.Apply(workspace, plan, template.GetString());
                    if (plans.Sum(p => p.Steps.Count) > 500) throw new ArgumentException("展开模板后总计最多500步。");
                }
                if (!planInputs[index].TryGetProperty("useSetupFrom", out _)) plan.TemplateCopy = existing?.TemplateCopy;
                if (existing != null) PreserveGroups(existing, plan);
                if (plan.Profile == null) plan.Profile = existing?.Profile;
                else if (!preview && !args.TryGetProperty("preview_revision", out _) &&
                    JsonSerializer.Serialize(plan.Profile) != JsonSerializer.Serialize(existing?.Profile))
                    throw new ArgumentException("绑定或切换共享配置前请先预览。");
                if (existing?.SetupTemplate != null && !planInputs[index].TryGetProperty("setupTemplate", out _))
                    plan.SetupTemplate = existing.SetupTemplate;
                if (existing?.Checks.Count > 0 && !planInputs[index].TryGetProperty("checks", out _))
                    throw new ArgumentException("请显式保留或更新测试点映射 checks。");
                if (existing?.Steps.Any(s => s.Resource != null && !plan.Steps.Any(t=>t.Id==s.Id && t.Resource!=null)) == true)
                    throw new ArgumentException("更新计划时须保留测试资源声明及清理策略。");
                if (existing?.DataRows.Count > 0 && (plan.DataRowsVersion != 1 || !planInputs[index].TryGetProperty("dataRows", out _)))
                    throw new ArgumentException("已有数据组须显式提交版本和数据，避免丢失原配置。");
                if (existing?.DataRows.Count > 0 && existing.DataRowsVersion == null &&
                    (!args.TryGetProperty("confirm_conversion", out var confirmed) || confirmed.ValueKind != JsonValueKind.True))
                    throw new ArgumentException("请先预览并确认旧数据转换。");
                if (existing != null)
                    foreach (var parameter in plan.Parameters.Where(p => p.Type == "file" && p.Value is System.Text.Json.Nodes.JsonObject marker && marker["storedFile"]?.GetValue<bool>() == true))
                    {
                        var original = existing.Parameters.FirstOrDefault(p => p.Type == "file" && p.Name == parameter.Name);
                        if (original?.Value?["fileName"]?.ToString() != parameter.Value!["fileName"]?.ToString())
                            throw new ArgumentException("文件引用不匹配，请在页面重新选择。");
                        parameter.Value = original?.Value;
                    }
                if (generation is not null) plan.GenerationId = generation.Id;
                else if (existing is not null && plan.GenerationId is null) { plan.GenerationId = existing.GenerationId; plan.Design ??= existing.Design; }
                // 优先用本轮来源。若是维护原计划，则从同一工作区找到原生成记录，再校验设计引用的来源编号。
                var basis = generation ?? (plan.GenerationId is null ? null : workspace.Generations.FirstOrDefault(g => g.Id == plan.GenerationId) ?? throw new ArgumentException("计划引用的生成记录不存在于当前项目。"));
                TestPilotGenerationPolicy.ValidateDesign(plan, basis);
                plan.Name = plan.Name?.Trim() ?? ""; plan.Description ??= "";
                if (plan.Name.Length is < 1 or > 120 || plan.Description.Length > 4000) throw new ArgumentException("计划名称/说明长度无效。");
                plan.CreatedAt = existing?.CreatedAt ?? DateTimeOffset.UtcNow; plan.UpdatedAt = DateTimeOffset.UtcNow; plan.Source = "ai";
                // 客户端不得自行注入旧/伪造接口快照。
                plan.SchemasSnapshot = JsonSerializer.SerializeToElement(new { });
                foreach (var step in plan.Steps) step.ApiSnapshot = null;
                if (existing is not null && !adopt) { TestPilotPlanSnapshot.Inherit(plan, existing); plan.NeedsReview = existing.NeedsReview; plan.ReviewReasons = existing.ReviewReasons; }
                else { plan.NeedsReview = false; plan.ReviewReasons.Clear(); }
                TestPilotPlanSnapshot.Ensure(plan, workspace);
                var errors = TestPilotRunner.ValidateForStorage(plan, workspace);
                if (plan.Steps.Any(s => s.Assertions.Count == 0)) errors.Add("每个步骤须有明确检查项。");
                if (errors.Count > 0) throw new ArgumentException(plan.Name + "：" + string.Join("；", errors));
                SetupTemplates.Validate(plan);
            }
            if (append) plans.Add(AssertionSupplement.Apply(workspace, supplement));
            List<string>? templateChanges = null;
            if (refresh)
            {
                var original = workspace.Plans.Find(p => p.Id == targetId.GetString()) ?? throw new ArgumentException("目标计划不存在。");
                var target = JsonSerializer.Deserialize<TestPilotPlan>(JsonSerializer.SerializeToUtf8Bytes(original, ContractJson.Options), ContractJson.Options)!;
                templateChanges = SetupTemplates.Refresh(workspace, target);
                SetupTemplates.Validate(target);
                var errors = TestPilotRunner.ValidateForStorage(target, workspace);
                if (errors.Count > 0) throw new ArgumentException(string.Join("，", errors));
                target.UpdatedAt = DateTimeOffset.UtcNow;
                plans.Add(target);
            }
            var inputs = new List<string>();
            if (prepare)
                foreach (var group in plans.GroupBy(p => p.EnvironmentId))
                    TestPilotRunner.PrepareInputs(workspace, workspace.Environments.Single(e => e.Id == group.Key), group.ToList(), inputs);
            if (prepare || append || refresh || preview || args.TryGetProperty("supplement_batch_id",out _) || args.TryGetProperty("preview_revision",out _))
            {
                var proposal = PlanSupplement.Preview(workspace, plans, args, preview, templateChanges, inputs);
                if (preview) return proposal;
            }
            // 已有计划原位更新，新增计划按提交顺序整体置顶。
            var additions = new List<TestPilotPlan>();
            foreach (var plan in plans)
            {
                var index = workspace.Plans.FindIndex(p => p.Id == plan.Id);
                if (index < 0) additions.Add(plan);
                else workspace.Plans[index] = plan;
            }
            workspace.Plans.InsertRange(0, additions);
            if (generation is not null) workspace.Generations.Insert(0, generation);
            return new { projectId, saved = plans.Count, plans = plans.Select(p => p.WithoutFileContents()), generation, revision = WorkspaceRevision(workspace, project.SourcePath) };
        }, ct, projectId: projectId, preview: preview);
    }

    private static void PreserveGroups(TestPilotPlan original, TestPilotPlan updated)
    {
        static void Restore(List<TestPilotAssertion> prior, List<TestPilotAssertion> current)
        {
            foreach (var a in current.Where(a => a.GroupName == null))
            {
                var matches = prior.Where(p => p.Kind == a.Kind && p.Path == a.Path && p.Operator == a.Operator &&
                    p.Expected.GetRawText() == a.Expected.GetRawText()).ToList();
                if (matches.Count == 1) a.GroupName = matches[0].GroupName;
                else if (matches.Any(m => m.GroupName != null)) throw new ArgumentException("请显式保留同名检查的断言分组。");
            }
        }
        foreach (var step in updated.Steps)
            if (original.Steps.Find(s => s.Id == step.Id) is { } old) Restore(old.Assertions, step.Assertions);
        foreach (var row in updated.DataRows)
            if (original.DataRows.Find(r => r.Id == row.Id) is { } old)
                foreach (var (step, checks) in row.Assertions)
                    if (old.Assertions.TryGetValue(step, out var prior)) Restore(prior, checks);
    }
}
