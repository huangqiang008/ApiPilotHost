namespace TestPilot.Api.Services.Environments;

internal sealed class EnvironmentService(IPlanningRepository store, TestPilotRunner runner, LoginTokenCache cache) : IEnvironmentService
{
    public async Task<Dictionary<string, string>> CheckSigningAsync(CheckSigningRequest input, CancellationToken ct)
    {
        // 只用样例数据，不能通过预览读取已保存的密钥、登录信息或其他环境值。
        var rule = new SigningScript(input.Script, SigningScripts.ReadNames(input.Script), "");
        if (input.NamesOnly) return rule.HeaderNames.ToDictionary(name => name, _ => "");
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://example.invalid/orders?page=1")
        {
            Content = new StringContent("""{"id":1}""", System.Text.Encoding.UTF8, "application/json")
        };
        return await SigningScripts.GenerateAsync(new("/", "demo-secret", rule), request,
            new() { ["appId"] = "demo" }, ct);
    }

    public async Task<EnvironmentDto> SaveAsync(string id, SaveEnvironmentRequest input, EnvironmentQuery query, CancellationToken cancellationToken)
    {
        var saved = await store.WriteWorkspaceAsync(query.ProjectId, workspace =>
        {
            var request = Build(id, input, query, workspace);
            var index = workspace.Environments.FindIndex(item => item.Id == id);
            if (index < 0) workspace.Environments.Add(request);
            else workspace.Environments[index] = request;
            return (workspace.ProjectId, Environment: request);
        }, cancellationToken);
        cache.Clear(saved.ProjectId, id);
        return EnvironmentDto.From(saved.Environment);
    }

    public async Task<LoginTestDto> TestLoginAsync(string id, SaveEnvironmentRequest input, EnvironmentQuery query,
        string? role, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query.ProjectId)) throw new BusinessException(FailureKind.Invalid, "请选择项目。");
        var workspace = await store.ReadPlanningAsync(ct, query.ProjectId);
        var env = Build(id, input, query, workspace);
        var login = env.Authentication?.Login;
        if (login?.Account(role) is not { } account) throw new BusinessException(FailureKind.Invalid, "请选择自动登录身份。");
        return await runner.TestLoginAsync(env, login, account, ct);
    }

    private static TestPilotEnvironment Build(string id, SaveEnvironmentRequest input, EnvironmentQuery query, TestPilotWorkspace workspace)
    {
        if (query.Revision != RevisionHash.Environment(workspace))
            throw new BusinessException(FailureKind.Conflict, "项目或环境已变化，请刷新设置并重新确认。");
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

        var previous = workspace.Environments.Find(item => item.Id == id);
        request.Signing = SigningScripts.Configure(input.Signing, previous, request);
        request.Authentication = TestPilotRunner.ConfigureAuthentication(input.Authentication, previous, request, workspace);
        return request;
    }
}
