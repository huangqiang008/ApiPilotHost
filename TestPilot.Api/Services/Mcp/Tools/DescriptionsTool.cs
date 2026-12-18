using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Mcp.Tools;

internal sealed class DescriptionsTool(TestPilotDescriptionService descriptions)
{
    internal async Task<object> HandleAsync(JsonElement args, CancellationToken ct)
    {
        var action = ToolArguments.RequiredString(args, "action");
        if (action == "save") return await descriptions.SaveAsync(ToolArguments.RequiredString(args, "project_id"), ToolArguments.RequiredString(args, "api_id"), ToolArguments.RequiredString(args, "revision"), JsonNode.Parse(args.GetProperty("items").GetRawText())!.AsArray(), ct);
        if (action != "context") throw new ArgumentException("action须为context/save。");
        if (args.TryGetProperty("api_id", out var descId)) return await descriptions.GetContextAsync(descId.GetString()!, ct, args.TryGetProperty("project_id", out var pid) ? pid.GetString() : null);
        return await descriptions.PrepareAsync(null, ct);
    }
}
