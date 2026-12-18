namespace TestPilot.Api.Services.Environments;

internal sealed class EnvironmentService(IPlanningRepository store) : IEnvironmentService
{
    public async Task<EnvironmentDto> SaveAsync(string id, SaveEnvironmentRequest input, EnvironmentQuery query, CancellationToken cancellationToken)
    {
        if (input.RoleCredentials is null || input.RoleCredentials.Any(c => c is null))
            throw new BusinessException(FailureKind.Invalid, "执行角色配置不能为null。");
        var request = new TestPilotEnvironment
        {
            Headers = input.Headers, Variables = input.Variables, BaseUrl = input.BaseUrl, Name = input.Name,
            RoleCredentials = input.RoleCredentials.Select(c => new TestPilotRoleCredential
            {
                Role = c.Role, HeaderName = c.HeaderName, Prefix = c.Prefix, Token = c.Token
            }).ToList()
        };
        if (!ContractJson.IsSafeId(id) || !Uri.TryCreate(request.BaseUrl, UriKind.Absolute, out var baseUrl) ||
            (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(baseUrl.UserInfo) ||
            !string.IsNullOrEmpty(baseUrl.Query) || !string.IsNullOrEmpty(baseUrl.Fragment))
            throw new BusinessException(FailureKind.Invalid, "环境 ID 或 HTTP(S) 基础地址无效。");
        if (request.Headers is null || request.Variables is null) throw new BusinessException(FailureKind.Invalid, "环境头和变量不能为null。");
        var credentialErrors = TestPilotRoleCredentials.CheckConfiguration(request);
        if (credentialErrors.Count > 0) throw new BusinessException(FailureKind.Invalid, string.Join("；", credentialErrors));
        if (request.Headers.Count > 80 || request.Variables.Count > 200 ||
            request.Headers.Any(pair => pair.Key.Length > 128 || pair.Value is null || pair.Value.Length > 8000) ||
            request.Variables.Any(pair => pair.Key.Length > 128 || pair.Value is null || pair.Value.Length > 8000))
            throw new BusinessException(FailureKind.Invalid, "环境头或变量的数量、名称或值超出限制。");

        request.Id = id;
        request.Name = (request.Name ?? "").Trim();
        request.BaseUrl = baseUrl.AbsoluteUri.TrimEnd('/');

        await store.WriteAsync(state =>
        {
            if (state.ActiveProjectId != query.ProjectId || query.Revision != RevisionHash.Environment(state.Workspace)) 
                throw new BusinessException(FailureKind.Conflict, "项目或环境已变化，请刷新设置并重新确认。");
            // 按 ID 替换整个环境。页面保存时要一并提交公共头、变量和角色列表，缺失字段不会从旧记录自动合并。
            var index = state.Workspace.Environments.FindIndex(item => item.Id == id);
            if (index < 0) state.Workspace.Environments.Add(request);
            else state.Workspace.Environments[index] = request;
            return true;
        }, cancellationToken);
        return EnvironmentDto.From(request);
    }
}
