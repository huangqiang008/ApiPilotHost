using System.Security.Cryptography;
using System.Text.Json;

namespace TestPilot.Api.Services.Preparations;

internal sealed partial class PreparationService
{
    public async Task<object> ReuseAsync(string projectId, CancellationToken ct)
    {
        var w = await store.ReadPlanningAsync(ct, projectId);
        return new
        {
            w.ProjectId, profiles = w.Profiles.OrderByDescending(p => p.Version),
            plans = w.Plans.Select(p => new
            {
                p.Id, p.Name, p.EnvironmentId, p.Category, p.Profile,
                parameters = p.Parameters.Where(x => x.Type != "file").Select(x => x.Name),
                source = p.TemplateCopy?.SourceId, version = p.TemplateCopy?.Version, state = SetupTemplates.State(w, p),
                order = p.Steps.Select(s => new { s.Id, s.Name, s.AuthRole, s.AlwaysRun, policy = s.Resource?.Policy,
                    stage = p.TemplateCopy?.Setup.Contains(s.Id) == true ? "准备" : s.AlwaysRun ? "收尾" : "业务" })
            })
        };
    }

    public async Task<ReusePreview> UpdateReuseAsync(ReuseRequest request, CancellationToken ct)
    {
        try
        {
            if (request.PreviewRevision == null)
                return Change(await store.ReadPlanningAsync(ct, request.ProjectId), request);
            return await store.WriteWorkspaceAsync(request.ProjectId, w => Change(w, request), ct);
        }
        catch (ArgumentException ex) { throw new BusinessException(FailureKind.Invalid, ex.Message); }
        catch (KeyNotFoundException ex) { throw new BusinessException(FailureKind.Missing, ex.Message); }
    }

    private static ReusePreview Change(TestPilotWorkspace w, ReuseRequest r)
    {
        var environment = w.Environments.Find(e => e.Id == r.EnvironmentId)
            ?? throw new ArgumentException("请选择当前项目已保存的环境。");
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            request = r with { PreviewRevision = null }, w.ProjectId, w.Environments, w.Plans,
            profiles = w.Profiles.OrderBy(p => p.Id).ThenBy(p => p.Version), w.Apis, w.Schemas
        }, ContractJson.Options)));
        if (r.PreviewRevision != null && r.PreviewRevision != revision)
            throw new BusinessException(FailureKind.Conflict, "配置、环境、接口或计划已变化，请重新预览。");
        var changes = new List<string>();
        var versions = w.Profiles.Where(p => p.EnvironmentId == environment.Id && p.Id == r.Id).ToList();
        if (r.Action is "prepare" or "confirmAccounts")
        {
            if (r.PlanIds is not { Length: > 0 }) throw new ArgumentException("请选择计划。");
            var plans = w.Plans.Where(p => p.EnvironmentId == environment.Id && r.PlanIds.Contains(p.Id)).ToList();
            if (plans.Count == 0 || plans.Count != r.PlanIds.Length)
                throw new ArgumentException("请选择同一环境下的计划。");
            if (r.Action == "prepare")
                TestPilotRunner.PrepareInputs(w, environment, plans, changes);
            else foreach (var plan in plans)
            {
                var (bound, context) = TestPilotRunner.ResolveProfile(plan, w);
                var issue = TestPilotRunner.PendingIssues(bound, context).FirstOrDefault(e => e.StartsWith("账号待核对："));
                if (issue == null) throw new ArgumentException("账号配置或计划已变化，请刷新。");
                changes.Add($"「{plan.Name}」{issue}");
                plan.IdentityConfirmation = RevisionHash.Identity(context, context.Environments.First(e => e.Id == environment.Id), bound);
                plan.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }
        else if (r.Action == "publish" && r.Draft is { } draft)
        {
            var old = versions.MaxBy(p => p.Version);
            if (r.Id != null && old == null || (old?.Version ?? 0) != r.Version)
                throw new ArgumentException("配置来源无效或版本已更新，请刷新。");
            var profile = new SharedProfile(old?.Id ?? Guid.NewGuid().ToString("N"), environment.Id, r.Version + 1,
                (draft.Name ?? "").Trim(), draft.Variables, draft.Headers, draft.DefaultRole?.Trim(), DateTimeOffset.UtcNow);
            TestPilotRunner.CheckProfile(profile, environment);
            changes.Add($"发布 {profile.Name} v{profile.Version}，已有计划继续使用原版本。");
            DescribeProfile(old, profile, changes);
            foreach (var p in w.Plans.Where(p => p.Profile?.Id == profile.Id))
                changes.Add($"继续绑定 {p.Name} v{p.Profile!.Version}");
            w.Profiles.Add(profile);
        }
        else
        {
            if (r.PlanIds is not { Length: > 0 } || r.PlanIds.Distinct().Count() != r.PlanIds.Length)
                throw new ArgumentException("请明确选择计划且不要重复。");
            var conflicts = new List<string>();
            foreach (var id in r.PlanIds)
            {
                var plan = w.Plans.Find(p => p.Id == id && p.EnvironmentId == environment.Id);
                if (plan == null)
                {
                    conflicts.Add($"「{id}」目标计划不属于当前环境。");
                    continue;
                }
                try { ChangePlan(plan); }
                catch (ArgumentException ex) { conflicts.Add($"「{plan.Name}」({id}) {ex.Message}"); }
            }
            // 写事务仅在整个回调成功后保存，任一冲突都丢弃本批工作副本。
            if (conflicts.Count != 0)
                throw new ArgumentException($"共 {conflicts.Count} 条计划冲突，未保存任何修改。\n" + string.Join("\n", conflicts));

            void ChangePlan(TestPilotPlan plan)
            {
                changes.Add($"「{plan.Name}」");
                var before = TestPilotRunner.Origins(plan, w).ToList();
                switch (r.Action)
                {
                    case "bind":
                    case "upgrade":
                        var version = versions.Find(p => p.Version == r.Version) ?? throw new ArgumentException("共享配置版本不存在。");
                        if (r.Action == "upgrade")
                        {
                            if (plan.Profile is not { } previous || previous.Id != version.Id ||
                                previous.ProjectId != w.ProjectId || previous.EnvironmentId != environment.Id ||
                                previous.Version >= version.Version || versions.Find(p => p.Version == previous.Version) is not { } prior)
                                throw new ArgumentException("原绑定与目标版本不匹配，请刷新后重新选择。");
                            plan.Profile = previous with { Version = version.Version };
                            changes.Add($"升级 {version.Name} v{previous.Version} → v{version.Version}，保留参数映射和角色选择");
                            DescribeProfile(prior, version, changes);
                        }
                        else
                        {
                            plan.Profile = new(w.ProjectId, environment.Id, version.Id, version.Version, r.Parameters ?? [], r.UseRole);
                            changes.Add($"绑定 {version.Name} v{version.Version}");
                        }
                        foreach (var (parameter, variable) in plan.Profile.Parameters)
                            changes.Add($"参数 {parameter} ← {variable}，已有计划值和数据组覆盖保持优先");
                        foreach (var header in version.Headers.Keys) changes.Add($"普通头 {header}");
                        if (plan.Profile.UseRole) changes.Add($"采用默认角色 {version.DefaultRole}");
                        break;
                    case "detach":
                        plan.Profile = null;
                        changes.Add("解除共享配置，恢复环境默认值");
                        break;
                    case "refresh":
                        changes.AddRange(SetupTemplates.Refresh(w, plan));
                        SetupTemplates.Validate(plan);
                        break;
                    default: throw new ArgumentException("不支持此操作。");
                }
                var errors = TestPilotRunner.ValidateForStorage(plan, w);
                if (errors.Count > 0) throw new ArgumentException(string.Join("，", errors));
                var after = TestPilotRunner.Origins(plan, w).ToList();
                foreach (var o in before.Except(after))
                    changes.Add($"原 {o.RowId} {o.StepId} · {o.Location} {o.Name} ← {o.Source}");
                foreach (var o in after.Except(before))
                    changes.Add($"{o.RowId} {o.StepId} · {o.Location} {o.Name} ← {o.Source} · {o.State}");
                foreach (var error in TestPilotRunner.ValidateForExecution(plan, w)) changes.Add("未就绪 · " + error);
                plan.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }
        return new(revision, changes, r.PreviewRevision != null);
    }

    private static void DescribeProfile(SharedProfile? old, SharedProfile profile, List<string> changes)
    {
        static string Delta(bool before, bool after) => !before ? "新增" : after ? "修改" : "删除";
        changes.Add($"配置默认角色 {old?.DefaultRole ?? "无"} → {profile.DefaultRole ?? "无"}");
        foreach (var key in profile.Variables.Select(v => v.Key).Union(old?.Variables.Select(v => v.Key) ?? []))
            if (!System.Text.Json.Nodes.JsonNode.DeepEquals(old?.Variables[key], profile.Variables[key]))
                changes.Add($"变量 {key} · {Delta(old?.Variables.ContainsKey(key) == true, profile.Variables.ContainsKey(key))}");
        foreach (var key in profile.Headers.Keys.Union(old?.Headers.Keys.AsEnumerable() ?? []))
            if (old?.Headers.GetValueOrDefault(key) != profile.Headers.GetValueOrDefault(key))
                changes.Add($"请求头 {key} · {Delta(old?.Headers.ContainsKey(key) == true, profile.Headers.ContainsKey(key))}");
    }
}
