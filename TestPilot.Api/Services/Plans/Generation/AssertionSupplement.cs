using System.Text.Json;

namespace TestPilot.Api.Services.Plans.Generation;

internal static class AssertionSupplement
{
    private sealed record Addition(string StepId, string? RowId, string Evidence, List<TestPilotAssertion> Assertions);
    private sealed record Proposal(string PlanId, List<Addition> Additions);

    internal static TestPilotPlan Apply(TestPilotWorkspace workspace, JsonElement input)
    {
        var proposal = input.Deserialize<Proposal>(ContractJson.Options);
        if (proposal?.Additions is not { Count: >= 1 and <= 100 } || proposal.Additions.Any(a =>
            a?.Assertions is not { Count: > 0 } || a.Assertions.Any(t => t == null) ||
            string.IsNullOrWhiteSpace(a.Evidence) || a.Evidence.Length > 1000) ||
            proposal.Additions.Sum(a => a.Assertions.Count) > 100)
            throw new ArgumentException("仅追加断言时须提交 1–100 条带依据的检查。");
        var original = workspace.Plans.Find(p => p.Id == proposal.PlanId) ?? throw new ArgumentException("找不到待审查计划。");
        if (original.NeedsReview) throw new ArgumentException("请先复查接口变更。");
        // 保持运行输入、快照和历史映射不变。预览时不能修改工作区内原对象。
        var plan = original.WithParameters(original.Parameters);
        plan.Steps = original.Steps.Select(s => s.WithAssertions()).ToList();
        plan.Checks = [.. original.Checks];
        plan.DataRows = JsonSerializer.Deserialize<List<TestPilotDataRow>>(
            JsonSerializer.SerializeToUtf8Bytes(original.DataRows, ContractJson.Options), ContractJson.Options)!;
        foreach (var addition in proposal.Additions)
        {
            var step = plan.Steps.Find(s => s.Id == addition.StepId) ?? throw new ArgumentException("待追加的步骤不存在。");
            var target = step.Assertions;
            if (addition.RowId != null)
            {
                var row = plan.DataRows.Find(r => r.Id == addition.RowId) ?? throw new ArgumentException("待追加的数据组不存在。");
                if (!row.Assertions.TryGetValue(step.Id, out target)) row.Assertions[step.Id] = target = [];
            }
            else
            {
                // 公共断言排在组断言之前，已有组断言的索引要随之移动。
                plan.Checks = plan.Checks.Select(c => c.StepId == step.Id && c.RowId != null && c.AssertionIndex >= step.Assertions.Count
                    ? c with { AssertionIndex = c.AssertionIndex + addition.Assertions.Count } : c).ToList();
            }
            foreach (var check in addition.Assertions)
            {
                if (check.Kind == "httpStatus" && (check.Operator != "equals" || check.Expected.ValueKind != JsonValueKind.Number ||
                    !check.Expected.TryGetInt32(out var code) || code is not (>= 200 and < 300)))
                    throw new ArgumentException("仅追加检查不能将 HTTP 错误响应改为预期成功。");
                if (step.Assertions.Concat(target).Any(a => a.Kind == check.Kind && a.Path == check.Path &&
                    a.Operator == check.Operator && JsonElement.DeepEquals(a.Expected, check.Expected)))
                    throw new ArgumentException("该步骤已有相同断言。");
                check.Message = string.IsNullOrWhiteSpace(check.Message) ? addition.Evidence : check.Message + " · " + addition.Evidence;
                target.Add(check);
            }
        }
        plan.UpdatedAt = DateTimeOffset.UtcNow;
        var errors = TestPilotRunner.ValidateForStorage(plan, workspace);
        if (errors.Count != 0) throw new ArgumentException(string.Join("；", errors));
        SetupTemplates.Validate(plan);
        return plan;
    }
}
