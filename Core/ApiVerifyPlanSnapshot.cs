using System.Text.Json;

namespace FarmPaperlessService.ApiVerify;

/// <summary>将执行计划中的接口引用固化为可重复执行的步骤快照。</summary>
internal static class ApiVerifyPlanSnapshot
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { MaxDepth = 64 };

    public static void Ensure(ApiVerifyPlan plan, ApiVerifyWorkspace workspace)
    {
        if (plan.SchemasSnapshot.ValueKind != JsonValueKind.Object || plan.SchemasSnapshot.GetRawText() == "{}")
        {
            using var document = JsonDocument.Parse(workspace.Schemas.GetRawText());
            plan.SchemasSnapshot = document.RootElement.Clone();
        }
        var apis = workspace.Apis.ToDictionary(api => api.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var step in plan.Steps)
        {
            if (step.ApiSnapshot is not null) continue;
            if (!apis.TryGetValue(step.ApiId, out var api)) continue;
            step.ApiSnapshot = Clone(api);
            if (step.ApiSnapshot.RequestSchema is { } requestSchema &&
                requestSchema.ValueKind == JsonValueKind.Object && requestSchema.TryGetProperty("$ref", out var reference))
            {
                const string prefix = "#/components/schemas/";
                var name = reference.GetString();
                if (name is not null && name.StartsWith(prefix, StringComparison.Ordinal) &&
                    workspace.Schemas.ValueKind == JsonValueKind.Object &&
                    workspace.Schemas.TryGetProperty(name[prefix.Length..], out var definition))
                    step.ApiSnapshot.RequestSchema = definition.Clone();
            }
        }
    }

    public static ApiVerifyOperation Clone(ApiVerifyOperation api) =>
        JsonSerializer.Deserialize<ApiVerifyOperation>(JsonSerializer.Serialize(api, Options), Options)
        ?? throw new InvalidDataException("无法创建接口步骤快照。");

    public static void Inherit(ApiVerifyPlan incoming, ApiVerifyPlan existing)
    {
        if (incoming.SchemasSnapshot.ValueKind != JsonValueKind.Object || incoming.SchemasSnapshot.GetRawText() == "{}")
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
