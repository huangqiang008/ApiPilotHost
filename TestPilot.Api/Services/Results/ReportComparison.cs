using System.Text.Json;

namespace TestPilot.Api.Services.Results;

internal static class ReportComparison
{
    internal sealed record Change(string Plan, string Group, string Step, string Kind, string Path, string Before, string After);
    internal sealed record Entry(string PlanId, string Name, string Status, TestPilotRun? Run);
    internal sealed record Sample(string Id, List<Entry> Items, CoverageBuild? Build);
    internal sealed record Comparison(object Before, object After, List<Change> Changes, List<string> Warnings, bool Truncated);

    internal static Comparison Compare(Sample before, Sample after, string[]? ignored)
    {
        if (ignored?.Length > 50 || ignored?.Any(k => string.IsNullOrWhiteSpace(k) || k.Length > 200) == true)
            throw new BusinessException(FailureKind.Invalid, "最多忽略 50 个字段或完整路径。");
        var ignore = new HashSet<string>(ignored ?? [], StringComparer.Ordinal);
        var changes = new List<Change>();
        var warnings = new HashSet<string>();
        if (before.Build?.DataBaseline != after.Build?.DataBaseline) warnings.Add("测试数据基线不同");
        if (before.Build == null || after.Build == null) warnings.Add("普通执行没有构建与数据基线证明，请核对目标版本。");
        var left = before.Items.ToDictionary(i => i.PlanId);
        var right = after.Items.ToDictionary(i => i.PlanId);
        const int limit = 500;
        bool truncated = false;
        foreach (var id in left.Keys.Union(right.Keys))
        {
            var a = left.GetValueOrDefault(id);
            var b = right.GetValueOrDefault(id);
            string plan = (b ?? a)!.Name, group = "", step = "";
            void Add(string kind, string path = "", string? oldValue = "", string? newValue = "")
            {
                if (changes.Count >= limit) { truncated = true; return; }
                changes.Add(new(plan, group, step, kind, path, oldValue ?? "无", newValue ?? "无"));
            }
            void Status(string? oldStatus, string? newStatus, string level)
            {
                if (oldStatus == newStatus && newStatus != "failed") return;
                var kind = (oldStatus, newStatus) switch
                {
                    (null, _) => "新增范围",
                    (_, null) => "本次未纳入",
                    ("failed", "passed") => "已修复",
                    ("passed", "failed") => "新增失败",
                    ("failed", "failed") => "连续失败",
                    _ => "状态变化"
                };
                Add(level + " · " + kind, "", oldStatus, newStatus);
            }
            var x = a?.Run;
            var y = b?.Run;
            if (x != null && y != null && (x.EnvironmentId != y.EnvironmentId ||
                x.Scope?.EnvironmentRevision != y.Scope?.EnvironmentRevision))
                warnings.Add(plan + " · 环境不同，结果差异需复核");
            if (x?.Scope?.PlanRevision != y?.Scope?.PlanRevision && a != null && b != null)
                warnings.Add(plan + " · 计划版本不同，核对输入与断言");
            bool differentScope = x != null && y != null &&
                !x.DataRows.Select(r => r.Id).ToHashSet().SetEquals(y.DataRows.Select(r => r.Id));
            if (differentScope)
            {
                warnings.Add(plan + " · 组范围变化，仅逐组比较");
                Add("组范围变化", "", a?.Status, b?.Status);
            }
            else Status(a?.Status, b?.Status, "计划");
            if (a == null || b == null) continue;
            if (x == null || y == null) { warnings.Add(plan + " · 缺少运行报告"); continue; }
            foreach (var row in x.DataRows.Select(r => r.Id).Union(y.DataRows.Select(r => r.Id)))
            {
                var l = x.DataRows.Find(r => r.Id == row);
                var r = y.DataRows.Find(r => r.Id == row);
                group = (r ?? l)!.Name;
                Status(l?.Status, r?.Status, "组");
            }
            if (x.SummaryOnly || y.SummaryOnly) { warnings.Add(plan + " · 详情不可用，仅比较摘要"); continue; }
            static Dictionary<(string?, string), TestPilotStepResult> Steps(TestPilotRun run) =>
                run.Steps.Where(s => s.StepId != "").GroupBy(s => (s.DataRowId, s.StepId)).ToDictionary(g => g.Key, g => g.Last());
            var oldSteps = Steps(x);
            var newSteps = Steps(y);
            foreach (var key in oldSteps.Keys.Union(newSteps.Keys))
            {
                if (changes.Count >= limit) { truncated = true; break; }
                var l = oldSteps.GetValueOrDefault(key);
                var r = newSteps.GetValueOrDefault(key);
                step = (r ?? l)!.Name;
                group = (r ?? l)!.DataRowName ?? "";
                static string? State(TestPilotStepResult? s) => s == null ? null : s.Skipped ? "skipped" : s.Passed ? "passed" : "failed";
                Status(State(l), State(r), "步骤");
                if (l == null || r == null || l.Skipped || r.Skipped) continue;
                if (l.ApiId != r.ApiId) { Add("接口变更", "", l.ApiId, r.ApiId); continue; }
                for (var i = 0; i < Math.Max(l.Assertions.Count, r.Assertions.Count); i++)
                {
                    var oldCheck = l.Assertions.ElementAtOrDefault(i);
                    var newCheck = r.Assertions.ElementAtOrDefault(i);
                    static string Describe(TestPilotAssertionResult? check) => check == null ? "无" :
                        $"{check.Kind} {check.Path} {check.Operator} {Short(check.Expected ?? default)}";
                    if (Describe(oldCheck) != Describe(newCheck))
                        Add("断言预期变化", $"第 {i + 1} 项", Describe(oldCheck), Describe(newCheck));
                }
                if (l.StatusCode != r.StatusCode) Add("HTTP 状态", "", l.StatusCode?.ToString(), r.StatusCode?.ToString());
                if (l.RequestSent && r.RequestSent && r.ElapsedMs - l.ElapsedMs >= 100 && r.ElapsedMs >= l.ElapsedMs * 1.5)
                    Add("耗时增加", "ms", l.ElapsedMs.ToString(), r.ElapsedMs.ToString());
                void Diff(string path, JsonElement old, JsonElement next)
                {
                    if (ignore.Contains(path)) return;
                    if (changes.Count >= limit) { truncated = true; return; }
                    if (old.ValueKind == JsonValueKind.Object && next.ValueKind == old.ValueKind)
                    {
                        foreach (var name in old.EnumerateObject().Select(p => p.Name).Union(next.EnumerateObject().Select(p => p.Name)))
                        {
                            if (ignore.Contains(name)) continue;
                            old.TryGetProperty(name, out var v1);
                            next.TryGetProperty(name, out var v2);
                            Diff(path + "." + name, v1, v2);
                            if (truncated) break;
                        }
                    }
                    else if (old.ValueKind == JsonValueKind.Array && next.ValueKind == old.ValueKind)
                    {
                        var first = old.EnumerateArray().ToArray();
                        var second = next.EnumerateArray().ToArray();
                        for (int i = 0; i < Math.Max(first.Length, second.Length) && !truncated; i++)
                            Diff($"{path}[{i}]", first.ElementAtOrDefault(i), second.ElementAtOrDefault(i));
                    }
                    else if (old.ValueKind != next.ValueKind || old.ValueKind != JsonValueKind.Undefined && !JsonElement.DeepEquals(old, next))
                        Add(old.ValueKind == JsonValueKind.Undefined ? "新增字段" : next.ValueKind == JsonValueKind.Undefined ? "删除字段" : "响应变化", path, Short(old), Short(next));
                }
                Diff("$", l.ResponseBody ?? default, r.ResponseBody ?? default);
            }
        }
        static object Summary(Sample s)
        {
            var sent = s.Items.SelectMany(i => i.Run?.Steps ?? []).Where(t => t.RequestSent).ToList();
            return new
            {
                s.Id,
                total = s.Items.Count,
                passed = s.Items.Count(i => i.Status == "passed"),
                failed = s.Items.Count(i => i.Status == "failed"),
                avgMs = sent.Count == 0 ? (double?)null : Math.Round(sent.Average(t => t.ElapsedMs), 1),
                s.Build?.SourceRevision,
                s.Build?.DataBaseline
            };
        }
        return new(Summary(before), Summary(after), changes, warnings.ToList(), truncated);
    }

    internal static string Short(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Undefined) return "缺失";
        var text = value.GetRawText();
        return text.Length > 200 ? text[..200] + "…" : text;
    }
}
