using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

/// <summary>一次生成的范围及缺口快照，不维护正式测试用例。</summary>
public sealed class ApiVerifyGeneration
{
    public string Id { get; set; } = "";
    public string Mode { get; set; } = "selfTest";
    public string Goal { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<ApiVerifyTestSource> Sources { get; set; } = new();
    public List<ApiVerifyGenerationGap> Gaps { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ApiVerifyTestSource
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Location { get; set; } = "";
    public string Version { get; set; } = "";
    public string Excerpt { get; set; } = "";
}

public sealed class ApiVerifyGenerationGap
{
    public string Scenario { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Impact { get; set; } = "";
}

/// <summary>执行计划的业务摘要及依据；未确定的业务预期阻止执行。</summary>
public sealed class ApiVerifyPlanDesign
{
    public string Scenario { get; set; } = "";
    public string Preconditions { get; set; } = "";
    public string Operations { get; set; } = "";
    public string ExpectedResult { get; set; } = "";
    public string Basis { get; set; } = "";
    public List<string> SourceIds { get; set; } = new();
    public List<string> PendingConfirmations { get; set; } = new();
}

internal static class ApiVerifyGenerationPolicy
{
    internal static string ResolveMode(string? mode, bool hasCases)
    {
        if (mode is null or "auto") return hasCases ? "testCases" : "selfTest";
        if (mode is not ("selfTest" or "testCases")) throw new ArgumentException("generation_mode须为auto/selfTest/testCases。");
        if (mode == "testCases" && !hasCases) throw new ArgumentException("已有用例模式需要test_cases或test_case_files；没有正式用例请选择selfTest。");
        return mode;
    }

    internal static void Validate(ApiVerifyGeneration generation)
    {
        if (generation.Mode is not ("selfTest" or "testCases")) throw new ArgumentException("生成记录mode须为selfTest/testCases。");
        Text(generation.Goal, "生成目标", 4000); Text(generation.Summary, "范围摘要", 8000);
        if (generation.Sources is null || generation.Sources.Count is < 1 or > 100 || generation.Sources.Any(s => s is null) ||
            generation.Gaps is null || generation.Gaps.Count > 200 || generation.Gaps.Any(g => g is null)) throw new ArgumentException("生成依据须为1–100条，缺口最多200条。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in generation.Sources)
        {
            Text(source.Id, "来源ID", 100); Text(source.Location, "来源位置", 2000); Text(source.Excerpt, "依据摘录", 4000);
            if (source.Version is null || source.Version.Length > 200) throw new ArgumentException("来源版本最长200字。");
            if (!ids.Add(source.Id) || source.Kind is not ("requirement" or "design" or "testCase" or "contract" or "sourceCode")) throw new ArgumentException("来源ID重复或kind无效。");
        }
        if (generation.Mode == "testCases" && !generation.Sources.Any(s => s.Kind == "testCase")) throw new ArgumentException("已有用例模式须保留testCase来源（用例编号/位置及版本）。");
        foreach (var gap in generation.Gaps) { Text(gap.Scenario, "缺口场景", 500); Text(gap.Reason, "缺口原因", 2000); Text(gap.Impact, "缺口影响", 2000); }
    }

    internal static void ValidateDesign(ApiVerifyPlan plan, ApiVerifyGeneration? generation)
    {
        var design = plan.Design;
        if (design is null)
        {
            if (generation is not null) throw new ArgumentException("本轮生成的每条计划须提供design业务摘要。");
            return; // 旧计划仍可维护和执行。
        }
        if (generation is null) throw new ArgumentException("design需要关联有效的生成记录。");
        Text(design.Scenario, "场景", 500); Text(design.Preconditions, "前置条件", 4000);
        Text(design.Operations, "关键业务操作", 8000); Text(design.ExpectedResult, "预期结果", 4000);
        if (design.Basis is not ("requirement" or "design" or "testCase" or "contract" or "implementation")) throw new ArgumentException("design.basis无效。");
        if (design.SourceIds is null || design.SourceIds.Count is < 1 or > 100 || design.SourceIds.Distinct().Count() != design.SourceIds.Count ||
            design.SourceIds.Any(id => !generation.Sources.Any(s => s.Id == id))) throw new ArgumentException("design.sourceIds须关联本轮有效且不重复的来源ID。");
        var sources = generation.Sources.Where(s => design.SourceIds.Contains(s.Id)).ToList();
        if (generation.Mode == "testCases" && !sources.Any(s => s.Kind == "testCase")) throw new ArgumentException("已有用例模式的每条计划须关联原始testCase来源。");
        var kind = design.Basis == "implementation" ? "sourceCode" : design.Basis;
        if (!sources.Any(s => s.Kind == kind)) throw new ArgumentException("预期依据类型与所关联来源不一致。");
        if (design.PendingConfirmations is null || design.PendingConfirmations.Count > 30) throw new ArgumentException("待确认事项最多30条。");
        foreach (var pending in design.PendingConfirmations) Text(pending, "待确认事项", 1000);
    }

    private static void Text(string? text, string label, int max)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > max) throw new ArgumentException($"{label}须为1–{max}字。");
    }

    internal static JsonNode GenerationSchema() => JsonNode.Parse("""
        {"type":"object","properties":{
          "mode":{"type":"string","enum":["selfTest","testCases"]},
          "goal":{"type":"string","minLength":1,"maxLength":4000},
          "summary":{"type":"string","minLength":1,"maxLength":8000},
          "sources":{"type":"array","minItems":1,"maxItems":100,"items":{"type":"object","properties":{
            "id":{"type":"string"},"kind":{"type":"string","enum":["requirement","design","testCase","contract","sourceCode"]},
            "location":{"type":"string"},"version":{"type":"string"},"excerpt":{"type":"string"}
          },"required":["id","kind","location","excerpt"],"additionalProperties":false}},
          "gaps":{"type":"array","maxItems":200,"items":{"type":"object","properties":{
            "scenario":{"type":"string"},"reason":{"type":"string"},"impact":{"type":"string"}
          },"required":["scenario","reason","impact"],"additionalProperties":false}}
        },"required":["mode","goal","summary","sources","gaps"],"additionalProperties":false}
        """)!;

    internal static JsonNode DesignSchema() => JsonNode.Parse("""
        {"type":"object","properties":{
          "scenario":{"type":"string"},"preconditions":{"type":"string"},"operations":{"type":"string"},"expectedResult":{"type":"string"},
          "basis":{"type":"string","enum":["requirement","design","testCase","contract","implementation"]},
          "sourceIds":{"type":"array","minItems":1,"maxItems":100,"items":{"type":"string"}},
          "pendingConfirmations":{"type":"array","maxItems":30,"items":{"type":"string"}}
        },"required":["scenario","preconditions","operations","expectedResult","basis","sourceIds","pendingConfirmations"],"additionalProperties":false}
        """)!;
}
