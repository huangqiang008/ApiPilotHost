using System.Text.Json;

namespace TestPilot.Api.Services.Mcp.Tools;

internal sealed class ScanTool(TestPilotScans scans, IApiCatalogRepository store)
{
    internal async Task<object> HandleAsync(JsonElement args, CancellationToken ct)
    {
        var projectId = args.TryGetProperty("project_id", out _) ? ToolArguments.RequiredString(args, "project_id") : null;
        var action = ToolArguments.RequiredString(args, "action");
        if (action == "apply")
        {
            if (args.TryGetProperty("openapi", out _) || args.TryGetProperty("source_path", out _))
                throw new ArgumentException("apply 仅提交已核对的 preview_id 和目标 project_id。");
            return await scans.ApplyAsync(ToolArguments.RequiredString(args, "preview_id"), ct, projectId);
        }
        if (action != "preview") throw new ArgumentException("action须为preview/apply。");
        var source = args.TryGetProperty("source_path", out var path) ? path.GetString() : null;
        var mode = args.TryGetProperty("source_mode", out _) ? ToolArguments.RequiredString(args, "source_mode") : null;
        if (mode is not (null or "client" or "server")) throw new ArgumentException("source_mode 须为 client 或 server。");
        if (args.TryGetProperty("openapi", out var document))
        {
            if (mode == "server") throw new ArgumentException("服务器扫描不能同时提交 openapi。");
            return await scans.PrepareClientAsync(projectId, source, document, ct);
        }
        const string instruction = "请由本地智能体读取源码，传 action=preview 和 openapi（完整 OpenAPI 3 JSON 对象）。使用新版 stdio 桥接时可传 source_mode=client 和 source_path 在本地构建。";
        if (mode == "client") throw new ArgumentException(instruction);
        if (projectId != null)
        {
            var bound = await store.SourcePathAsync(ct, projectId);
            if (ProjectSource.IsClient(bound)) throw new ArgumentException(instruction);
            if (string.IsNullOrWhiteSpace(bound)) throw new ArgumentException("请先在设置中绑定该项目的源码。");
            if (source != null && !TestPilotScans.SameSource(bound, source))
                throw new ArgumentException("源码路径与指定项目的绑定不一致。");
            source = bound;
        }
        if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("请提供 project_id 或 source_path。");
        if (ProjectSource.IsClient(source)) throw new ArgumentException(instruction);
        return await scans.PrepareAsync(source, ct, projectId: projectId);
    }
}
