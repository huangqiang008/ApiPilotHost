using System.Text.Json;

namespace TestPilot.Api.Models.ApiCatalog;

/// <summary>
/// 接口级路径、查询、请求头或 Cookie 参数。
/// </summary>
public sealed class TestPilotParameter
{
    /// <summary>参数名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>参数位置。</summary>
    public string In { get; set; } = "query";
    /// <summary>是否必填。</summary>
    public bool Required { get; set; }
    /// <summary>参数说明。</summary>
    public string Description { get; set; } = "";
    /// <summary>参数 schema。</summary>
    public JsonElement? Schema { get; set; }
}
