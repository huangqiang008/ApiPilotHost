namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// API 请求环境。
/// </summary>
public sealed class ApiVerifyEnvironment
{
    private static Dictionary<string, string> Normalize(Dictionary<string, string>? values)
    {
        if (values is null) return null!; // 由输入校验返回明确错误。
        if (values.Comparer == StringComparer.OrdinalIgnoreCase) return values;
        var normalized = new Dictionary<string, string>(values.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values) normalized[name] = value;
        return normalized;
    }

    /// <summary>环境标识。</summary>
    public string Id { get; set; } = "";
    /// <summary>环境名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>服务基础地址。</summary>
    public string BaseUrl { get; set; } = "";
    /// <summary>默认请求头。</summary>
    public Dictionary<string, string> Headers
    {
        get;
        set => field = Normalize(value);
    } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>可供请求步骤引用的变量。</summary>
    public Dictionary<string, string> Variables
    {
        get;
        set => field = Normalize(value);
    } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>本环境所有计划共用的角色凭据，计划只保存角色名称。</summary>
    public List<ApiVerifyRoleCredential> RoleCredentials { get; set; } = new();
}

/// <summary>角色名在环境内唯一。计划仅引用角色名，切换环境时按同名角色重新查找凭据。</summary>
public sealed class ApiVerifyRoleCredential
{
    public string Role { get; set; } = "";
    public string HeaderName { get; set; } = "token";
    /// <summary>直接拼接在 Token 前，需要分隔空格的认证方案应把空格包含在前缀中。</summary>
    public string Prefix { get; set; } = "";
    public string Token { get; set; } = "";
}
