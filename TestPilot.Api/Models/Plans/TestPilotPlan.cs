using System.Text.Json;

namespace TestPilot.Api.Models.Plans;

/// <summary>
/// 可保存和重复执行的 API 业务流程。
/// </summary>
public sealed class TestPilotPlan
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? IdentityConfirmation { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ProfileBinding? Profile { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SetupTemplate? SetupTemplate { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TemplateCopy? TemplateCopy { get; set; }


    internal TestPilotPlan WithParameters(List<TestPilotPlanParameter> parameters)
    {
        var copy = (TestPilotPlan)MemberwiseClone();
        copy.Parameters = parameters;
        return copy;
    }

    internal TestPilotPlan WithoutFileContents()
    {
        var copy = (TestPilotPlan)MemberwiseClone();
        copy.IdentityConfirmation = null;
        copy.Parameters = Parameters.Select(p => p.WithoutFileContents()).ToList();
        return copy;
    }

    /// <summary>执行计划标识。</summary>
    public string Id { get; set; } = "";
    /// <summary>执行计划名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>基于项目业务和风险识别的测试大分类，不限定固定目录。</summary>
    public string Category { get; set; } = "";
    /// <summary>业务需求和执行注意事项。</summary>
    public string Description { get; set; } = "";
    /// <summary>执行环境标识。</summary>
    public string EnvironmentId { get; set; } = "";
    /// <summary>用户后续填写的场景参数，null 表示待补；JSON 值保留原始类型。</summary>
    public List<TestPilotPlanParameter> Parameters { get; set; } = new();
    /// <summary>非空数据组必须显式指定版本。旧行只读，不能隐式升级。</summary>
    public int? DataRowsVersion { get; set; }
    public List<PointCheck> Checks { get; set; } = [];
    public List<TestPilotDataRow> DataRows { get; set; } = new();
    /// <summary>按顺序执行的步骤。</summary>
    public List<TestPilotStep> Steps { get; set; } = new List<TestPilotStep>();
    /// <summary>计划创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>计划更新时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>计划生成来源。</summary>
    public string Source { get; set; } = "manual";
    /// <summary>关联同一项目中的生成记录。历史手工计划可以没有此关联。</summary>
    public string? GenerationId { get; set; }
    /// <summary>本计划的业务预期和证据引用。待确认项未解决时，即使参数齐全也不能启动。</summary>
    public TestPilotPlanDesign? Design { get; set; }
    /// <summary>计划引用的接口发生变化，复查前阻止执行，原步骤快照仍保留。</summary>
    public bool NeedsReview { get; set; }
    /// <summary>触发本次复查的接口标识。</summary>
    public List<string> ReviewReasons { get; set; } = new();
    /// <summary>场景与接口覆盖清单；未覆盖项必须说明原因。</summary>
    public List<TestPilotCoverage> Coverage { get; set; } = new();
    /// <summary>保存计划时的 OpenAPI schema 快照，保证旧步骤校验不受目录更新影响。</summary>
    public JsonElement SchemasSnapshot { get; set; } = JsonSerializer.SerializeToElement(new { });
}
