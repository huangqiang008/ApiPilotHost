using System.Text.Json;

namespace TestPilot.Api.Services.Plans.Generation;

// 模板随来源计划保存。复用时复制前置步骤和对应的清理，运行时没有跨计划引用。
internal static partial class SetupTemplates
{
    internal static object List(TestPilotWorkspace w) => w.Plans.Where(p => p.SetupTemplate != null)
        .Select(p => new { p.Id, p.Name, p.EnvironmentId, p.SetupTemplate, p.NeedsReview, version = Describe(p).Version });

    private static (List<TestPilotStep> Setup, List<TestPilotStep> Cleanup) Parts(TestPilotPlan source)
    {
        var template = source.SetupTemplate ?? throw new ArgumentException("未找到准备模板。");
        var end = source.Steps.FindIndex(s => s.Id == template.LastStepId);
        if (end < 0 || string.IsNullOrWhiteSpace(template.Name) || template.Name.Length > 80)
            throw new ArgumentException("准备模板需要有效名称和最后一个准备步骤。");
        var setup = source.Steps.Take(end + 1).ToList();
        var cleanIds = setup.Select(s => s.Resource?.CleanupStepId).OfType<string>().ToHashSet();
        var cleanup = source.Steps.Where(s => cleanIds.Contains(s.Id)).ToList();
        if (setup.Any(s => s.AlwaysRun || s.Transition != null || s.Lookup is { } q && !setup.Any(t => t.Id == q.CreateStepId)) ||
            source.Steps.ElementAtOrDefault(end + 1)?.OnlyWhenCreated != null ||
            !setup.Any(s => s.Extract.Count > 0) || cleanup.Count != cleanIds.Count ||
            setup.Concat(cleanup).Any(s => s.Input.ContainsKey("auth") || s.Input.ContainsKey("cookies") ||
                s.Input.ContainsKey("headers") || s.Input.ToJsonString().Contains("\"base64\"", StringComparison.OrdinalIgnoreCase) ||
                source.DataRows.Any(r => r.Assertions.ContainsKey(s.Id) || r.AllowInvalidInputSteps.Contains(s.Id))))
            throw new ArgumentException("准备模板需完整包含准备步骤和提取值，不含状态操作、清理步骤、内嵌凭据、文件或组专属规则。认证用角色，文件用参数。");
        return (setup, cleanup);
    }

    internal static void Validate(TestPilotPlan plan)
    {
        if (plan.SetupTemplate != null) Parts(plan);
    }

    internal static void Apply(TestPilotWorkspace workspace, TestPilotPlan target, string? sourceId)
    {
        var source = workspace.Plans.Find(p => p.Id == sourceId) ?? throw new ArgumentException("当前项目不存在该准备模板。");
        if (target.EnvironmentId != source.EnvironmentId || source.NeedsReview ||
            source.Design?.PendingConfirmations.Count > 0 || source.DataRows.Any(r => r.PendingConfirmations.Count > 0))
            throw new ArgumentException("请先核对模板环境、接口变更和待确认项。");
        var (setup, cleanup) = Parts(source);
        var origin = setup.Concat(cleanup).ToList();
        var names = origin.SelectMany(s => s.Extract).Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (target.Steps.Any(s => s.Extract?.Any(e => e != null && names.Contains(e.Name)) == true))
            throw new ArgumentException("目标步骤不能覆盖准备模板的提取变量。");
        var copies = JsonSerializer.Deserialize<List<TestPilotStep>>(JsonSerializer.SerializeToUtf8Bytes(origin, ContractJson.Options), ContractJson.Options)!;
        target.Steps = [.. copies.Take(setup.Count), .. target.Steps, .. copies.Skip(setup.Count)];
        // 从目标计划读取参数值，禁止带入来源计划的实际文件、环境值或用户输入。
        var expressions = JsonSerializer.Serialize(origin.Select(s => new { s.Input, s.Assertions, s.Poll, s.Lookup, s.Extract }));
        foreach (var p in source.Parameters.Where(p => expressions.Contains("{{" + p.Name + "}}", StringComparison.OrdinalIgnoreCase)))
        {
            var param = target.Parameters.Find(t => string.Equals(t.Name, p.Name, StringComparison.OrdinalIgnoreCase));
            if (param == null) target.Parameters.Add(p.WithValue(null));
            else if (param.Type != p.Type) throw new ArgumentException($"模板参数 {p.Name} 类型不匹配。");
        }
        var description = Describe(source);
        target.TemplateCopy = description with
        {
            TargetParameters = target.Parameters.Where(p => description.Parameters.Keys.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                .ToDictionary(p => p.Name, p => Hash(p.WithValue(null)))
        };
    }
}
