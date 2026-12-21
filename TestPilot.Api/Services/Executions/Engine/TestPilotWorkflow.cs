using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    // 在组内副本上追加状态断言，避免更改持久化步骤和已有断言的测试点编号。
    private static TestPilotPlan BindWorkflow(TestPilotPlan plan, TestPilotWorkspace workspace, List<string> errors)
    {
        if (plan.Steps.Any(s => s.Transition != null))
        {
            plan = plan.WithParameters(plan.Parameters);
            plan.Steps = plan.Steps.Select(s => s.WithAssertions()).ToList();
        }
        string? Method(TestPilotStep step) => (step.ApiSnapshot ?? workspace.Apis.Find(a => a.Id == step.ApiId))?.Method;
        var lookups = plan.Steps.Where(s => s.Lookup != null).ToList();
        var cleanupIds = plan.Steps.Select(s => s.Resource?.CleanupStepId).OfType<string>().ToHashSet();
        foreach (var (i, step) in plan.Steps.Index())
        {
            if (step.ValidateResponse == true)
            {
                var api = step.ApiSnapshot ?? workspace.Apis.Find(a => a.Id == step.ApiId);
                if (step.Kind != "api" || api?.Responses.ValueKind != JsonValueKind.Object || !api.Responses.EnumerateObject().Any())
                    errors.Add($"{step.Id} 需要带 OpenAPI 响应定义的普通 API 才能校验结构。");
            }
            if (step.Attachment is { } file &&
                (step.Kind != "download" || file.Format is not ("xlsx" or "csv" or "zip") ||
                file.Sheet != null && (file.Format != "xlsx" || string.IsNullOrWhiteSpace(file.Sheet) || file.Sheet.Length > 31) ||
                !step.Assertions.Any(a => a.Kind == "jsonPath" && a.Path?.StartsWith("$.content.", StringComparison.Ordinal) == true)))
                errors.Add($"{step.Id} 需要 download、正确的附件格式和 $.content 下的断言。");
            if (step.Kind == "download" && step.Attachment == null && step.Assertions.Any(a => a.Path?.StartsWith("$.content.", StringComparison.Ordinal) == true))
                errors.Add($"{step.Id} 请声明 attachment 格式。");
            if (lookups.Count != 0 && step.AlwaysRun && !cleanupIds.Contains(step.Id))
                errors.Add($"{step.Id} 自动准备计划只允许清理已登记的新资源。");

            if (step.Lookup is { } query)
            {
                var create = plan.Steps.ElementAtOrDefault(i + 1);
                if (step.Kind != "api" || Method(step) != "GET" || step.AlwaysRun || step.AllowInvalidInput ||
                    step.Extract.Count != 0 || !ValidPath(query.MatchesPath) || !ValidPath(query.IdPath) ||
                    query.IdPath.Contains("{{") || query.IdPath.Split('.', '[', ']').Any(SensitiveNames.Contains) ||
                    create?.Resource == null || create.Id != query.CreateStepId || create.Extract.Count != 1 ||
                    create.OnlyWhenCreated != null || !step.Assertions.Any(a => a.Kind == "httpStatus" && a.Operator == "equals" &&
                        a.Expected.ValueKind == JsonValueKind.Number && a.Expected.TryGetInt32(out var status) && status is >= 200 and < 300))
                    errors.Add($"{step.Id} 请用带成功状态断言的 GET 查询数组，紧接带 resource、只提取新 ID 的创建步骤。");
            }
            if (step.OnlyWhenCreated is { } owner &&
                (i == 0 || plan.Steps[i - 1].Id != owner && plan.Steps[i - 1].OnlyWhenCreated != owner ||
                !lookups.Any(q => q.Lookup!.CreateStepId == owner) || step.AlwaysRun || step.Resource != null ||
                step.Lookup != null || step.Extract.Count > 0 || step.Transition != null))
                errors.Add($"{step.Id} 仅新建时执行的配置步骤须紧跟对应创建步骤且不向后提取变量。");

            if (step.Transition is not { } rule) continue;
            var before = plan.Steps.ElementAtOrDefault(i - 1);
            var after = plan.Steps.ElementAtOrDefault(i + 1);
            bool IsRead(TestPilotStep? s) => s is { Kind: "api", AlwaysRun: false, OnlyWhenCreated: null, Lookup: null, AllowInvalidInput: false }
                && Method(s) == "GET";
            bool ErrorStatus(TestPilotStep s) => s.Assertions.Any(a => a.Kind == "httpStatus" && a.Operator == "equals" &&
                a.Expected.ValueKind == JsonValueKind.Number && a.Expected.TryGetInt32(out var code) && code is < 200 or >= 300);
            if (!IsRead(before) || !IsRead(after) || before!.Id != rule.BeforeStepId || after!.Id != rule.AfterStepId ||
                before.ApiId != after.ApiId || before.AuthRole != after.AuthRole || !JsonNode.DeepEquals(before.Input, after.Input) ||
                step.Kind != "api" || step.Resource != null || step.AlwaysRun || Method(step) is not ("POST" or "PUT" or "PATCH" or "DELETE") ||
                !ValidPath(rule.Path) || rule.From is not JsonValue || rule.To is not JsonValue ||
                rule.Rejected && !HasFailureAssertion(step, plan, false) ||
                ErrorStatus(before) || ErrorStatus(after) || !rule.Rejected && (step.AllowInvalidInput || ErrorStatus(step)) ||
                rule.Rejected != JsonNode.DeepEquals(ResolveParameters(rule.From, plan), ResolveParameters(rule.To, plan)) ||
                plan.Steps.Skip(i - 1).Take(2).SelectMany(s => s.Extract).Any(e => FindVariables(before.Input).Contains(e.Name, StringComparer.OrdinalIgnoreCase)))
            {
                errors.Add($"{step.Id} 状态操作前后须紧邻同一 GET 查询，合法操作应改变状态，拒绝时须断言明确失败并保持原状态。");
                continue;
            }
            void Expect(TestPilotStep read, JsonNode expected, string label)
            {
                var check = new TestPilotAssertion { Path = rule.Path, Expected = expected.AsJsonElement(), Message = step.Name + label };
                if (read.Assertions.Any(a => a.Path == rule.Path && a.Kind == "jsonPath" && a.Operator == "equals" &&
                    JsonElement.DeepEquals(a.Expected, check.Expected))) return;
                read.Assertions.Add(check);
            }
            Expect(before, rule.From, " · 操作前状态");
            Expect(after, rule.To, rule.Rejected ? " · 拒绝后状态不变" : " · 操作后状态");
        }
        return plan;
    }

    private static void ResolveSetup(TestPilotPlan plan, SetupLookup lookup, TestPilotStepResult result,
        Dictionary<string, string> variables, Dictionary<string, JsonNode> inputs, HashSet<string> reused)
    {
        if (!result.Passed) return;
        if (result.StatusCode is not (>= 200 and < 300) || result.ResponseBody is not { } body ||
            !TryReadJsonPath(JsonNode.Parse(body.GetRawText()), lookup.MatchesPath, out var node, inputs, strictFilter: true) || node is not JsonArray matches)
        {
            result.Passed = false;
            result.Error = "准备查询没有返回约定的数组，已停止创建。";
            return;
        }
        if (matches.Count == 0)
        {
            result.Logs.Add("未匹配到记录，继续创建新数据。");
            return;
        }
        if (matches.Count != 1 || !TryReadJsonPath(matches[0], lookup.IdPath, out var id, inputs) ||
            id is not JsonValue || id.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number) ||
            !Regex.IsMatch(id.ToString(), @"\A[\p{L}\p{N}_-]{1,128}\z") || id.ToString().All(c => c == '0') || id.ToString().StartsWith('-'))
        {
            result.Passed = false;
            result.Error = "匹配结果不唯一或 ID 无效，已停止创建和复用。";
            return;
        }
        var variable = plan.Steps.First(s => s.Id == lookup.CreateStepId).Resource!.IdVariable;
        inputs[variable] = id;
        variables[variable] = GetScalarText(id);
        reused.Add(lookup.CreateStepId);
        result.Logs.Add("已复用唯一匹配的数据，跳过创建、配置和对应清理。");
    }
}
