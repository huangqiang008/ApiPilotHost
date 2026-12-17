using System.Text.Json;
using System.Text.Json.Nodes;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    /// <summary>分派已公开的工具。查询、设计和校验路径不会自动启动业务计划，执行入口返回后台任务 ID。</summary>
    private async Task<object?> CompactToolAsync(string name, JsonElement args, CancellationToken ct)
    {
        switch (name)
        {
            case "apiverify_scan_apis":
                var scans = HttpContext.RequestServices.GetRequiredService<ApiVerifyScans>();
                if (RequiredString(args, "action") == "apply") return await scans.ApplyAsync(RequiredString(args, "preview_id"), ct);
                if (RequiredString(args, "action") != "preview") throw new ArgumentException("action须为preview/apply。");
                var source = args.TryGetProperty("source_path", out var path) ? path.GetString() : await store.SourcePathAsync(ct);
                if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("请提供source_path或在设置中绑定项目源码。");
                return await scans.PrepareAsync(source, ct);
            case "apiverify_get_apis":
                if (args.TryGetProperty("api_id", out var apiId)) return await GetApiDetailAsync(apiId.GetString()!, ct) ?? throw new KeyNotFoundException("接口不存在。");
                var keyword = args.TryGetProperty("keyword", out var kw) ? kw.GetString() : null;
                var group = args.TryGetProperty("group", out var g) ? g.GetString() : null;
                var offset = args.TryGetProperty("offset", out var o) ? o.GetInt32() : 0;
                var limit = args.TryGetProperty("limit", out var l) ? l.GetInt32() : 100;
                if (offset < 0 || limit is < 1 or > 200) throw new ArgumentException("offset>=0，limit为1–200。");
                {
                    var apis = (await store.ReadApisAsync(ct)).Where(a => (string.IsNullOrWhiteSpace(group) || a.Group.Contains(group, StringComparison.OrdinalIgnoreCase)) && (string.IsNullOrWhiteSpace(keyword) || (a.Name + a.Path + a.Description + a.Notes).Contains(keyword, StringComparison.OrdinalIgnoreCase))).ToList();
                    return new { total = apis.Count, offset, limit, apis = apis.Skip(offset).Take(limit).Select(a => new { a.Id, a.Name, a.Method, a.Path, a.Group, a.Description }) };
                }
            case "apiverify_complete_descriptions":
                var action = RequiredString(args, "action");
                if (action == "save") return await descriptions.SaveAsync(RequiredString(args, "project_id"), RequiredString(args, "api_id"), RequiredString(args, "revision"), JsonNode.Parse(args.GetProperty("items").GetRawText())!.AsArray(), ct);
                if (action != "context") throw new ArgumentException("action须为context/save。");
                if (args.TryGetProperty("api_id", out var descId)) return await descriptions.GetContextAsync(descId.GetString()!, ct, args.TryGetProperty("project_id", out var pid) ? pid.GetString() : null);
                return await descriptions.PrepareAsync(null, ct);
            case "apiverify_get_plan_context": return await CompactContextAsync(args, ct);
            case "apiverify_save_plans": return await CompactSaveAsync(args, ct);
            case "apiverify_validate_plan": return await ValidateCurrentPlanAsync(RequiredString(args, "plan_id"), ct) ?? throw new KeyNotFoundException("计划不存在。");
            case "apiverify_execute_plan":
                var execution = await HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>().StartAsync(new() { TargetId = RequiredString(args, "plan_id"),
                    ProjectId = RequiredString(args, "project_id"), Revision = RequiredString(args, "revision") }, ct);
                return new { executionId = execution.Id, execution.Status, execution.Name };
            case "apiverify_execution":
                var executionAction = RequiredString(args, "action");
                var service = HttpContext.RequestServices.GetRequiredService<ApiVerifyExecutions>();
                if (executionAction == "stop")
                {
                    var id = RequiredString(args, "execution_id");
                    var stopped = await service.StopAsync(id, ct);
                    return new { stopped, status = stopped ? "stopping" : (await service.GetAsync(id, ct))?.Status ?? "not_found" };
                }
                if (executionAction != "get") throw new ArgumentException("action须为get/stop。");
                if (args.TryGetProperty("execution_id", out var eid)) return await service.GetAsync(eid.GetString()!, ct) ?? throw new KeyNotFoundException("任务不存在。");
                return await GetRunToolAsync(RequiredString(args, "run_id"), ct);
            default: throw new ArgumentException("当前版本不支持此MCP工具，请刷新工具列表；当前仅提供8个工具。");
        }
    }

    private static string RequiredString(JsonElement arguments, string name)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"必须提供 {name}。");
        var result = value.GetString() ?? "";
        if (result.Length is < 1 or > 160) throw new ArgumentException($"{name} 长度无效。");
        return result;
    }

    private Task<ApiVerifyOperation?> GetApiDetailAsync(string id, CancellationToken cancellationToken) =>
        store.ReadApiAsync(id, cancellationToken);

    private async Task<ApiVerifyRun> GetRunToolAsync(string runId, CancellationToken cancellationToken) =>
        await store.ReadRunAsync(runId, cancellationToken)
        ?? throw new KeyNotFoundException("执行记录不存在或已清理。");
}
