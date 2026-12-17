using System.Text.Json;

namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// 从 OpenAPI 读取的接口定义。
/// </summary>
public sealed class ApiVerifyOperation
{
    /// <summary>稳定接口标识，格式为 HTTP 方法和 OpenAPI 路径。</summary>
    public string Id { get; set; } = "";
    /// <summary>接口显示名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>接口分组。</summary>
    public string Group { get; set; } = "";
    /// <summary>HTTP 方法。</summary>
    public string Method { get; set; } = "GET";
    /// <summary>OpenAPI 路径。</summary>
    public string Path { get; set; } = "/";
    /// <summary>接口说明。</summary>
    public string Description { get; set; } = "";
    /// <summary>供用户补充的业务说明。</summary>
    public string Notes { get; set; } = "";
    /// <summary>用户定义的检索标签。</summary>
    public List<string> Tags { get; set; } = new List<string>();
    /// <summary>OpenAPI operationId。</summary>
    public string OperationId { get; set; } = "";
    /// <summary>接口参数。</summary>
    public List<ApiVerifyParameter> Parameters { get; set; } = new List<ApiVerifyParameter>();
    /// <summary>未记录此标志的历史快照按可选请求体处理。</summary>
    public bool RequestBodyRequired { get; set; }
    /// <summary>请求体媒体类型。</summary>
    public string? RequestContentType { get; set; }
    /// <summary>请求体 schema。</summary>
    public JsonElement? RequestSchema { get; set; }
    /// <summary>响应定义。</summary>
    public JsonElement Responses { get; set; } = JsonSerializer.SerializeToElement(new { });
    /// <summary>该接口的安全定义。</summary>
    public JsonElement Security { get; set; } = JsonSerializer.SerializeToElement(Array.Empty<object>());
    /// <summary>OpenAPI 同步时间。</summary>
    public DateTimeOffset SyncedAt { get; set; }
}

/// <summary>
/// 接口级路径、查询、请求头或 Cookie 参数。
/// </summary>
public sealed class ApiVerifyParameter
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

/// <summary>一次扫描相对于原目录的差异。前三个列表存放接口 ID，AffectedPlans 存放需复查的计划 ID。</summary>
public sealed class ApiVerifyScanChanges
{
    public DateTimeOffset ScannedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<string> Added { get; set; } = new();
    public List<string> Changed { get; set; } = new();
    public List<string> Removed { get; set; } = new();
    public List<string> AffectedPlans { get; set; } = new();
}
