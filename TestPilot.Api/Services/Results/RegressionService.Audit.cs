using System.Text.Json;

namespace TestPilot.Api.Services.Results;

internal sealed partial class RegressionService
{
    private sealed record Finding(string PlanId, string Plan, string? Row, string StepId, string Step,
        string Category, string Recommendation, string? RunId, string? RunStatus);

    private static object Audit(TestPilotWorkspace w, RegressionRequest query, CancellationToken ct)
    {
        var plans = w.Plans.Where(p => query.Target == null || p.Id == query.Target).ToList();
        if (plans.Count == 0 && query.Target != null) throw Invalid("当前项目中找不到该计划。");
        var environment = RevisionHash.Environment(w);
        var runs = w.Runs.Where(r => r.Scope is {Partial: false} && r.Scope.EnvironmentRevision == environment &&
            r.Status is "passed" or "failed" && r.DetailState == "ready")
            .GroupBy(r => (r.PlanId, r.Scope!.PlanRevision)).ToDictionary(g => g.Key, g => g.MaxBy(r => r.StartedAt));
        var items = new List<Finding>();
        var affected = new HashSet<string>();
        int total = 0, steps = 0;
        foreach (var plan in plans)
        {
            ct.ThrowIfCancellationRequested();
            var run = runs.GetValueOrDefault((plan.Id, RevisionHash.Plan(w.ProjectId, plan)));
            IEnumerable<TestPilotDataRow?> rows = plan.DataRows.Count == 0 ? new TestPilotDataRow?[] { null } : plan.DataRows.Where(r => r.Enabled).Cast<TestPilotDataRow?>();
            foreach (var row in rows)
            {
                var bound = row == null ? plan : TestPilotDataRows.Materialize(plan, row);
                string? Method(TestPilotStep s) => (s.ApiSnapshot ?? w.Apis.Find(a => a.Id == s.ApiId))?.Method;
                var reads = bound.Steps.SelectMany(s => new[] { s.Transition?.BeforeStepId, s.Transition?.AfterStepId })
                    .OfType<string>().ToHashSet();
                foreach (var (index, step) in bound.Steps.Index())
                {
                    if (step.AlwaysRun) continue;
                    steps++;
                    void Add(string category, string recommendation)
                    {
                        affected.Add(plan.Id);
                        if (total++ >= query.Offset && items.Count < 50)
                            items.Add(new(plan.Id, plan.Name, row?.Name, step.Id, step.Name, category, recommendation, run?.Id, run?.Status));
                    }
                    bool Weak(TestPilotAssertion a) => a.Kind == "httpStatus" || a.Operator == "exists" ||
                        a.Kind == "jsonPath" && a.Path?.ToLowerInvariant() is "$.code" or "$.success" or "$.statuscode";
                    if (step.Assertions.All(Weak) && !reads.Contains(step.Id))
                        Add("缺少业务结果", "核对测试目标，补充关键字段、数量或可观察的业务结果。");
                    if (step.Kind == "download" && step.Attachment == null)
                        Add("仅检查下载信息", "若为表格或压缩包，核对表头、数据行或文件清单。");
                    if (step.Assertions.GroupBy(a => (a.Kind, a.Path, a.Operator, a.Expected.GetRawText())).Any(g => g.Count() > 1))
                        Add("重复断言", "核对重复检查是否有独立目标，调整前保留测试点对应关系。");
                    foreach (var point in plan.Checks.Where(c => c.StepId == step.Id && (c.RowId == null || c.RowId == row?.Id)))
                        if (step.Assertions.ElementAtOrDefault(point.AssertionIndex) is not { } check || Weak(check))
                            Add("测试点证据较弱", $"对照测试点 {point.PointId} 的原始预期，核对断言 {point.AssertionIndex + 1} 能否证明该预期。");
                    if (Method(step) is not ("POST" or "PUT" or "PATCH" or "DELETE") || step.Transition != null) continue;
                    var negative = step.AllowInvalidInput || step.Assertions.Any(a => a.Kind == "httpStatus" && a.Operator == "equals" &&
                        a.Expected.ValueKind == JsonValueKind.Number && a.Expected.TryGetInt32(out var code) && code >= 400);
                    bool ReadBack(TestPilotStep s) => !s.AlwaysRun && Method(s) == "GET" &&
                        (reads.Contains(s.Id) || s.Assertions.Any(a => !Weak(a)));
                    if (!bound.Steps.Skip(index + 1).Any(ReadBack) || negative && !bound.Steps.Take(index).Any(ReadBack))
                        Add(negative ? "失败后数据一致性" : "写入后缺少查询", negative
                            ? "核对失败前后同一对象的状态与关键字段。" : "若该调用会持久化数据，通过查询核对实际写入结果。");
                }
            }
        }
        return new
        {
            plans = plans.Count, steps, affected = affected.Count, total, query.Offset, items,
            instruction = "规则只提供待复核线索。用 testpilot_get_plan_context 按 plan_id 读取计划、来源和源码，结合对应 run_id 的报告，逐项核实预期与断言是否一致、负例副作用、重复与遗漏。列出证据、误报和拟追加的检查。禁止用实际响应替代需求预期或降低原断言。仅追加检查时用 testpilot_save_plans 传 plans=[]、append_assertions 和 preview_only=true 预览，确认后传 preview_revision 保存，不执行。"
        };
    }
}
