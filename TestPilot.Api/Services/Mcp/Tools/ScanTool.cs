using System.Text.Json;

namespace TestPilot.Api.Services.Mcp.Tools;

internal sealed class ScanTool(TestPilotScans scans, IApiCatalogRepository store)
{
    internal async Task<object> HandleAsync(JsonElement args, CancellationToken ct)
    {
        if (ToolArguments.RequiredString(args, "action") == "apply") return await scans.ApplyAsync(ToolArguments.RequiredString(args, "preview_id"), ct);
        if (ToolArguments.RequiredString(args, "action") != "preview") throw new ArgumentException("action须为preview/apply。");
        var source = args.TryGetProperty("source_path", out var path) ? path.GetString() : await store.SourcePathAsync(ct);
        if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("请提供source_path或在设置中绑定项目源码。");
        return await scans.PrepareAsync(source, ct);
    }
}
