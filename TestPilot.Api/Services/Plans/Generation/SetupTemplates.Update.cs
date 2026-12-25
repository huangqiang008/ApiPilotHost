using System.Security.Cryptography;
using System.Text.Json;

namespace TestPilot.Api.Services.Plans.Generation;

internal static partial class SetupTemplates
{
    private static string Hash<T>(T value) => Convert.ToHexString(
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, ContractJson.Options)));

    private static string Fingerprint(TestPilotStep step)
    {
        var copy = step.WithAssertions();
        copy.ApiSnapshot = null;
        return Hash(copy);
    }

    private static TemplateCopy Describe(TestPilotPlan source)
    {
        var (setup, cleanup) = Parts(source);
        var steps = setup.Concat(cleanup).ToList();
        var fingerprints = steps.ToDictionary(s => s.Id, Fingerprint);
        var expressions = JsonSerializer.Serialize(steps.Select(s => new { s.Input, s.Assertions, s.Poll, s.Lookup, s.Extract }));
        var parameters = source.Parameters.Where(p => expressions.Contains("{{" + p.Name + "}}", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(p => p.Name, p => Hash(p.WithValue(null)));
        var before = setup.Select(s => s.Id).ToArray();
        var after = cleanup.Select(s => s.Id).ToArray();
        return new(source.Id, Hash(new { before, after, fingerprints, parameters }), before, after, fingerprints, parameters);
    }

    internal static string State(TestPilotWorkspace w, TestPilotPlan target)
    {
        if (target.TemplateCopy is not { } copy) return "独立计划";
        var source = w.Plans.Find(p => p.Id == copy.SourceId);
        if (source?.SetupTemplate == null) return "来源已移除，沿用副本";
        if (!Unchanged(target, copy)) return "副本已修改，需人工合并";
        return Describe(source).Version == copy.Version ? "已同步" : "有可用更新";
    }

    private static bool Unchanged(TestPilotPlan target, TemplateCopy copy) =>
        (copy.TargetParameters == null || copy.TargetParameters.All(pair =>
            target.Parameters.Find(p => p.Name == pair.Key) is { } p && Hash(p.WithValue(null)) == pair.Value)) &&
        target.Steps.Take(copy.Setup.Length).Select(s => s.Id).SequenceEqual(copy.Setup) &&
        target.Steps.TakeLast(copy.Cleanup.Length).Select(s => s.Id).SequenceEqual(copy.Cleanup) &&
        copy.Fingerprints.All(pair => target.Steps.Find(s => s.Id == pair.Key) is { } step && Fingerprint(step) == pair.Value);

    // 只接受已记录的副本。来源改动与目标本地改动分开核对，保留业务段和全部目标输入。
    internal static List<string> Refresh(TestPilotWorkspace workspace, TestPilotPlan target)
    {
        var baseline = target.TemplateCopy ?? throw new ArgumentException("此计划没有模板来源，不能按同名步骤推断。");
        if (!Unchanged(target, baseline)) throw new ArgumentException("副本已修改，需人工合并。");
        var source = workspace.Plans.Find(p => p.Id == baseline.SourceId) ?? throw new ArgumentException("模板来源已移除，原副本可继续运行。");
        var latest = Describe(source);
        if (latest.Version == baseline.Version) throw new ArgumentException("模板未发生变化。");
        var prior = target.Steps.Where(s => baseline.Fingerprints.ContainsKey(s.Id)).ToDictionary(s => s.Id);
        var next = source.Steps.Where(s => latest.Fingerprints.ContainsKey(s.Id)).ToDictionary(s => s.Id);
        var changes = new List<string>();
        foreach (var id in prior.Keys.Union(next.Keys))
        {
            var old = prior.GetValueOrDefault(id);
            var step = next.GetValueOrDefault(id);
            if (old == null || step == null)
            {
                changes.Add($"{(old == null ? "新增" : "移除")}步骤 {id} · {(step ?? old)!.ApiId}");
                if (old?.Extract.Count > 0 || target.Checks.Any(c => c.StepId == id))
                    throw new ArgumentException($"步骤 {id} 仍有提取变量或测试点映射，需人工合并。");
            }
            else
            {
                if (Hash(old.Extract) != Hash(step.Extract)) throw new ArgumentException($"步骤 {id} 提取变量变化，需人工合并。");
                if (old.AuthRole != step.AuthRole) changes.Add($"{id} 身份 {old.AuthRole} → {step.AuthRole}");
                if (baseline.Fingerprints[id] != latest.Fingerprints[id]) changes.Add($"更新步骤 {id} · {old.ApiId} → {step.ApiId}");
                foreach (var check in target.Checks.Where(c => c.StepId == id))
                    if (Hash(old.Assertions.ElementAtOrDefault(check.AssertionIndex)) != Hash(step.Assertions.ElementAtOrDefault(check.AssertionIndex))
                        || old.Assertions.Count != step.Assertions.Count)
                        throw new ArgumentException($"步骤 {id} 的原测试点证据可能失效，请重新核对。");
            }
            if (old?.Resource?.Policy == "keep" && step?.Resource?.Policy != "keep")
                throw new ArgumentException($"步骤 {id} 原要求保留数据，禁止通过模板更新扩展清理。");
            if (Hash(old?.Resource) != Hash(step?.Resource))
                changes.Add($"{id} 资源策略 {old?.Resource?.Policy ?? "无"} → {step?.Resource?.Policy ?? "无"}，清理 {step?.Resource?.CleanupStepId ?? "无"}");
        }
        foreach (var name in baseline.Parameters.Keys.Union(latest.Parameters.Keys))
        {
            var old = baseline.Parameters.GetValueOrDefault(name);
            if (old == latest.Parameters.GetValueOrDefault(name)) continue;
            changes.Add($"参数声明变化 {name}，保留目标输入");
            if (old == null || !latest.Parameters.ContainsKey(name)) continue;
            int index = target.Parameters.FindIndex(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var definition = source.Parameters.Single(p => p.Name == name);
            if (index < 0 || Hash(target.Parameters[index].WithValue(null)) != old || target.Parameters[index].Type != definition.Type)
                throw new ArgumentException($"模板参数 {name} 与目标声明冲突，需人工合并。");
            target.Parameters[index] = definition.WithValue(target.Parameters[index].Value);
        }
        target.Steps = target.Steps.Where(s => !prior.ContainsKey(s.Id)).ToList();
        if (target.Steps.Any(s => next.ContainsKey(s.Id))) throw new ArgumentException("模板与业务步骤 ID 冲突。");
        Apply(workspace, target, source.Id);
        TestPilotPlanSnapshot.Ensure(target, workspace);
        changes.Add("每组顺序 " + string.Join(" → ", target.Steps.Select(s => s.Id)));
        return changes;
    }
}
