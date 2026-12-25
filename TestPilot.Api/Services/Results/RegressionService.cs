using System.Text.Json;
using System.Security.Cryptography;

namespace TestPilot.Api.Services.Results;

public interface IRegressionService
{
    Task<object> QueryAsync(RegressionRequest request, CancellationToken ct);
    Task<object> SaveDiagnosisAsync(string projectId, string runId, Diagnosis diagnosis, string revision, CancellationToken ct);
    Task<object> CleanupAsync(CleanupRequest request, CancellationToken ct);
}

internal sealed partial class RegressionService(TestPilotStore store, TestPilotRunner runner) : IRegressionService
{
    private static string Revision(object payload) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload)));
    private static BusinessException Invalid(string message) => new(FailureKind.Invalid, message);
    private static BusinessException Conflict(string message) => new(FailureKind.Conflict, message);

    public async Task<object> QueryAsync(RegressionRequest q, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q.ProjectId) || q.Offset < 0) throw Invalid("请指定项目和有效偏移量。");
        if (q.Action == "impact")
            return await GitImpact.ReadAsync(await store.ReadProjectAsync(q.ProjectId, ct), q, ct, store);
        if (q.Action == "diagnose")
        {
            var report = await store.ReadRunAsync(q.Target ?? "", ct, q.ProjectId) ?? throw new KeyNotFoundException();
            return Diagnose(report, q.Offset);
        }
        if (q.Action == "gaps")
        {
            var detail = await store.ReadCoverageAsync(q.Target ?? "", ct, q.ProjectId)
                ?? throw Invalid("缺少有效采集详情。");
            var gaps = detail.Lines.Where(l => l.Hits == 0 || l.Branches.Any(b => b.Hits == 0)).ToList();
            return new
            {
                total = gaps.Count,
                q.Offset,
                items = gaps.Skip(q.Offset).Take(50).Select(l => new
                {
                    l.Module,
                    l.Class,
                    l.Method,
                    l.File,
                    l.Line,
                    l.Source,
                    l.SourceError,
                    paths = l.Branches.Where(b => b.Hits == 0),
                    context = detail.Lines.Where(t => t.File == l.File && t.Method == l.Method && Math.Abs(t.Line - l.Line) <= 3)
                    .Take(7).Select(t => new { t.Line, t.Source })
                }),
                instruction = "核对源码、需求、测试点和已有组，列出触发条件、前置数据、副作用、不可达原因和断言差异。用 testpilot_save_plans 传 supplement_batch_id 和 preview_only=true 预览，确认后原样提交并以 preview_revision 替换 preview_only，复跑比较真实增量。"
            };
        }
        var w = await store.ReadResultsAsync(ct, q.ProjectId);
        switch (q.Action)
        {
            case "audit": return Audit(w, q, ct);
            case "history":
                return new
                {
                    runs = w.Runs.Select(r => new { r.Id, r.PlanId, r.PlanName, r.StartedAt, r.Status, r.Scope, r.EnvironmentName }),
                    batches = w.SuiteRuns.Where(b => b.Status != "running").Select(b => new { b.Id, b.Name, b.StartedAt, b.Status, b.Full, count = b.Items.Count })
                };
            case "compare":
                if (q.Target == q.Baseline) throw Invalid("请选择不同的报告或批次。");
                async Task<ReportComparison.Sample> Sample(string? id)
                {
                    if (w.SuiteRuns.Find(b => b.Id == id && b.Status != "running") is { } batch)
                    {
                        var entries = new List<ReportComparison.Entry>();
                        foreach (var item in batch.Items)
                        {
                            var run = item.RunId == null ? null : await store.ReadRunAsync(item.RunId, ct, q.ProjectId);
                            entries.Add(new(item.PlanId, item.Name, item.Status, run));
                        }
                        return new(batch.Id, entries, batch.Coverage.Build);
                    }
                    var single = await store.ReadRunAsync(id ?? "", ct, q.ProjectId) ?? throw new KeyNotFoundException();
                    return new(single.Id, [new(single.PlanId, single.PlanName, single.Status, single)], null);
                }
                bool batchMode = w.SuiteRuns.Any(b => b.Id == q.Target);
                if (batchMode != w.SuiteRuns.Any(b => b.Id == q.Baseline)) throw Invalid("请选择同类记录。");
                var before = await Sample(q.Baseline);
                var after = await Sample(q.Target);
                if (!batchMode && before.Items.Single().PlanId != after.Items.Single().PlanId) throw Invalid("请选择同一计划的两次运行。");
                return ReportComparison.Compare(before, after, q.Ignore);
            case "quality": return await PointsAsync(w, q.Target, ct);
            case "resources":
                var environmentRevision = RevisionHash.Environment(w);
                var plans = w.Plans.Where(p => p.Steps.Any(s => s.Resource != null)).ToDictionary(p => p.Id,
                    p => (Plan: p, Revision: RevisionHash.Plan(w.ProjectId, p)));
                return new
                {
                    items = w.Runs.SelectMany(r => r.Resources.Select(item =>
                        ResourceView(w, r, item, plans.GetValueOrDefault(r.PlanId), environmentRevision))),
                    templates = SetupTemplates.List(w),
                    setups = w.Plans.SelectMany(p => p.Steps.Where(s => s.Resource != null)
                        .Select(s => new { plan = p.Name, step = s.Name, s.ApiId, s.Resource }))
                };
            default: throw Invalid("未知分析类型。");
        }
    }

    private static object Diagnose(TestPilotRun report, int offset)
    {
        string Category(TestPilotStepResult s) => report.Status is "interrupted" or "cancelled" ? "执行中断" :
            !s.RequestSent && s.StatusCode == null ? "请求准备或执行异常" :
            s.StatusCode is 401 or 403 ? "身份或权限" : s.StatusCode is >= 500 ? "服务端或依赖异常" :
            s.StatusCode == null ? "网络或超时" : s.StatusCode is 400 or 409 or 422 ? "输入、测试数据或契约" :
            s.Assertions.Any(a => !a.Passed) ? "断言与实际结果不符" : "流程或提取失败";
        var failures = report.Steps.Where(s => !s.Skipped && !s.Passed).ToList();
        return new
        {
            report.Id,
            report.PlanId,
            report.PlanName,
            report.Scope,
            report.Status,
            report.SummaryOnly,
            report.Diagnosis,
            revision = Revision(new { report.Id, report.Diagnosis }),
            total = failures.Count,
            offset,
            failures = failures.Skip(offset).Take(30).Select(s => new
            {
                s.StepId,
                s.Name,
                s.DataRowName,
                s.ApiId,
                s.AuthRole,
                s.StatusCode,
                s.Error,
                category = Category(s),
                checks = s.Assertions.Where(a => !a.Passed).Take(10).Select(a => new
                {
                    a.Path,
                    a.Kind,
                    a.Operator,
                    expected = ReportComparison.Short(a.Expected ?? default),
                    actual = ReportComparison.Short(a.Actual ?? default)
                })
            }),
            skipped = report.Steps.Count(s => s.Skipped),
            instruction = "以上为脱敏证据和规则初筛。请用 testpilot_get_plan_context 核对计划版本、源码、业务依据与输入，区分程序、数据、环境、权限、契约和断言问题。说明不确定性和回归建议。用 record_diagnosis 带 revision 保存脱敏结论，不修改断言。"
        };
    }

    public async Task<object> SaveDiagnosisAsync(string projectId, string runId, Diagnosis diagnosis, string revision, CancellationToken ct)
    {
        if (diagnosis == null || new[] { diagnosis.Category, diagnosis.Evidence, diagnosis.Recommendation }.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 2000))
            throw Invalid("请填写分类、证据与建议，每项最多 2000 字。");
        return await store.WriteWorkspaceAsync(projectId, w =>
        {
            var run = w.Runs.Find(r => r.Id == runId) ?? throw new KeyNotFoundException();
            if (revision != Revision(new { run.Id, run.Diagnosis })) throw Conflict("诊断已更新，请重新读取。");
            if (run.Passed) throw Invalid("通过的运行无需失败诊断。");
            run.Diagnosis = TestPilotRunner.RedactDiagnosis(diagnosis, w.Environments);
            return new { run.Id, run.Diagnosis };
        }, ct);
    }

    private static object ResourceView(TestPilotWorkspace w, TestPilotRun run, CreatedResource resource,
        (TestPilotPlan Plan, string Revision) current, string environmentRevision)
    {
        var plan = current.Plan;
        var env = w.Environments.Find(e => e.Id == run.EnvironmentId);
        var target = plan?.Steps.Find(s => s.Id == resource.CleanupStepId);
        var valid = plan != null && env != null && !plan.NeedsReview && target?.ApiSnapshot != null &&
            run.Scope?.PlanRevision == current.Revision &&
            run.Scope.EnvironmentRevision == environmentRevision;
        return new
        {
            resource,
            runId = run.Id,
            plan = run.PlanName,
            run.EnvironmentName,
            apiId = target?.ApiId,
            baseUrl = env?.BaseUrl,
            revision = valid && resource.Key != null && resource.Status is "pending" or "failed"
                ? Revision(new { run.Id, run.Scope, resource }) : null
        };
    }

    public async Task<object> CleanupAsync(CleanupRequest q, CancellationToken ct)
    {
        // 在写锁内核对目标并占用该资源。请求发出后即使服务中断，也不能盲目重放。
        var claim = await store.WriteWorkspaceAsync(q.ProjectId, w =>
        {
            var run = w.Runs.Find(r => r.Id == q.RunId) ?? throw new KeyNotFoundException();
            int index = run.Resources.FindIndex(i => i.Id == q.ResourceId);
            if (index < 0) throw new KeyNotFoundException();
            var item = run.Resources[index];
            var plan = w.Plans.Find(p => p.Id == run.PlanId);
            if (item.Key == null || item.Status is not ("pending" or "failed") ||
                q.Revision != Revision(new { run.Id, run.Scope, resource = item }) ||
                plan == null || plan.NeedsReview || run.Scope?.PlanRevision != RevisionHash.Plan(w.ProjectId, plan)
                || run.Scope.EnvironmentRevision != RevisionHash.Environment(w))
                throw Conflict("资源、计划或环境已变化，请重新核对。");
            var bound = new TestPilotRunner.Preflight(plan, w, item.RowId == null ? null : [item.RowId]);
            if (bound.Errors.Count > 0) throw Invalid(string.Join("；", bound.Errors));
            var steps = bound.Groups.Single().Plan.Steps;
            var source = steps.Single(s => s.Id == item.StepId).Resource!;
            var target = steps.Single(s => s.Id == source.CleanupStepId);
            if (target.ApiSnapshot == null || source.Policy == "keep" || item.CleanupStepId != target.Id) throw Invalid("无已授权的清理步骤快照。");
            run.Resources[index] = item with { Status = "cleaning", Detail = "清理结果尚未确认，请勿重复发送。" };
            return (target, env: TestPilotRunner.ResolveProfile(plan, w).Workspace.Environments.Single(e => e.Id == run.EnvironmentId), source.IdVariable, item.Key, plan.SchemasSnapshot);
        }, ct);
        string status = "unknown", detail = "清理中断，请核对远端状态。";
        try
        {
            var step = await runner.CleanAsync(claim.target, claim.target.ApiSnapshot!, claim.env, claim.IdVariable, claim.Key, ct, claim.SchemasSnapshot);
            status = step.Passed && step.StatusCode is >= 200 and < 300 ? "cleaned" :
                step.StatusCode == null && step.RequestSent ? "unknown" : "failed";
            detail = step.Error ?? $"HTTP {step.StatusCode}，断言{(step.Passed ? "通过" : "失败")}";
        }
        finally
        {
            await store.WriteWorkspaceAsync(q.ProjectId, w =>
            {
                var run = w.Runs.Find(r => r.Id == q.RunId) ?? throw new KeyNotFoundException();
                var index = run.Resources.FindIndex(i => i.Id == q.ResourceId);
                run.Resources[index] = run.Resources[index] with { Status = status, Detail = detail };
                return true;
            }, CancellationToken.None);
        }
        return new { status, detail };
    }
}
