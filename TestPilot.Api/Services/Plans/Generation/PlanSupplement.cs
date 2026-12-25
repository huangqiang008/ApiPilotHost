using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Plans.Generation;

/// <summary>补测在原计划上只追加数据和映射，改变原流程的场景另存为新计划。</summary>
internal static class PlanSupplement
{
    private static bool Same<T>(T a, T b) => JsonElement.DeepEquals(
        JsonSerializer.SerializeToElement(a, ContractJson.Options), JsonSerializer.SerializeToElement(b, ContractJson.Options));

    internal static object Preview(TestPilotWorkspace w, List<TestPilotPlan> plans, JsonElement args, bool preview,
        List<string>? templateChanges = null, List<string>? preparedInputs = null)
    {
        string? batchId = null;
        if (args.TryGetProperty("supplement_batch_id", out var batch))
        {
            if (batch.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(batch.GetString()))
                throw new ArgumentException("请指定有效的补测基线批次。");
            batchId = batch.GetString();
        }
        var source = batchId == null ? null : w.SuiteRuns.Find(b => b.Id == batchId && b.Coverage is { Status: "complete", DetailState: "ready" })
            ?? throw new ArgumentException("补测基线批次不存在或采集详情不可用。");
        if (source != null && source.Items.Any(i => i.Scope?.EnvironmentRevision != RevisionHash.Environment(w)))
            throw new ArgumentException("补测环境已变化，请重新采集。");
        var payload = args.EnumerateObject().Where(p => p.Name is not ("preview_only" or "preview_revision"))
            .OrderBy(p => p.Name).ToDictionary(p => p.Name, p => p.Value);
        var token = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload)));
        if (!preview && (!args.TryGetProperty("preview_revision", out var expected) || expected.GetString() != token))
            throw new ArgumentException("补测内容或版本已变化，请先用 preview_only 预览并确认。");
        var changes = new List<object>();
        foreach (var plan in plans)
        {
            var prior = w.Plans.Find(p => p.Id == plan.Id);
            var added = plan.DataRows.Where(r => prior?.DataRows.Any(p => p.Id == r.Id) != true).ToList();
            var changed = plan.DataRows.Where(r => prior?.DataRows.Find(p => p.Id == r.Id) is { } old && !Same(old, r)).ToList();
            var removed = prior?.DataRows.Where(r => plan.DataRows.All(p => p.Id != r.Id)).ToList() ?? [];
            var changedSteps = prior != null && !Same(prior.Steps, plan.Steps);
            if (source != null)
            {
                if (!w.Environments.Any(e => e.Id == plan.EnvironmentId && e.BaseUrl.TrimEnd('/') == source.Coverage.Build?.BaseUrl)
                    || plan.NeedsReview || args.TryGetProperty("adopt_latest_apis", out var adopt) && adopt.ValueKind == JsonValueKind.True)
                    throw new ArgumentException("补测须保持采集目标及接口快照。");
                if (prior != null && (!source.Items.Any(i => i.PlanId == plan.Id && i.Scope?.PlanRevision == RevisionHash.Plan(w.ProjectId, prior))
                    || !Same(prior.Profile, plan.Profile) || !Same(prior.SetupTemplate, plan.SetupTemplate) || changedSteps || changed.Count > 0 || removed.Count > 0 || !Same(prior.Parameters, plan.Parameters)
                    || plan.GenerationId != prior.GenerationId || !Same(prior.Design, plan.Design) || plan.EnvironmentId != prior.EnvironmentId
                    || prior.Checks.Except(plan.Checks).Any() || !prior.DataRows.Select(r => r.Id).SequenceEqual(plan.DataRows.Take(prior.DataRows.Count).Select(r => r.Id))
                    || prior.DataRows.Count == 0 && !added.Any(r => r.Enabled && r.Values.Count == 0 && r.Assertions.Count == 0 && r.AllowInvalidInputSteps.Count == 0 && r.PendingConfirmations.Count == 0)))
                    throw new ArgumentException("补测仅可向原版本追加组和测试点映射。保留原组、公共参数及断言，无组计划先保留默认输入组。流程变化请新增计划。");
            }
            var duplicates = added.Where(row => plan.DataRows.Any(other => other.Id != row.Id && JsonNode.DeepEquals(row.Values, other.Values)))
                .Select(r => r.Name).ToList();
            var inherited = TestPilotRunner.InheritedHeaders(plan, w.Environments.Find(e => e.Id == plan.EnvironmentId), w.Apis);
            changes.Add(new
            {
                plan.Name,
                action = prior == null ? "新增计划" : "更新计划",
                changedSteps,
                plan.SetupTemplate, plan.TemplateCopy, plan.Profile,
                identities = TestPilotRunner.Origins(plan, w).Where(o => o.Location == "认证").Select(o => new { o.StepId, o.Name, o.Source, o.State }).Distinct(),
                steps = plan.Steps.Where(s => prior?.Steps.Find(t => t.Id == s.Id) is not { } old || !Same(old, s))
                    .Select(s => new { s.Id, s.Name, s.ApiId, s.ValidateResponse, s.Attachment, s.Lookup, s.OnlyWhenCreated,
                        s.Resource, s.Transition, assertions = s.Assertions.Select(a => new { a.Kind, a.Path, a.Operator, a.Message, a.GroupName }) }),
                removedSteps = prior?.Steps.Where(s => plan.Steps.All(t => t.Id != s.Id)).Select(s => s.Id),
                pendingInputs = plan.Parameters.Where(p => p.Value == null && !inherited.ContainsKey(p.Name) &&
                    plan.Profile?.Parameters.ContainsKey(p.Name) != true &&
                    (plan.DataRows.Count == 0 || plan.DataRows.Any(r => r.Enabled && !r.Values.ContainsKey(p.Name))))
                    .Select(p => p.Name).Union(plan.DataRows.Where(r => r.Enabled).SelectMany(r => r.Values.Where(v => v.Value == null).Select(v => v.Key))),
                added = added.Select(r => new { r.Id, r.Name, r.Goal, r.Evidence, inputs = r.Values.Select(p => p.Key), assertions = r.Assertions.Sum(p => p.Value.Count) }),
                changed = changed.Select(r => r.Name),
                removed = removed.Select(r => r.Name),
                duplicates,
                similarPlans = w.Plans.Where(p => p.Id != plan.Id && p.Steps.Select(s => s.ApiId).SequenceEqual(plan.Steps.Select(s => s.ApiId))).Select(p => p.Name).Take(20)
            });
        }
        return new { saved = 0, previewRevision = token, batchId, changes, templateChanges, preparedInputs,
            appended = args.TryGetProperty("append_assertions", out var additions) ? (JsonElement?)additions : null };
    }
}
