namespace TestPilot.Api.Services.Results;

internal sealed partial class RegressionService
{
    internal sealed record CheckEvidence(string PlanId, string Plan, string? RunId, string? RowId, string StepId, int AssertionIndex, string Status, string? Reason, string? GroupName);
    internal sealed record PointResult(string GenerationId, TestPoint Point, string Status, List<CheckEvidence> Evidence);

    private async Task<object> PointsAsync(TestPilotWorkspace w, string? generationId, CancellationToken ct)
    {
        var generations = w.Generations.Where(g => g.Points.Count > 0).ToList();
        var generation = string.IsNullOrWhiteSpace(generationId) ? generations.FirstOrDefault() :
            generations.Find(g => g.Id == generationId) ?? throw new KeyNotFoundException();
        var results = new List<PointResult>();
        var overview = TestPilotResultOverview.Build(w, w.Executions).Items.ToDictionary(i => i.PlanId);
        var environmentRevision = RevisionHash.Environment(w);
        var evidence = new Dictionary<string, List<CheckEvidence>>();
        foreach (var plan in w.Plans.Where(p => generation != null && p.GenerationId == generation.Id && p.Checks.Count > 0))
        {
            var state = overview[plan.Id];
            var planRevision = RevisionHash.Plan(w.ProjectId, plan);
            var run = state.RunId == null ? null : await store.ReadRunAsync(state.RunId, ct, w.ProjectId);
            foreach (var check in plan.Checks)
            {
                if (!evidence.TryGetValue(check.PointId, out var list)) evidence[check.PointId] = list = [];
                List<string?> rows = check.RowId != null ? [check.RowId] : plan.DataRows.Count == 0 ? [null] :
                    plan.DataRows.Where(r => r.Enabled).Select(r => (string?)r.Id).ToList();
                if (rows.Count == 0) rows.Add(null);
                foreach (var row in rows)
                {
                    string? reason = null, groupName = null;
                    var status = "not_run";
                    if (state.Errors.Count > 0 || row != null && !plan.DataRows.Any(r => r.Id == row && r.Enabled))
                    { status = "blocked"; reason = state.Errors.FirstOrDefault() ?? "数据组已停用"; }
                    else if (state.Status is "running" or "cancelled" or "interrupted") status = state.Status;
                    else if (run == null) { if (state.RunId != null) status = "expired"; }
                    else if (run.Scope == null || run.Scope.Partial || run.Scope.PlanRevision != planRevision
                        || run.Scope.EnvironmentRevision != environmentRevision) status = "stale";
                    else if (run.SummaryOnly || run.DetailState != "ready") status = "expired";
                    else if (run.Steps.Find(s => s.StepId == check.StepId && s.DataRowId == row) is { Skipped: false } step)
                    {
                        var assertion = step.Assertions.ElementAtOrDefault(check.AssertionIndex);
                        groupName = assertion?.GroupName;
                        status = assertion?.Passed == true && step.Passed ? "passed" : "failed";
                        reason = assertion?.Error ?? step.Error;
                    }
                    list.Add(new(plan.Id, plan.Name, state.RunId, row, check.StepId, check.AssertionIndex, status, reason, groupName));
                }
            }
        }
        foreach (var point in generation?.Points ?? [])
        {
            var items = evidence.GetValueOrDefault(point.Id) ?? [];
            string status = items.Count == 0 ? "unmapped" : items.Any(e => e.Status == "failed") ? "failed" :
                items.Find(e => e.Status != "passed")?.Status ?? "passed";
            results.Add(new(generation!.Id, point, status, items));
        }
        return new
        {
            generations = generations.Select(g => new { g.Id, g.Goal, g.CreatedAt }),
            generationId = generation?.Id,
            generation?.Sources,
            total = results.Count,
            mapped = results.Count(r => r.Evidence.Count > 0),
            passed = results.Count(r => r.Status == "passed"),
            items = results,
            instruction = "按来源和可观察业务预期补齐未映射测试点，维护原 generationId，checks 关联具体步骤及断言。未明确的预期保留待确认。"
        };
    }
}
