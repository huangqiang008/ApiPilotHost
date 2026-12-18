using System.Text.Json;

namespace TestPilot.Api.Services.ApiCatalog;

/// <summary>将执行计划中的接口引用固化为可重复执行的步骤快照。</summary>
internal static class TestPilotPlanSnapshot
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { MaxDepth = 64 };

    /// <summary>补齐缺少的模型和步骤快照，保留已有定义。扫描、清空目录和保存计划时都依赖此行为。</summary>
    /// <remarks>从目录中找不到的步骤会跳过。此方法只补快照，接口是否存在由执行器校验。</remarks>
    public static void Ensure(TestPilotPlan plan, TestPilotWorkspace workspace)
    {
        var pending = plan.Steps.Where(step => step.ApiSnapshot is null && step.Kind != "manual").ToList();
        var hasModels = plan.SchemasSnapshot.ValueKind == JsonValueKind.Object && plan.SchemasSnapshot.EnumerateObject().Any();
        if (pending.Count == 0 && hasModels) return;
        var apis = pending.Count == 0 ? null : workspace.Apis.ToDictionary(api => api.Id, StringComparer.OrdinalIgnoreCase);
        var added = new List<TestPilotOperation>();
        foreach (var step in pending)
        {
            if (!apis!.TryGetValue(step.ApiId, out var api)) continue;
            step.ApiSnapshot = Clone(api);
            added.Add(step.ApiSnapshot);
        }
        if (added.Count == 0 && hasModels) return;
        plan.SchemasSnapshot = TestPilotSchemaReferences.Collect(
            hasModels ? added : plan.Steps.Select(s => s.ApiSnapshot).OfType<TestPilotOperation>(),
            workspace.Schemas, plan.SchemasSnapshot);
        foreach (var snapshot in added)
        {
            const string prefix = "#/components/schemas/";
            if (snapshot.RequestSchema is { ValueKind: JsonValueKind.Object } request &&
                request.TryGetProperty("$ref", out var reference) && reference.ValueKind == JsonValueKind.String &&
                reference.GetString() is { } name && name.StartsWith(prefix, StringComparison.Ordinal) &&
                plan.SchemasSnapshot.TryGetProperty(TestPilotSchemaReferences.Decode(name[prefix.Length..]), out var definition))
                snapshot.RequestSchema = definition.Clone();
        }
    }

    /// <summary>按工作台 JSON 格式深拷贝接口定义，避免修改目录时一并改变已保存步骤的参数和响应模型。</summary>
    public static TestPilotOperation Clone(TestPilotOperation api) =>
        JsonSerializer.Deserialize<TestPilotOperation>(JsonSerializer.SerializeToUtf8Bytes(api, Options), Options)
        ?? throw new InvalidDataException("无法创建接口步骤快照。");

    /// <summary>编辑计划时，仅当步骤标识和接口标识都未变，才沿用该步骤的原接口快照。</summary>
    public static void Inherit(TestPilotPlan incoming, TestPilotPlan existing)
    {
        if (incoming.SchemasSnapshot.ValueKind != JsonValueKind.Object || !incoming.SchemasSnapshot.EnumerateObject().Any())
            incoming.SchemasSnapshot = existing.SchemasSnapshot;
        var old = existing.Steps.ToDictionary(step => step.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var step in incoming.Steps)
        {
            if (step.ApiSnapshot is not null && !step.ApiSnapshot.Id.Equals(step.ApiId, StringComparison.OrdinalIgnoreCase))
                step.ApiSnapshot = null;
            if (old.TryGetValue(step.Id, out var previous) && step.ApiSnapshot is null &&
                previous.ApiId.Equals(step.ApiId, StringComparison.OrdinalIgnoreCase))
                step.ApiSnapshot = previous.ApiSnapshot;
        }
    }
}
