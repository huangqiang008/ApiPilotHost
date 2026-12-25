using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    internal static IEnumerable<InputOrigin> Origins(TestPilotPlan original, TestPilotWorkspace workspace)
    {
        var before = original;
        try { (original, workspace) = ResolveProfile(original, workspace); }
        catch (ArgumentException) { yield break; }
        var profile = workspace.Profiles.Find(p => p.EnvironmentId == original.EnvironmentId && p.Id == original.Profile?.Id && p.Version == original.Profile.Version);
        var environment = workspace.Environments.Find(e => e.Id == original.EnvironmentId);
        if (environment == null) yield break;
        foreach (var row in original.DataRows.Cast<TestPilotDataRow?>().DefaultIfEmpty())
        {
            var plan = row == null ? original : TestPilotDataRows.Materialize(original, row);
            var inherited = InheritedHeaders(plan, environment, workspace.Apis);
            var extracted = new Dictionary<string, (string Id, string Path)>(StringComparer.OrdinalIgnoreCase);
            foreach (var step in plan.Steps)
            {
                var uses = step.Input.SelectMany(pair => FindVariables(pair.Value).Select(name => (Location: pair.Key, Name: name)))
                    .Concat(step.Assertions.SelectMany(a => FindVariables(JsonNode.Parse(a.Expected.GetRawText()))
                        .Concat(FindVariables(JsonValue.Create(a.Path))).Select(name => (Location: "断言", Name: name))))
                    .Concat(FindVariables(step.Transition?.From).Concat(FindVariables(step.Transition?.To))
                        .Select(name => (Location: "状态检查", Name: name)))
                    .Concat(step.Extract.SelectMany(x => FindVariables(JsonValue.Create(x.JsonPath))).Select(name => (Location: "提取路径", Name: name)))
                    .Concat(FindVariables(JsonValue.Create(step.Lookup?.MatchesPath)).Select(name => (Location: "复用查询", Name: name)));
                foreach (var (location, name) in uses.Distinct())
                {
                    var parameter = plan.Parameters.Find(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
                    var overridden = row?.Values.ContainsKey(name) == true;
                    if (extracted.TryGetValue(name, out var from))
                        yield return new(step.Id, row?.Id, location, name, "前序提取", from.Id, from.Path, "等待前序步骤");
                    else if (inherited.ContainsKey(name) && !overridden)
                        yield return new(step.Id, row?.Id, location, name, "环境请求头", null, null, "已配置");
                    else if (parameter != null)
                        yield return new(step.Id, row?.Id, location, name, overridden ? "数据组" :
                            profile != null && original.Profile!.Parameters.ContainsKey(name) && before.Parameters.Find(p => p.Name == name)?.Value == null
                                ? SharedSource(profile, original.Profile.Parameters[name]) :
                            parameter.Type == "file" ? "公共文件" : "计划参数", null, null, parameter.Value == null ? "待补" : "已配置");
                    else if (environment.Variables.ContainsKey(name))
                        yield return new(step.Id, row?.Id, location, name, "环境变量", null, null, "已配置");
                    else yield return new(step.Id, row?.Id, location, name, "未知", null, null,
                        plan.Steps.Any(s => s.Extract.Any(x => x.Name == name)) ? "提取顺序错误" : "未声明");
                }
                foreach (var header in environment.Headers.Keys.Where(h => !IsCredentialHeader(environment, h)))
                {
                    var local = step.Input["headers"] is JsonObject headers && headers.Any(p => p.Key.Equals(header, StringComparison.OrdinalIgnoreCase));
                    yield return new(step.Id, row?.Id, "请求头", header, local ? "步骤覆盖" :
                        profile?.Headers.Keys.Contains(header, StringComparer.OrdinalIgnoreCase) == true ? $"共享配置 {profile.Name} v{profile.Version}" : "环境", null, null, "已配置");
                }
                var role = step.AuthRole;
                var exempt = Exempt(environment, step) || TestPilotRoleCredentials.IsAnonymous(role);
                var login = environment.Authentication?.Login?.Account(role) != null;
                var known = string.IsNullOrEmpty(role) || TestPilotRoleCredentials.Find(environment, role) is { } credential &&
                    TestPilotRoleCredentials.Configured(environment, credential);
                yield return new(step.Id, row?.Id, "认证", string.IsNullOrEmpty(role) ? "默认" : role,
                    exempt ? "免认证" : login ? "自动登录" : string.IsNullOrEmpty(role) ? "环境" : "角色凭据",
                    null, null, exempt ? "跳过" : known || login ? "已配置" : "待补");
                if (environment.Signing is { } signing &&
                    (step.ApiSnapshot ?? workspace.Apis.Find(a => a.Id == step.ApiId)) is { } api &&
                    SigningScripts.Applies(signing, api.Path, role))
                    yield return new(step.Id, row?.Id, "请求头", "签名", "环境签名", null, null, "发送时计算");
                foreach (var x in step.Extract) extracted[x.Name] = (step.Id, x.JsonPath);
            }
        }
    }

    private static string SharedSource(SharedProfile profile, string key)
    {
        var origin = $"共享配置 {profile.Name} v{profile.Version} · {key}";
        return profile.Variables[key] is JsonObject reference ? $"{origin} ← 环境变量 {reference["environment"]}" : origin;
    }

    private static void AddEvidence(Preflight snapshot, TestPilotRun run, string[] secrets)
    {
        var plan = snapshot.Plan;
        var origins = Origins(plan, snapshot.Workspace).ToLookup(x => (x.RowId, x.StepId));
        var points = snapshot.Workspace.Generations.Find(g => g.Id == plan.GenerationId)?.Points ?? [];
        var steps = run.Steps.ToLookup(s => (s.DataRowId, s.StepId));
        foreach (var group in snapshot.Groups)
        foreach (var step in group.Plan.Steps)
        {
            var row = group.Row?.Id;
            var result = steps[(row, step.Id)].FirstOrDefault();
            var checklist = step.Assertions.Select((a, i) =>
            {
                var ids = plan.Checks.Where(c => c.StepId == step.Id && (c.RowId == null || c.RowId == row) && c.AssertionIndex == i)
                    .Select(c => c.PointId).Distinct().ToArray();
                var title = result?.Assertions.FirstOrDefault(test => test.AssertionIndex == i)?.GroupName ?? a.GroupName;
                return new CheckSnapshot(i, title == null ? null : Mask(title, secrets), ids,
                    points.Where(p => ids.Contains(p.Id)).SelectMany(p => p.SourceIds).Distinct().ToArray());
            }).ToList();
            if (result == null)
            {
                (run.Unexecuted ??= []).Add(new(row, step.Id, checklist));
                continue;
            }
            result.Checklist = checklist;
            foreach (var check in result.Assertions)
                if (check.GroupName != null) check.GroupName = Mask(check.GroupName, secrets);
            result.Origins = origins[(row, step.Id)].Select(o => o.SourceStep == null ? o : o with
            {
                State = result.RequestSent ? "已引用" : steps[(row, o.SourceStep)].Any(s => s.Passed) ? "上游已完成" : "未取得"
            }).ToList();
        }
    }
}
