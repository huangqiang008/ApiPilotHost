using System.Text;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    private sealed class LoginFailure(string message) : Exception(message);

    internal async Task<LoginTestDto> TestLoginAsync(TestPilotEnvironment env, LoginSettings login, LoginAccount account, CancellationToken ct)
    {
        try
        {
            // 显式测试始终向登录接口发送一次请求，不保存草稿和令牌。
            await LoginAsync(env, login, account, ct);
            loginCache.Clear(login.ProjectId, env.Id);
            return new(true, "登录成功，已提取 Token。");
        }
        catch (LoginFailure e) { return new(false, e.Message); }
    }

    private async Task<string> LoginAsync(TestPilotEnvironment env, LoginSettings login, LoginAccount account, CancellationToken ct)
    {
        try
        {
            var origin = new Uri(env.BaseUrl);
            var uri = new Uri(origin, "/" + login.Path.TrimStart('/'));
            if (!IsSameOrigin(origin, uri)) throw new LoginFailure("登录地址超出执行环境。");
            var input = account.Input;
            if (input["query"] is JsonObject query)
            {
                using var encoded = CreateFormUrlEncoded(query);
                uri = new UriBuilder(uri) { Query = await encoded.ReadAsStringAsync(ct) }.Uri;
            }
            // 独立构造登录请求，避免认证递归、业务变量覆盖账号或登录响应出现在报告中。
            using var request = new HttpRequestMessage(new HttpMethod(login.Method), uri);
            foreach (var pair in env.Headers)
                if (!IsCredentialHeader(env, pair.Key))
                    AddHeader(request, pair.Key, Render(pair.Value, env.Variables));
            if (input["headers"] is JsonObject headers)
                foreach (var h in headers) AddHeader(request, h.Key, GetScalarText(h.Value));
            if (input["body"] is JsonObject body)
                request.Content = login.ContentType switch
                {
                    "application/x-www-form-urlencoded" => CreateFormUrlEncoded(body),
                    "multipart/form-data" => CreateMultipart(body),
                    _ => new StringContent(body.ToJsonString(), Encoding.UTF8, login.ContentType ?? "application/json")
                };
            if (SigningScripts.Applies(env.Signing, uri.AbsolutePath, null)) await SignRequestAsync(request, env, ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (client.Timeout != Timeout.InfiniteTimeSpan) timeout.CancelAfter(client.Timeout);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode) throw new LoginFailure($"自动登录失败，HTTP {(int)response.StatusCode}。");
            await response.Content.LoadIntoBufferAsync(2_000_000, timeout.Token);
            var root = JsonNode.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            if (!string.IsNullOrEmpty(login.SuccessPath) && (!TryReadJsonPath(root, login.SuccessPath, out var status, null) ||
                status is not JsonValue || !GetScalarText(status).Equals(login.SuccessValue, StringComparison.Ordinal)))
                throw new LoginFailure("自动登录未满足成功条件，请检查账号和成功条件。");
            if (!TryReadJsonPath(root, login.TokenPath, out var value, null) || value is not JsonValue scalar ||
                !scalar.TryGetValue<string>(out var token) || string.IsNullOrWhiteSpace(token) ||
                token.Length > 8000 || token.Any(char.IsControl))
                throw new LoginFailure("登录响应未提取到有效 Token，请检查提取路径。");
            return token;
        }
        catch (BusinessException e) { throw new LoginFailure(e.Message); }
        catch (LoginFailure) { throw; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { throw new LoginFailure("自动登录请求超时。"); }
        // 不把底层异常（可能包含查询参数或响应片段）传给日志或页面。
        catch (Exception) { throw new LoginFailure("自动登录请求失败，请检查接口地址、参数和响应格式。"); }
    }

    private static async Task<string[]> SignRequestAsync(HttpRequestMessage request, TestPilotEnvironment env, CancellationToken ct)
    {
        var headers = await SigningScripts.GenerateAsync(env.Signing!, request, env.Variables, ct);
        foreach (var (name, value) in headers) AddHeader(request, name, value);
        return headers.Values.ToArray();
    }
}
