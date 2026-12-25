using System.Net;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    /// <summary>构造并发送一次请求，按入步变量解析预期并计算断言。重试次数和间隔由 ExecuteStepAsync 管理。</summary>
    /// <remarks>请求超时和普通异常转成步骤失败。已提交给 HTTP 客户端的请求在取消时也保留执行记录。</remarks>
    private async Task<TestPilotStepResult> SendStepAsync(
        TestPilotStep step,
        TestPilotOperation api,
        TestPilotEnvironment environment,
        Dictionary<string, string> variables,
        CancellationToken cancellationToken,
        Dictionary<string, JsonNode>? parameterValues = null,
        bool debug = false, JsonElement schemas = default, bool refreshed = false)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var result = new TestPilotStepResult
        {
            StepId = step.Id,
            ApiId = api.Id,
            Name = string.IsNullOrWhiteSpace(step.Name) ? api.Name : step.Name,
            Scenario = step.Scenario,
            AuthRole = step.AuthRole,
            Method = api.Method
        };

        if (!string.IsNullOrWhiteSpace(step.PreScript))
            result.Logs.Add("已读取步骤前置脚本；为避免任意代码执行，当前版本仅执行结构化 input 和变量替换。");

        HttpRequestMessage? request = null;
        var pathValues = new JsonObject();
        JsonNode? requestBody = null;
        RequestSigning? signing = null;
        try
        {
            var resolvedBase = Render(environment.BaseUrl.TrimEnd('/'), variables);
            if (!Uri.TryCreate(resolvedBase, UriKind.Absolute, out var baseUri) ||
                (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(baseUri.UserInfo) ||
                !string.IsNullOrEmpty(baseUri.Fragment))
                throw new InvalidOperationException("环境基础地址必须是有效的 HTTP(S) 地址，且不可包含用户信息或片段。");

            var path = api.Path;
            foreach (var parameter in api.Parameters.Where(parameter => parameter.In.Equals("path", StringComparison.OrdinalIgnoreCase)))
            {
                var provided = FindInput(step.Input, "path")?[parameter.Name]?.ToString();
                provided = string.IsNullOrEmpty(provided) && parameter.Required ? "" : provided;
                if (string.IsNullOrEmpty(provided))
                    throw new InvalidOperationException($"缺少路径参数 {parameter.Name}。");
                var pathValue = Render(provided, variables);
                pathValues[parameter.Name] = pathValue;
                path = path.Replace("{" + parameter.Name + "}", Uri.EscapeDataString(pathValue), StringComparison.Ordinal);
            }
            if (PathPlaceholder().IsMatch(path))
                throw new InvalidOperationException("有未提供的路径参数。");

            // 路径参数先渲染再逐个转义，不能把参数中的斜杠当作新的路由段。前导斜杠使路由从站点根路径开始。
            var route = path.StartsWith('/') ? path : "/" + path;
            var targetUri = new Uri(baseUri, route);
            if (!IsSameOrigin(baseUri, targetUri))
                throw new SecurityException("解析后的请求超出执行环境的 HTTP origin。");

            var requestInput = step.Input;
            targetUri = AppendQuery(targetUri, FindInput(requestInput, "query"), variables);
            if (!IsSameOrigin(baseUri, targetUri))
                throw new SecurityException("解析后的请求超出执行环境的 HTTP origin。");
            result.Url = targetUri.ToString();

            request = new HttpRequestMessage(new HttpMethod(api.Method), targetUri);
            signing = SigningScripts.Applies(environment.Signing, targetUri.AbsolutePath, step.AuthRole) ? environment.Signing : null;
            var exempt = Exempt(environment, step);
            var login = AutomaticLogin(environment, step, signing);
            var roleErrors = CheckStepRole(step, environment, forExecution: true, signing);
            if (roleErrors.Count > 0) throw new InvalidOperationException(string.Join("；", roleErrors));
            // 指定角色时先排除环境的公共凭据，保留其他默认头。anonymous 也走此路径，且后续不会注入角色凭据。
            foreach (var pair in environment.Headers)
                if (!exempt && string.IsNullOrEmpty(step.AuthRole) && login == null || !IsCredentialHeader(environment, pair.Key))
                    AddHeader(request, pair.Key, Render(pair.Value, variables));
            foreach (var pair in GetInputStrings(FindInput(requestInput, "headers"), variables, signing))
                AddHeader(request, pair.Key, pair.Value);
            foreach (var pair in GetInputStrings(FindInput(requestInput, "cookies"), variables))
                AddCookie(request, pair.Key, pair.Value);

            if (requestInput["auth"] is JsonObject auth)
            {
                ApplyAuth(request, auth, variables);
            }
            if (!exempt && login == null && !string.IsNullOrEmpty(step.AuthRole) && !TestPilotRoleCredentials.IsAnonymous(step.AuthRole))
            {
                var credential = TestPilotRoleCredentials.Find(environment, step.AuthRole)!;
                AddHeader(request, credential.HeaderName, credential.Prefix + credential.Token);
            }

            if (step.Input.TryGetPropertyValue("body", out var bodyNode) && bodyNode is not null)
            {
                var body = RenderNode(bodyNode, variables, parameterValues)!;
                requestBody = body;
                var contentType = api.RequestContentType ?? "application/json";
                if (contentType.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
                {
                    var fields = new JsonObject();
                    requestBody = fields;
                    request.Content = CreateMultipart(body, fields);
                }
                else if (debug && contentType.Split(';')[0].Trim().Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
                {
                    if (body is not JsonObject file) throw new ArgumentException("请选择要发送的文件。");
                    request.Content = new ByteArrayContent(DecodeFile(file));
                    request.Content.Headers.ContentType = new("application/octet-stream");
                }
                else if (contentType.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
                {
                    var fields = new JsonObject();
                    requestBody = fields;
                    request.Content = CreateFormUrlEncoded(body, fields);
                }
                else if (contentType.Equals("text/plain", StringComparison.OrdinalIgnoreCase))
                    request.Content = new StringContent(GetScalarText(body), Encoding.UTF8, "text/plain");
                else
                    request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, contentType);
            }

            LoginTokenCache.Token? session = null;
            if (login != null)
            {
                var account = login.Account(step.AuthRole)!;
                session = await loginCache.GetAsync(environment, login, account,
                    () => LoginAsync(environment, login, account, cancellationToken), cancellationToken);
                AddHeader(request, login.HeaderName, login.Prefix + session.Value);
                result.LoginToken = session.Value;
            }
            stopwatch.Restart();
            // ResponseHeadersRead只让HttpClient约束响应头等待，正文读取也须遵守同一超时。
            using var responseTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (client.Timeout != Timeout.InfiniteTimeSpan) responseTimeout.CancelAfter(client.Timeout);
            var responseToken = responseTimeout.Token;
            responseToken.ThrowIfCancellationRequested();
            if (signing != null) result.SigningValues = await SignRequestAsync(request, environment, responseToken);
            result.RequestSent = true;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, responseToken);
            if (session != null && response.StatusCode == HttpStatusCode.Unauthorized)
            {
                loginCache.Invalidate(session);
                // 只重试一次安全读请求。写入、接口调试和明确断言 401 的场景保留首次响应。
                if (!refreshed && !debug && api.Method is "GET" or "HEAD" or "OPTIONS" &&
                    !step.Assertions.Any(a => a.Kind == "httpStatus" && a.Operator == "equals" &&
                        RenderNode(JsonNode.Parse(a.Expected.GetRawText()), variables, parameterValues)?.ToString() == "401"))
                {
                    response.Dispose();
                    var retry = await SendStepAsync(step, api, environment, variables, cancellationToken, parameterValues,
                        debug, schemas, refreshed: true);
                    retry.Logs.Add("首次请求返回 HTTP 401，已清除令牌并尝试重新登录。");
                    retry.RequestSent = true;
                    return retry;
                }
                result.Logs.Add("HTTP 401 已清除缓存令牌，下次请求将重新登录。");
            }
            await using var responseStream = await response.Content.ReadAsStreamAsync(responseToken);
            using var responseBuffer = new MemoryStream();
            var chunk = new byte[8192];
            int count;
            while ((count = await responseStream.ReadAsync(chunk.AsMemory(), responseToken)) > 0)
            {
                if (responseBuffer.Length + count > 2_000_000) throw new InvalidOperationException("响应超过 2 MB，停止读取。");
                responseBuffer.Write(chunk, 0, count);
            }
            var responseBytes = responseBuffer.GetBuffer().AsSpan(0, (int)responseBuffer.Length);
            var responseText = step.Kind == "download" && !step.Assertions.Any(a => a.Kind == "contains")
                ? "" : Encoding.UTF8.GetString(responseBytes);
            // 下载步骤用文件元数据作为断言和提取的对象，报告中不保存二进制正文。
            var responseJson = step.Kind == "download" ? JsonSerializer.SerializeToNode(new
            {
                size = responseBytes.Length,
                sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(responseBytes)).ToLowerInvariant(),
                contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream",
                fileName = Path.GetFileName(response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? "download")
            }) : ParseJson(responseText);
            result.StatusCode = (int)response.StatusCode;
            result.ResponseBody = responseJson?.AsJsonElement();
            // 计划显式测试登录接口时，按配置的自定义路径保护返回的凭据。
            if (environment.Authentication?.Login is { } configured && configured.ApiId == api.Id &&
                TryReadJsonPath(responseJson, configured.TokenPath, out var issued, null) && issued is JsonValue value &&
                value.TryGetValue<string>(out var issuedToken) && !string.IsNullOrEmpty(issuedToken))
                result.LoginToken = issuedToken;

            if (!string.IsNullOrWhiteSpace(step.PostScript))
                result.Logs.Add("已读取步骤后置脚本；当前版本使用 Extract 字段完成确定性响应提取。");

            // 附件数据只用于本次断言，报告和变量仅暴露原有下载元数据。
            if (step.Attachment is { } spec)
                responseJson!["content"] = AttachmentReader.Read(spec, responseBytes.ToArray());

            var resolvedAssertions = new List<TestPilotAssertion>();
            foreach (var assertion in step.Assertions)
            {
                var resolved = new TestPilotAssertion
                {
                    Kind = assertion.Kind,
                    Path = assertion.Path,
                    Operator = assertion.Operator,
                    Message = assertion.Message,
                    Expected = RenderNode(JsonNode.Parse(assertion.Expected.GetRawText()), variables, parameterValues)?.AsJsonElement() ?? JsonSerializer.SerializeToElement<object?>(null)
                };
                resolvedAssertions.Add(resolved);
                var check = EvaluateAssertion(resolved, response.StatusCode, responseJson, responseText, parameterValues);
                check.AssertionIndex = result.Assertions.Count;
                check.GroupName = assertion.GroupName;
                check.Kind = resolved.Kind;
                check.Path = resolved.Path;
                check.Operator = resolved.Operator;
                check.Expected = resolved.Expected;
                if (step.Attachment != null && (resolved.Path == "$" || resolved.Path?.StartsWith("$.content", StringComparison.Ordinal) == true))
                    check.Actual = JsonSerializer.SerializeToElement("附件内容已隐藏");
                result.Assertions.Add(check);
            }

            if (step.ValidateResponse == true)
                result.Assertions.Add(ResponseContract.Check(api.Responses, schemas, (int)response.StatusCode,
                    response.Content.Headers.ContentType?.MediaType, responseText));

            // 非 2xx 响应只有命中明确的 httpStatus 等值断言才有机会通过。业务断言和其他检查项仍须全部通过。
            var responseSucceeded = response.StatusCode >= HttpStatusCode.OK && response.StatusCode < HttpStatusCode.MultipleChoices;
            var expectedHttpError = resolvedAssertions.Any(assertion => assertion.Kind == "httpStatus" && assertion.Operator == "equals" &&
                assertion.Expected.ValueKind == JsonValueKind.Number && assertion.Expected.TryGetInt32(out var status) && status == (int)response.StatusCode);
            result.Passed = (responseSucceeded || expectedHttpError) && result.Assertions.All(assertion => assertion.Passed);
            if (!responseSucceeded && !expectedHttpError)
            {
                result.Error = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
                if ((int)response.StatusCode >= 400)
                    errorLogger?.LogError("步骤 {StepId} 收到非预期 HTTP {StatusCode}", step.Id, result.StatusCode);
            }
        }
        catch (Exception e) when (e is LoginFailure or BusinessException)
        {
            result.Error = e.Message;
            result.Passed = false;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            errorLogger?.LogError(ex, "步骤 {StepId} 请求超时", step.Id);
            result.Error = "请求超时，当前步骤失败。";
            result.Passed = false;
        }
        catch (OperationCanceledException) when (!debug && result.RequestSent && cancellationToken.IsCancellationRequested)
        {
            result.Error = "请求已发出，等待响应时取消，可能残留测试数据。";
            result.Passed = false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            errorLogger?.LogError(exception, "步骤 {StepId} 请求执行异常", step.Id);
            result.Error = exception.Message;
            result.Passed = false;
        }
        finally
        {
            stopwatch.Stop();
            result.ElapsedMs = stopwatch.ElapsedMilliseconds;
            using (request)
            {
                if (!debug && request != null)
                    CaptureRequest(result, request, pathValues, requestBody, environment, signing, variables);
            }
        }

        return result;
    }

    private static void ApplyAuth(HttpRequestMessage request, JsonObject auth, Dictionary<string, string> variables)
    {
        var type = Render(auth["type"]?.ToString() ?? "", variables);
        if (type.Equals("bearer", StringComparison.OrdinalIgnoreCase))
        {
            var token = Render(auth["token"]?.ToString() ?? "", variables);
            if (!string.IsNullOrWhiteSpace(token)) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }
        else if (type.Equals("basic", StringComparison.OrdinalIgnoreCase))
        {
            var user = Render(auth["username"]?.ToString() ?? "", variables);
            var password = Render(auth["password"]?.ToString() ?? "", variables);
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", encoded);
        }
    }

    private static void AddHeader(HttpRequestMessage request, string name, string value)
    {
        if (string.Equals(name, "Host", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
            throw new SecurityException($"执行计划不能覆盖受保护请求头 {name}。");
        // 步骤请求头覆盖环境默认值，不能追加成token1,token2交给服务端校验。
        request.Headers.Remove(name);
        request.Content?.Headers.Remove(name);
        // 必须先移除旧值再判断空值，才能通过显式空头取消本次请求的默认凭据。
        if (SensitiveHeaders.Contains(name) && string.IsNullOrWhiteSpace(value)) return;
        if (!request.Headers.TryAddWithoutValidation(name, value))
        {
            request.Content ??= new ByteArrayContent(Array.Empty<byte>());
            request.Content.Headers.TryAddWithoutValidation(name, value);
        }
    }

    /// <summary>Cookie 键传入整段请求头，普通键按名称和值拼接到当前请求中。各请求的键值列表互相独立。</summary>
    private static void AddCookie(HttpRequestMessage request, string name, string value)
    {
        if (string.Equals(name, "Cookie", StringComparison.OrdinalIgnoreCase))
        {
            AddHeader(request, "Cookie", value);
            return;
        }
        if (!request.Options.TryGetValue(CookiePairs, out var pairs))
        {
            pairs = new List<string>();
            if (request.Headers.TryGetValues("Cookie", out var values)) pairs.AddRange(values);
            request.Options.Set(CookiePairs, pairs);
        }
        pairs.Add($"{name}={value}");
        request.Headers.Remove("Cookie");
        request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", pairs));
    }

    private static FormUrlEncodedContent CreateFormUrlEncoded(JsonNode body, JsonObject? snapshot = null)
    {
        if (body is not JsonObject fields) throw new InvalidOperationException("urlencoded 请求体必须是 JSON 对象。");
        var values = fields.Where(field => field.Value is not null)
            .Select(field => new KeyValuePair<string, string>(field.Key, GetScalarText(field.Value!))).ToList();
        if (snapshot != null)
            foreach (var (name, value) in values) snapshot[name] = value;
        return new FormUrlEncodedContent(values);
    }

    private static Uri AppendQuery(Uri uri, JsonObject? query, Dictionary<string, string> variables)
    {
        if (query is null || query.Count == 0) return uri;
        var builder = new UriBuilder(uri);
        var additions = string.Join("&", query.Where(pair => pair.Value is not null).Select(pair =>
            $"{WebUtility.UrlEncode(pair.Key)}={WebUtility.UrlEncode(Render(GetScalarText(pair.Value), variables))}"));
        builder.Query = string.IsNullOrEmpty(builder.Query) ? additions : builder.Query.TrimStart('?') + "&" + additions;
        var result = builder.Uri;
        if (!IsSameOrigin(uri, result)) throw new SecurityException("查询参数改变了请求 origin。");
        return result;
    }

    private static JsonObject? FindInput(JsonObject input, string name) =>
        input[name] as JsonObject;

    private static Dictionary<string, string> GetInputStrings(JsonObject? value, Dictionary<string, string> variables, RequestSigning? signing = null)
    {
        if (value is null) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return value.Where(pair => signing?.Generates(pair.Key) != true)
            .ToDictionary(pair => pair.Key, pair => Render(GetScalarText(pair.Value), variables), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>空正文返回 null。非 JSON 正文按截断后的文本保存，原始正文仍可供文本断言使用。</summary>
    private static JsonNode? ParseJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text); }
        catch { return JsonValue.Create(Truncate(text, 64_000)); }
    }

    private static bool IsSameOrigin(Uri left, Uri right) =>
        left.Scheme.Equals(right.Scheme, StringComparison.OrdinalIgnoreCase) &&
        left.Host.Equals(right.Host, StringComparison.OrdinalIgnoreCase) &&
        left.Port == right.Port;

    private static readonly HttpRequestOptionsKey<List<string>> CookiePairs = new("TestPilot.CookiePairs");

    private static readonly Regex RouteRegex = new(@"\{[^{}]+\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static Regex PathPlaceholder() => RouteRegex;
}
