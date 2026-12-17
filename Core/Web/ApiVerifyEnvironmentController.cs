using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    /// <summary>
    /// 创建或更新一个测试环境。
    /// </summary>
    [HttpPut("environments/{id}")]
    public async Task<IActionResult> UpsertEnvironment(string id, [FromBody] ApiVerifyEnvironment request, CancellationToken cancellationToken,
        [FromQuery] string? projectId = null, [FromQuery] string? revision = null)
    {
        if (!SafeIdPattern(id) || !Uri.TryCreate(request.BaseUrl, UriKind.Absolute, out var baseUrl) ||
            (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(baseUrl.UserInfo) ||
            !string.IsNullOrEmpty(baseUrl.Query) || !string.IsNullOrEmpty(baseUrl.Fragment))
            return BadRequest(new { error = "环境 ID 或 HTTP(S) 基础地址无效。" });
        if (request.Headers is null || request.Variables is null) return BadRequest(new { error = "环境头和变量不能为null。" });
        var credentialErrors = ApiVerifyRoleCredentials.CheckConfiguration(request);
        if (credentialErrors.Count > 0) return BadRequest(new { error = string.Join("；", credentialErrors) });
        if (request.Headers.Count > 80 || request.Variables.Count > 200 ||
            request.Headers.Any(pair => pair.Key.Length > 128 || pair.Value is null || pair.Value.Length > 8000) ||
            request.Variables.Any(pair => pair.Key.Length > 128 || pair.Value is null || pair.Value.Length > 8000))
            return BadRequest(new { error = "环境头或变量的数量、名称或值超出限制。" });

        request.Id = id;
        request.Name = (request.Name ?? "").Trim();
        request.BaseUrl = baseUrl.AbsoluteUri.TrimEnd('/');

        var saved = await store.WriteAsync(state =>
        {
            if (state.ActiveProjectId != projectId || revision != PreparationEnvironmentRevision(state.Workspace)) return false;
            // 按 ID 替换整个环境。页面保存时要一并提交公共头、变量和角色列表，缺失字段不会从旧记录自动合并。
            var index = state.Workspace.Environments.FindIndex(item => item.Id == id);
            if (index < 0) state.Workspace.Environments.Add(request);
            else state.Workspace.Environments[index] = request;
            return true;
        }, cancellationToken, shouldCommit: ok => ok);
        return saved ? Ok(request) : Conflict(new { error = "项目或环境已变化，请刷新设置并重新确认。" });
    }
}
