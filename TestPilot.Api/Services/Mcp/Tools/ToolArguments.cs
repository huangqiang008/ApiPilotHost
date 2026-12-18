using System.Text.Json;

namespace TestPilot.Api.Services.Mcp.Tools;

internal static class ToolArguments
{
    internal static string RequiredString(JsonElement arguments, string name)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new ArgumentException($"必须提供 {name}。");
        var result = value.GetString() ?? "";
        if (string.IsNullOrWhiteSpace(result) || result.Length > 160) throw new ArgumentException($"{name} 长度无效。");
        return result;
    }
}
