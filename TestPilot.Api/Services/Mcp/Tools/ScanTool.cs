using System.Text.Json;

namespace TestPilot.Api.Services.Mcp.Tools;

internal sealed class ScanTool(TestPilotScans scans, IApiCatalogRepository store)
{
    internal async Task<object> HandleAsync(JsonElement args, CancellationToken ct)
    {
        var projectId = args.TryGetProperty("project_id", out _) ? ToolArguments.RequiredString(args, "project_id") : null;
        var action = ToolArguments.RequiredString(args, "action");
        if (action == "apply")
            return await scans.ApplyAsync(ToolArguments.RequiredString(args, "preview_id"), ct, projectId);
        if (action != "preview") throw new ArgumentException("action须为preview/apply。");
        var source = args.TryGetProperty("source_path", out var path) ? path.GetString() : null;
        if (projectId != null)
        {
            var bound = await store.SourcePathAsync(ct, projectId);
            if (string.IsNullOrWhiteSpace(bound)) throw new ArgumentException("请先在设置中绑定该项目的源码。");
            if (source != null && !TestPilotScans.SameSource(bound, source))
                throw new ArgumentException("源码路径与指定项目的绑定不一致。");
            source = bound;
        }
        if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("请提供 project_id 或 source_path。");
        return await scans.PrepareAsync(source, ct, projectId: projectId);
    }
}
