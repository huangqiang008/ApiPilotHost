using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    private static string WorkspaceRevision(ApiVerifyWorkspace workspace) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { workspace.Apis, workspace.Schemas, workspace.Environments, workspace.Plans, workspace.Generations }, JsonOptions)));

    private static object CompactPlanSchema()
    {
        var schema = JsonSerializer.SerializeToNode(PlanSchema(), JsonOptions)!.AsObject();
        var properties = schema["properties"]!.AsObject();
        properties.Remove("dataRows"); properties.Remove("coverage");
        properties["generationId"] = JsonSerializer.SerializeToNode(new { type = "string" });
        properties["design"] = ApiVerifyGenerationPolicy.DesignSchema();
        var step = properties["steps"]!["items"]!["properties"]!.AsObject();
        step.Remove("scenario"); step.Remove("instructions");
        step["kind"] = JsonSerializer.SerializeToNode(new { type = "string", @enum = new[] { "api", "download" } });
        return schema;
    }

    private static IReadOnlyList<object> CompactTools()
    {
        object Text() => new { type = "string" };
        object Choice(params string[] values) => new { type = "string", @enum = values };
        object Schema(object properties, params string[] required) => new { type = "object", properties, required, additionalProperties = false };
        object T(string name, string description, object properties, params string[] required) => Tool(name, description, Schema(properties, required), required);
        return new[] {
            T("apiverify_scan_apis", "扫描接口。action=preview返回变更和previewId，不写入；确认后action=apply提交preview_id。source_path省略用当前绑定，不调用业务接口。", new { action = Choice("preview", "apply"), source_path = Text(), preview_id = Text() }, "action"),
            T("apiverify_get_apis", "搜索接口，指定api_id读完整详情。分页返回total/offset/limit；查询不发送业务请求。", new { api_id = Text(), keyword = Text(), group = Text(), offset = new { type = "integer", minimum = 0 }, limit = new { type = "integer", minimum = 1, maximum = 200 } }),
            T("apiverify_complete_descriptions", "使用当前智能体补说明。action=context先从绑定源码更新已有接口的响应结构并展开data，sourceSchema报告更新/未确定/失败；无api_id返回全项目任务清单，有api_id返回缺失字段/源码/revision。智能体分析后action=save提交project_id/api_id/revision/items。保留已有说明，不执行业务接口。先读后存、逐个完成，added才算说明保存数。", new { action = Choice("context", "save"), project_id = Text(), api_id = Text(), revision = Text(), items = new { type = "array", maxItems = 200, items = new { type = "object", properties = new { id = Text(), description = new { type = "string", maxLength = 500 }, evidence = new { type = "string", minLength = 8 } }, required = new[] { "id", "description", "evidence" }, additionalProperties = false } } }, "action"),
            T("apiverify_get_plan_context", "仅生成/维护HTTP接口集成测试计划，不生成单元测试，先筛选集成范围。generation_mode=auto/selfTest/testCases。没有测例时用目标、需求和源码做开发自测；有测例时保留用例预期及来源。reference_material传智能体阅读的需求/设计摘录，changes传变更范围。指定generation_id读取生成摘要和缺口。返回projectId/revision，无独立AI调用，不执行。", new { plan_id = Text(), generation_id = Text(), generation_mode = Choice("auto", "selfTest", "testCases"), reference_material = Text(), changes = Text(), keyword = Text(), environment_id = Text(), goal = Text(), include_source = new { type = "boolean" }, api_ids = new { type = "array", items = Text() }, test_cases = Text(), test_case_files = new { type = "array", items = Text() } }),
            T("apiverify_save_plans", "原子保存接口集成测试计划，不应提交单元测试。新一轮生成提交generation范围/来源/缺口及每条plan.design；仅有缺口或全部输入不属于集成范围时允许plans=[]，后者在generation.summary说明排除理由、不编造缺口。已有计划更新保留id和generationId。project_id/revision来自上下文。拒绝数据驱动/人工/多场景/脚本，不执行请求。", new { project_id = Text(), revision = Text(), adopt_latest_apis = new { type = "boolean" }, generation = ApiVerifyGenerationPolicy.GenerationSchema(), plans = new { type = "array", minItems = 0, maxItems = 50, items = CompactPlanSchema() } }, "project_id", "revision", "plans"),
            T("apiverify_validate_plan", "检查已保存计划的参数、文件、接口、变量和断言，汇总就绪错误。不发送业务请求。", new { plan_id = Text() }, "plan_id"),
            T("apiverify_execute_plan", "仅用户明确要求时启动后台执行已保存计划，开始前自动检查。返回executionId，通过apiverify_execution查询或停止；远端副作用不会回滚。", new { plan_id = Text() }, "plan_id"),
            T("apiverify_execution", "action=get按execution_id查询进度及最终报告，或按run_id读取历史报告；action=stop须execution_id，停止后续请求。只看结果不会触发执行。", new { action = Choice("get", "stop"), execution_id = Text(), run_id = Text() }, "action")
        };
    }

    private async Task<object?> CompactToolAsync(string name, JsonElement args, CancellationToken ct)
    {
        switch (name)
        {
            case "apiverify_scan_apis":
                var scans = HttpContext.RequestServices.GetRequiredService<ApiVerifyScans>();
                if (RequiredString(args, "action") == "apply") return await scans.ApplyAsync(RequiredString(args, "preview_id"), ct);
                if (RequiredString(args, "action") != "preview") throw new ArgumentException("action须为preview/apply。");
                var source = args.TryGetProperty("source_path", out var path) ? path.GetString() : await store.ReadAsync(s => s.Projects.First(p => p.Id == s.ActiveProjectId).SourcePath, ct);
                if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("请提供source_path或在设置中绑定项目源码。");
                return await scans.PrepareAsync(source, ct);
            case "apiverify_get_apis":
                if (args.TryGetProperty("api_id", out var apiId)) return await GetApiDetailAsync(apiId.GetString()!, ct) ?? throw new KeyNotFoundException("接口不存在。");
                var keyword = args.TryGetProperty("keyword", out var kw) ? kw.GetString() : null;
                var group = args.TryGetProperty("group", out var g) ? g.GetString() : null;
                var offset = args.TryGetProperty("offset", out var o) ? o.GetInt32() : 0;
                var limit = args.TryGetProperty("limit", out var l) ? l.GetInt32() : 100;
                if (offset < 0 || limit is < 1 or > 200) throw new ArgumentException("offset>=0，limit为1–200。");
                return await store.ReadAsync(s =>
                {
                    var apis = s.Workspace.Apis.Where(a => (string.IsNullOrWhiteSpace(group) || a.Group.Contains(group, StringComparison.OrdinalIgnoreCase)) && (string.IsNullOrWhiteSpace(keyword) || (a.Name + a.Path + a.Description + a.Notes).Contains(keyword, StringComparison.OrdinalIgnoreCase))).ToList();
                    return new { total = apis.Count, offset, limit, apis = apis.Skip(offset).Take(limit).Select(a => new { a.Id, a.Name, a.Method, a.Path, a.Group, a.Description }) };
                }, ct);
            case "apiverify_complete_descriptions":
                var action = RequiredString(args, "action");
                if (action == "save") return await descriptions.SaveAsync(RequiredString(args, "project_id"), RequiredString(args, "api_id"), RequiredString(args, "revision"), JsonNode.Parse(args.GetProperty("items").GetRawText())!.AsArray(), ct);
                if (action != "context") throw new ArgumentException("action须为context/save。");
                if (args.TryGetProperty("api_id", out var descId)) return await descriptions.GetContextAsync(descId.GetString()!, ct, args.TryGetProperty("project_id", out var pid) ? pid.GetString() : null);
                return await descriptions.PrepareAsync(null, ct);
            case "apiverify_get_plan_context": return await CompactContextAsync(args, ct);
            case "apiverify_save_plans": return await CompactSaveAsync(args, ct);
            case "apiverify_validate_plan": return await ValidatePlanToolAsync(RequiredString(args, "plan_id"), ct);
            case "apiverify_execute_plan":
                var execution = await HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>().StartAsync(new() { TargetId = RequiredString(args, "plan_id") }, ct);
                return new { executionId = execution.Id, execution.Status, execution.Name };
            case "apiverify_execution":
                var executionAction = RequiredString(args, "action");
                var service = HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>();
                if (executionAction == "stop") return new { stopped = await service.StopAsync(RequiredString(args, "execution_id"), ct) };
                if (executionAction != "get") throw new ArgumentException("action须为get/stop。");
                if (args.TryGetProperty("execution_id", out var eid)) return await service.GetAsync(eid.GetString()!, ct) ?? throw new KeyNotFoundException("任务不存在。");
                return await GetRunToolAsync(RequiredString(args, "run_id"), ct);
            default: throw new ArgumentException("当前版本不支持此MCP工具，请刷新工具列表；当前仅提供8个工具。");
        }
    }

    private async Task<object> CompactContextAsync(JsonElement args, CancellationToken ct)
    {
        var project = await store.ReadAsync(s => s.Projects.First(p => p.Id == s.ActiveProjectId), ct);
        var w = project.Workspace;
        var id = args.TryGetProperty("plan_id", out var p) ? p.GetString() : null;
        var plan = id is null ? null : w.Plans.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("计划不存在。");
        var keyword = args.TryGetProperty("keyword", out var k) ? k.GetString() : null;
        var envId = args.TryGetProperty("environment_id", out var e) ? e.GetString() : plan?.EnvironmentId;
        var generationId = args.TryGetProperty("generation_id", out var gid) ? gid.GetString() : plan?.GenerationId;
        var generation = generationId is null ? null : w.Generations.FirstOrDefault(g => g.Id == generationId) ?? throw new KeyNotFoundException("生成记录不存在。");
        var hasCases = args.TryGetProperty("test_cases", out var tc) && !string.IsNullOrWhiteSpace(tc.GetString()) || args.TryGetProperty("test_case_files", out var tcf) && tcf.GetArrayLength() > 0;
        var mode = ApiVerifyGenerationPolicy.ResolveMode(args.TryGetProperty("generation_mode", out var gm) ? gm.GetString() : null, hasCases);
        if (!hasCases && !args.TryGetProperty("generation_mode", out _) && generation is not null) mode = generation.Mode;
        var references = args.TryGetProperty("reference_material", out var rm) ? rm.GetString() ?? "" : "";
        var changes = args.TryGetProperty("changes", out var ch) ? ch.GetString() ?? "" : "";
        if (references.Length > 100_000 || changes.Length > 30_000) throw new ArgumentException("需求/设计摘录最多100000字，变更范围最多30000字，请缩小范围。");
        var wantsSource = args.TryGetProperty("include_source", out var inc) && inc.ValueKind == JsonValueKind.True || args.TryGetProperty("goal", out _) || hasCases || args.TryGetProperty("generation_mode", out _) || references.Length > 0 || changes.Length > 0;
        ApiVerifyPlanContext.Context? context = null;
        var apiIds = args.TryGetProperty("api_ids", out var selected) ? selected.Deserialize<List<string>>(JsonOptions) ?? throw new ArgumentException("api_ids不能为空") : plan?.Steps.Where(s => s.Kind != "manual").Select(s => s.ApiId).Distinct().ToList();
        var apis = apiIds is null || apiIds.Count == 0 ? w.Apis : w.Apis.Where(a => apiIds.Contains(a.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        if (wantsSource)
        {
            if (apiIds?.Any(id => !w.Apis.Any(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) == true) throw new ArgumentException("所选接口已移除。先按plan_id读取原计划，再用api_ids指定现有接口获取源码上下文。");
            if (apis.Count is < 1 or > 250) throw new ArgumentException("请选择1–250个接口。");
            if (!w.Environments.Any(x => x.Id == envId)) throw new ArgumentException("请提供有效environment_id。");
            if (System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(new { apis, w.Schemas }, JsonOptions)) > 128_000) throw new ArgumentException("接口定义过大，请用api_ids缩小范围。");
            context = ApiVerifyPlanContext.Read(new() { EnvironmentId = envId!, Goal = args.TryGetProperty("goal", out var goal) ? goal.GetString() ?? "" : "", TestCases = args.TryGetProperty("test_cases", out var cases) ? cases.GetString() ?? "" : "", TestCaseFiles = args.TryGetProperty("test_case_files", out var files) ? files.Deserialize<List<string>>() ?? new() : new(), PreferSourceCode = true }, project.SourcePath, apis, w.Schemas, includeSourceWithCases: true);
        }
        return new
        {
            mode = "client_ai",
            completed = false,
            projectId = project.Id,
            revision = WorkspaceRevision(w),
            environmentId = envId,
            generationMode = mode,
            referenceMaterial = references,
            changes,
            goal = args.TryGetProperty("goal", out var userGoal) ? userGoal.GetString() : null,
            generation,
            generations = w.Generations.Select(g => new { g.Id, g.Mode, g.Goal, g.Summary, gaps = g.Gaps.Count, g.CreatedAt }),
            plans = w.Plans.Where(x => string.IsNullOrWhiteSpace(keyword) || (x.Name + x.Description).Contains(keyword, StringComparison.OrdinalIgnoreCase)).Select(x => new { x.Id, x.Name, x.Category, steps = x.Steps.Count, x.UpdatedAt }),
            plan,
            environments = w.Environments.Select(x => new { x.Id, x.Name, x.BaseUrl, variableNames = x.Variables.Keys, headerNames = x.Headers.Keys }),
            definitions = wantsSource || plan is not null ? new { apis, w.Schemas } : null,
            context,
            instruction = ApiVerifyCompactPolicy.Instructions
        };
    }

    private async Task<object> CompactSaveAsync(JsonElement args, CancellationToken ct)
    {
        var projectId = RequiredString(args, "project_id"); var revision = RequiredString(args, "revision");
        var plans = args.GetProperty("plans").Deserialize<List<ApiVerifyPlan>>(JsonOptions) ?? throw new ArgumentException("plans不能为null。");
        var generation = args.TryGetProperty("generation", out var gen) ? gen.Deserialize<ApiVerifyGeneration>(JsonOptions) ?? throw new ArgumentException("generation不能为null。") : null;
        if (generation is not null) { ApiVerifyGenerationPolicy.Validate(generation); generation.Id = "gen_" + Guid.NewGuid().ToString("N"); generation.CreatedAt = DateTimeOffset.UtcNow; }
        if (plans.Count > 50 || plans.Count == 0 && generation is null || plans.Any(p => p is null || p.Steps is null || p.Parameters is null || p.Coverage is null || p.DataRows is null || p.Parameters.Any(x => x is null) || p.Coverage.Any(x => x is null) || p.Steps.Any(s => s is null)) || plans.Sum(p => p.Steps.Count) > 500) throw new ArgumentException("每批最多50条有效计划，总计最多500步；无计划时须保存生成范围摘要及来源。");
        var adopt = args.TryGetProperty("adopt_latest_apis", out var a) && a.ValueKind == JsonValueKind.True;
        return await store.WriteAsync(state =>
        {
            var workspace = state.Projects.FirstOrDefault(p => p.Id == projectId)?.Workspace ?? throw new KeyNotFoundException("项目不存在。");
            if (revision != WorkspaceRevision(workspace)) throw new InvalidOperationException("项目或计划已变化，请重新获取上下文再保存。");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var plan in plans)
            {
                if (string.IsNullOrWhiteSpace(plan.Id)) plan.Id = "plan_" + Guid.NewGuid().ToString("N");
                if (!SafeIdPattern(plan.Id) || !ids.Add(plan.Id)) throw new ArgumentException("计划ID非法或重复。");
                ApiVerifyCompactPolicy.Prepare(plan);
                var existing = workspace.Plans.FirstOrDefault(p => p.Id == plan.Id);
                if (generation is not null) plan.GenerationId = generation.Id;
                else if (existing is not null && plan.GenerationId is null) { plan.GenerationId = existing.GenerationId; plan.Design ??= existing.Design; }
                var basis = generation ?? (plan.GenerationId is null ? null : workspace.Generations.FirstOrDefault(g => g.Id == plan.GenerationId) ?? throw new ArgumentException("计划引用的生成记录不存在于当前项目。"));
                ApiVerifyGenerationPolicy.ValidateDesign(plan, basis);
                plan.Name = plan.Name?.Trim() ?? ""; plan.Description ??= "";
                if (plan.Name.Length is < 1 or > 120 || plan.Description.Length > 4000) throw new ArgumentException("计划名称/说明长度无效。");
                plan.CreatedAt = existing?.CreatedAt ?? DateTimeOffset.UtcNow; plan.UpdatedAt = DateTimeOffset.UtcNow; plan.Source = "ai";
                // 客户端不得自行注入旧/伪造接口快照。
                plan.SchemasSnapshot = JsonSerializer.SerializeToElement(new { });
                foreach (var step in plan.Steps) step.ApiSnapshot = null;
                if (existing is not null && !adopt) { ApiVerifyPlanSnapshot.Inherit(plan, existing); plan.NeedsReview = existing.NeedsReview; plan.ReviewReasons = existing.ReviewReasons; }
                else { plan.NeedsReview = false; plan.ReviewReasons.Clear(); }
                var errors = ApiVerifyRunner.ValidateForStorage(plan, workspace);
                if (plan.Steps.Any(s => s.Assertions.Count == 0)) errors.Add("每个步骤须有明确检查项。");
                if (errors.Count > 0) throw new ArgumentException(plan.Name + "：" + string.Join("；", errors));
                ApiVerifyPlanSnapshot.Ensure(plan, workspace);
            }
            foreach (var plan in plans) { var index = workspace.Plans.FindIndex(p => p.Id == plan.Id); if (index < 0) workspace.Plans.Insert(0, plan); else workspace.Plans[index] = plan; }
            if (generation is not null) workspace.Generations.Insert(0, generation);
            return new { projectId, saved = plans.Count, plans, generation, revision = WorkspaceRevision(workspace) };
        }, ct);
    }
}
