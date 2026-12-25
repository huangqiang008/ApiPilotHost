using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Models.Results;

/// <summary>
/// 单个流程步骤的执行结果。
/// </summary>
public sealed record CheckSnapshot(int Index, string? GroupName, string[] PointIds, string[] SourceIds);
public sealed record InputOrigin(string StepId, string? RowId, string Location, string Name,
    string Source, string? SourceStep, string? Path, string State);
public sealed record CheckGroup(string Name, int[] Indexes, int Passed, int Failed, int Pending);

public sealed class TestPilotStepResult
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<CheckSnapshot>? Checklist { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<InputOrigin>? Origins { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<CheckGroup>? AssertionGroups
    {
        get
        {
            if (Checklist == null) return null;
            var groups = new List<CheckGroup>();
            foreach (var group in Checklist.GroupBy(a => a.GroupName))
            {
                var indices = group.Select(a => a.Index).ToArray();
                var results = Assertions.Where(a => a.AssertionIndex is int i && indices.Contains(i)).ToList();
                groups.Add(new(group.Key ?? "未分组", indices, results.Count(a => a.Passed),
                    results.Count(a => !a.Passed), indices.Length - results.Count));
            }
            var extra = Assertions.Select((a, i) => (a, i)).Where(p => p.a.AssertionIndex == null).ToList();
            if (extra.Count > 0) groups.Add(new("自动检查", extra.Select(p => p.i).ToArray(),
                extra.Count(p => p.a.Passed), extra.Count(p => !p.a.Passed), 0));
            return groups;
        }
    }

    // 只在本次执行中用于遮盖服务端回显，不进入报告。
    [System.Text.Json.Serialization.JsonIgnore]
    internal string[]? SigningValues { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? LoginToken { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal string[]? RequestSecrets { get; set; }
    public bool RequestSent { get; set; }
    public string AuthRole { get; set; } = "";
    public string? DataRowId { get; set; }
    public string? DataRowName { get; set; }
    /// <summary>来源步骤标识。</summary>
    public string StepId { get; set; } = "";
    /// <summary>接口标识。</summary>
    public string ApiId { get; set; } = "";
    /// <summary>步骤名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>独立场景名称。</summary>
    public string Scenario { get; set; } = "";
    /// <summary>前置步骤失败时跳过当前场景内的后续步骤。</summary>
    public bool Skipped { get; set; }
    /// <summary>请求方法。</summary>
    public string Method { get; set; } = "";
    /// <summary>请求 URL。</summary>
    public string Url { get; set; } = "";
    /// <summary>步骤提交给 HTTP 客户端的请求参数。旧报告和未构建请求的步骤无此字段。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject? Request { get; set; }
    /// <summary>HTTP 状态码。</summary>
    public int? StatusCode { get; set; }
    /// <summary>响应耗时毫秒。</summary>
    public long ElapsedMs { get; set; }
    /// <summary>轮询时为最后一次尝试的序号。默认值为 1，判断是否实际发出请求还要结合 Skipped 和错误信息。</summary>
    public int Attempts { get; set; } = 1;
    /// <summary>响应正文（敏感字段已遮盖）。</summary>
    public JsonElement? ResponseBody { get; set; }
    /// <summary>断言结果。</summary>
    public List<TestPilotAssertionResult> Assertions { get; set; } = new List<TestPilotAssertionResult>();
    /// <summary>步骤错误信息。</summary>
    public string? Error { get; set; }
    /// <summary>步骤是否通过。</summary>
    public bool Passed { get; set; }
    /// <summary>步骤脚本或变量处理日志。</summary>
    public List<string> Logs { get; set; } = new List<string>();
}
