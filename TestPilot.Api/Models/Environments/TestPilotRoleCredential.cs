namespace TestPilot.Api.Models.Environments;

/// <summary>角色名在环境内唯一。计划仅引用角色名，切换环境时按同名角色重新查找凭据。</summary>
public sealed class TestPilotRoleCredential
{
    public string Role { get; set; } = "";
    public string HeaderName { get; set; } = "token";
    /// <summary>直接拼接在 Token 前，需要分隔空格的认证方案应把空格包含在前缀中。</summary>
    public string Prefix { get; set; } = "";
    public string Token { get; set; } = "";
}
