using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

/// <summary>旧版数据行生成请求，包含生成目的和期望的候选行数。</summary>
public sealed class ApiVerifyGenerateDataRequest
{
    public string Goal { get; set; } = "";
    public int Count { get; set; } = 6;
}

/// <summary>旧版数据行保存请求，通过项目和计划版本关联读取时的模板。</summary>
public sealed class ApiVerifySaveDataRequest
{
    public string ProjectId { get; set; } = "";
    public string Revision { get; set; } = "";
    public List<ApiVerifyDataRow> DataRows { get; set; } = new();
}

public sealed partial class ApiVerifyController
{
    // 旧版数据行生成与保存入口已在 ApiVerifyLocalOnlyAttribute 中撤下。当前 MCP 对不同输入生成独立计划。
    internal const string DataInstructions = """
        基于给定计划模板、接口契约和源码/测例生成代表性测试数据，只返回 {"dataRows":[...]}。
        每行包含 id、name、enabled:true、evidence、values（已声明参数名到JSON值）、allowInvalidInputSteps（步骤ID数组）。
        values覆盖公共参数，未列出的参数继承原值，null表示待用户补值。不要读取、猜测或生成真实token、账号和文件地址；已有接口可创建的ID应保留原步骤提取，不以手填或编造数据代替。
        每行必须说明源码文件/方法/校验分支或测例原文依据。合法枚举、长度和数值边界只能按证据生成，不编造业务规则；预期来自已确认契约，不从实际响应倒推。
        复用原步骤，不能增加参数、改写步骤或虚构参数名。预期差异通过模板中 assertions.expected 已引用的参数提供；固定预期的模板只生成与其预期兼容的数据。
        故意非法输入只能在 allowInvalidInputSteps 指定相应步骤，且模板必须有明确失败断言（可参数化）；null总是待补，发送JSON null/缺字段负例使用已声明的对象参数。普通数据不放宽校验。
        所需真实资源、未知预期保留null并在evidence说明，不能删除业务逻辑；没有依据的组合不要凑数。每行变量独立，数据准备和清理沿用完整流程。最多50行，启用行展开最多1000步。
        返回结果只是待检查的设计，不执行任何请求、不声称已验证。AI依据须人工核验。
        """;

    private static object DataRowsSchema() => new
    {
        type = "array",
        maxItems = 50,
        items = new
        {
            type = "object",
            properties = new
            {
                id = new { type = "string", maxLength = 100 },
                name = new { type = "string", maxLength = 120 },
                enabled = new { type = "boolean" },
                evidence = new { type = "string", maxLength = 2000 },
                values = new { type = "object", additionalProperties = true, description = "仅覆盖已声明参数；省略继承公共值，null待补。预期也用参数引用" },
                allowInvalidInputSteps = new { type = "array", items = new { type = "string" }, description = "本行明确的非法输入步骤ID，仍须有确定的失败断言" }
            },
            required = new[] { "id", "name", "evidence", "values" },
            additionalProperties = false
        }
    };

    private static string DataRevision(ApiVerifyProject project, ApiVerifyPlan plan) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { plan, project.SourcePath, project.Workspace.Apis, project.Workspace.Schemas }, JsonOptions)));

    private async Task<object> DataContextAsync(string planId, ApiVerifyGenerateDataRequest request, CancellationToken ct)
    {
        if (request.Count is < 1 or > 50 || request.Goal is null || request.Goal.Length > 6000) throw new ArgumentException("数据行数量须为1–50，目标最多6000字。");
        var project = await store.ReadAsync(s => s.Projects.First(p => p.Id == s.ActiveProjectId), ct);
        var plan = project.Workspace.Plans.FirstOrDefault(p => p.Id == planId) ?? throw new KeyNotFoundException("计划不存在。");
        if (plan.Parameters.Count == 0) throw new ArgumentException("请先声明场景参数并在请求及预期中引用，或通过AI生成带参数和数据行的新计划。");
        var apis = plan.Steps.Where(s => s.Kind != "manual").Select(s => s.ApiSnapshot ?? project.Workspace.Apis.First(a => a.Id == s.ApiId)).DistinctBy(a => a.Id).ToList();
        ApiVerifyPlanContext.Context? source = null;
        if (!string.IsNullOrWhiteSpace(project.SourcePath)) source = ApiVerifyPlanContext.Read(new() { PreferSourceCode = true }, project.SourcePath, apis,
            plan.SchemasSnapshot.GetRawText() == "{}" ? project.Workspace.Schemas : plan.SchemasSnapshot);
        var revision = DataRevision(project, plan);
        // 不向模型发送公共参数和已有数据值，也不发送环境凭据。
        var safe = JsonSerializer.Deserialize<ApiVerifyPlan>(JsonSerializer.Serialize(plan, JsonOptions), JsonOptions)!;
        safe.DataRows.Clear();
        foreach (var parameter in safe.Parameters) parameter.Value = null;
        void Scrub(JsonNode? node)
        {
            if (node is JsonArray array) { foreach (var item in array) Scrub(item); return; }
            if (node is not JsonObject obj) return;
            foreach (var key in obj.Select(p => p.Key).ToList())
                if (System.Text.RegularExpressions.Regex.IsMatch(key, "password|secret|token|authorization|api.?key|base64", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    if (obj[key] is not JsonValue template || !template.TryGetValue<string>(out var text) || !text.Contains("{{", StringComparison.Ordinal)) obj[key] = null;
                }
                else Scrub(obj[key]);
        }
        foreach (var step in safe.Steps)
        {
            foreach (var key in new[] { "headers", "cookies", "auth" })
                if (step.Input[key] is JsonObject values)
                    foreach (var name in values.Select(p => p.Key).ToList())
                        if (values[name] is not JsonValue text || !text.TryGetValue<string>(out var value) || !value.Contains("{{", StringComparison.Ordinal)) values[name] = null;
            Scrub(step.Input["body"]);
            Scrub(step.Input["query"]);
        }
        return new
        {
            mode = "client_ai",
            completed = false,
            projectId = project.Id,
            planId,
            revision,
            request.Goal,
            request.Count,
            instructions = DataInstructions,
            plan = safe,
            source?.Basis,
            source?.Sources,
            source?.TestCases,
            outputSchema = new { dataRows = DataRowsSchema() }
        };
    }

    /// <summary>旧版数据行上下文入口，当前返回 410。</summary>
    [HttpPost("plans/{id}/data-context")]
    public async Task<IActionResult> GetDataContext(string id, [FromBody] ApiVerifyGenerateDataRequest request, CancellationToken ct)
    {
        try { return Ok(await DataContextAsync(id, request, ct)); }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException) { return BadRequest(new { error = e.Message }); }
    }

    /// <summary>旧版数据行生成入口，当前返回 410。原流程生成候选值后只校验，不直接写入。</summary>
    [HttpPost("plans/{id}/generate-data")]
    public async Task<IActionResult> GenerateData(string id, [FromBody] ApiVerifyGenerateDataRequest request, CancellationToken ct)
    {
        try
        {
            var context = JsonSerializer.SerializeToElement(await DataContextAsync(id, request, ct), JsonOptions);
            var rows = await ai.GenerateDataRowsAsync(context, ct);
            var projectId = context.GetProperty("projectId").GetString()!;
            var revision = context.GetProperty("revision").GetString()!;
            await CheckDataCandidateAsync(projectId, id, revision, rows, ct);
            return Ok(new { projectId, planId = id, revision, dataRows = rows, completed = false });
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or JsonException or HttpRequestException)
        { return BadRequest(new { error = e.Message }); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return StatusCode(504, new { error = "AI生成数据超时，请重试。" }); }
    }

    private async Task CheckDataCandidateAsync(string projectId, string id, string revision, List<ApiVerifyDataRow> rows, CancellationToken ct)
    {
        await store.ReadAsync(s =>
        {
            var project = s.Projects.FirstOrDefault(p => p.Id == projectId) ?? throw new KeyNotFoundException("项目不存在。");
            var plan = project.Workspace.Plans.FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("计划不存在。");
            CheckDataCandidate(project, plan, revision, rows); return true;
        }, ct);
    }

    /// <summary>先核对生成前的版本，再将候选数据行装入计划副本做存储校验，避免预览阶段修改已有计划。</summary>
    private static void CheckDataCandidate(ApiVerifyProject project, ApiVerifyPlan plan, string revision, List<ApiVerifyDataRow> rows)
    {
        if (revision != DataRevision(project, plan)) throw new InvalidOperationException("生成期间计划或接口已变化，请重新获取数据上下文。");
        if (rows is null || rows.Count == 0) throw new ArgumentException("至少提供一行测试数据；清空数据行请使用计划编辑器。");
        var candidate = JsonSerializer.Deserialize<ApiVerifyPlan>(JsonSerializer.Serialize(plan, JsonOptions), JsonOptions)!;
        candidate.DataRows = rows;
        var errors = ApiVerifyRunner.ValidateForStorage(candidate, project.Workspace);
        if (errors.Count > 0) throw new ArgumentException(string.Join("；", errors));
    }

    /// <summary>旧版数据行保存入口，当前返回 410。原流程先核对模板版本，再替换整组数据行。</summary>
    [HttpPut("plans/{id}/data-rows")]
    [RequestSizeLimit(8_000_000)]
    public async Task<IActionResult> SaveDataRows(string id, [FromBody] ApiVerifySaveDataRequest request, CancellationToken ct)
    {
        try
        {
            var saved = await store.WriteAsync(s =>
            {
                var project = s.Projects.FirstOrDefault(p => p.Id == request.ProjectId) ?? throw new KeyNotFoundException("项目不存在。");
                var plan = project.Workspace.Plans.FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("计划不存在。");
                CheckDataCandidate(project, plan, request.Revision, request.DataRows);
                plan.DataRows = request.DataRows; plan.UpdatedAt = DateTimeOffset.UtcNow; return plan;
            }, ct);
            return Ok(saved);
        }
        catch (KeyNotFoundException) { return NotFound(); }
        catch (ArgumentException e) { return BadRequest(new { error = e.Message }); }
        catch (InvalidOperationException e) { return Conflict(new { error = e.Message }); }
    }
}
