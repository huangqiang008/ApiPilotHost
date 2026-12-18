using System.Text.Json;

namespace TestPilot.Api.Services.Mcp.Tools;

internal sealed class GetApisTool(IApiCatalogRepository store)
{
    internal async Task<object> HandleAsync(JsonElement args, CancellationToken ct)
    {
        var projectId = ToolArguments.RequiredString(args, "project_id");
        if (args.TryGetProperty("api_id", out var apiId)) return await store.ReadApiAsync(apiId.GetString()!, ct, projectId) ?? throw new KeyNotFoundException("接口不存在。");
        var keyword = args.TryGetProperty("keyword", out var kw) ? kw.GetString() : null;
        var group = args.TryGetProperty("group", out var g) ? g.GetString() : null;
        var offset = args.TryGetProperty("offset", out var o) ? o.GetInt32() : 0;
        var limit = args.TryGetProperty("limit", out var l) ? l.GetInt32() : 100;
        if (offset < 0 || limit is < 1 or > 200) throw new ArgumentException("offset>=0，limit为1–200。");

        var apis = (await store.ReadApisAsync(ct, projectId))
            .Where(a => string.IsNullOrWhiteSpace(group) || a.Group.Contains(group, StringComparison.OrdinalIgnoreCase))
            .Where(a => string.IsNullOrWhiteSpace(keyword) ||
                (a.Name + a.Path + a.Description + a.Notes).Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new ApiPageDto(apis.Count, offset, limit, apis.Skip(offset).Take(limit)
            .Select(a => new ApiSummaryDto(a.Id, a.Name, a.Method, a.Path, a.Group, a.Description)));
    }
}
