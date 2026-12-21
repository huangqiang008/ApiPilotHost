namespace TestPilot.Api.Models.Environments;

/// <summary>
/// API 请求环境。
/// </summary>
public sealed class TestPilotEnvironment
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
    public List<TestPilotRoleCredential> RoleCredentials { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RequestSigning? Signing { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EnvironmentAuth? Authentication { get; set; }
}

/// <summary>仅参与服务端环境快照和版本计算。密钥不能进入模板变量或返回给客户端。</summary>
public sealed record RequestSigning(string PathPrefix, string Secret,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    SigningScript? Script = null)
{
    // 旧库只有路径和密钥，缺少脚本时继续采用原来的云库协议。
    internal SigningScript Rule => Script ?? SigningScripts.Legacy;
    internal bool Generates(string name) => Rule.HeaderNames.Contains(name, StringComparer.OrdinalIgnoreCase);
}

public sealed record SigningScript(string Source, string[] HeaderNames, string ExcludedSuffix);
