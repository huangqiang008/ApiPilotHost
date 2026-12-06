using System.Globalization;
using System.Net;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FarmPaperlessService.ApiPilot;

/// <summary>
/// 用已保存的 API 定义执行用户确认过的顺序式业务计划。
/// </summary>
public sealed partial class ApiPilotRunner
{
    private static readonly HashSet<string> SensitiveHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "X-Api-Key", "loginToken"
    };

    private static readonly HashSet<string> SensitiveNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "passwd", "secret", "token", "access_token", "refresh_token", "authorization", "cookie", "api_key", "apikey", "loginToken"
    };

    private readonly HttpClient client;
    private readonly ApiPilotStore store;
    private readonly ApiPilotRunLogger? logger;

    /// <summary>
    /// 创建使用调用方注入的 HttpClient 和本地工作区运行器。
    /// </summary>
    public ApiPilotRunner(HttpClient client, ApiPilotStore store, ApiPilotRunLogger? logger = null)
    {
        this.client = client;
        this.store = store;
        this.logger = logger;
    }

    /// <summary>
    /// 验证计划中的接口、环境、变量引用和断言操作符。
    /// </summary>
    public async Task<List<string>> ValidateAsync(ApiPilotPlan plan, CancellationToken cancellationToken = default)
    {
        return await store.ReadAsync(state => Validate(plan, state.Workspace), cancellationToken);
    }

    /// <summary>
    /// 不执行网络请求地验证计划并检查它是否引用现有接口和环境。
    /// </summary>
    public static List<string> ValidateForStorage(ApiPilotPlan plan, ApiPilotWorkspace workspace) =>
        Validate(plan, workspace);

    /// <summary>
    /// 按接口目录和所选本地环境直接执行单个请求。
    /// </summary>
    public async Task<ApiPilotStepResult> TryApiAsync(string apiId, string environmentId, JsonObject input, CancellationToken cancellationToken = default)
    {
        var snapshot = await store.ReadAsync(state => new
        {
            Api = state.Workspace.Apis.FirstOrDefault(api => api.Id == apiId),
            Environment = state.Workspace.Environments.FirstOrDefault(environment => environment.Id == environmentId)
        }, cancellationToken);
        if (snapshot.Api is null) throw new KeyNotFoundException("未找到该接口。");
        if (snapshot.Environment is null) throw new InvalidOperationException("未找到所选执行环境。");
        if (input.ToJsonString().Length > 300_000) throw new InvalidOperationException("请求参数不能超过 300 KB。");

        var step = new ApiPilotStep { Id = "try_" + Guid.NewGuid().ToString("N"), ApiId = apiId, Name = snapshot.Api.Name, Input = input };
        var result = await ExecuteStepAsync(step, snapshot.Api, snapshot.Environment,
            new Dictionary<string, string>(snapshot.Environment.Variables, StringComparer.OrdinalIgnoreCase), cancellationToken);
        RedactRun(new ApiPilotRun { Steps = new List<ApiPilotStepResult> { result } });
        return result;
    }

    /// <summary>
    /// 执行一个保存的计划，不支持调用者临时指定 URL 或额外目标主机。
    /// </summary>
    public async Task<ApiPilotRun> RunAsync(string planId, CancellationToken cancellationToken = default)
    {
        var snapshot = await store.ReadAsync(state => new
        {
            Workspace = state.Workspace,
            Plan = state.Workspace.Plans.FirstOrDefault(candidate => candidate.Id == planId)
        }, cancellationToken);

        if (snapshot.Plan is null) throw new KeyNotFoundException("未找到该执行计划。");
        var errors = Validate(snapshot.Plan, snapshot.Workspace);
        if (errors.Count > 0) throw new InvalidOperationException("执行计划校验失败：" + string.Join("；", errors));

        var environment = snapshot.Workspace.Environments.First(item => item.Id == snapshot.Plan.EnvironmentId);
        var apis = snapshot.Workspace.Apis.ToDictionary(api => api.Id, StringComparer.OrdinalIgnoreCase);
        var run = new ApiPilotRun
        {
            Id = $"run_{Guid.NewGuid():N}",
            PlanId = snapshot.Plan.Id,
            PlanName = snapshot.Plan.Name,
            StartedAt = DateTimeOffset.UtcNow,
            Passed = true
        };

        var variables = new Dictionary<string, string>(environment.Variables, StringComparer.OrdinalIgnoreCase);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            foreach (var step in snapshot.Plan.Steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var api = step.ApiSnapshot ?? apis[step.ApiId];
                var result = await ExecuteStepAsync(step, api, environment, variables, cancellationToken);
                run.Steps.Add(result);
                if (!result.Passed)
                {
                    run.Passed = false;
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            run.Passed = false;
            if (run.Steps.Count == 0 || run.Steps[^1].Error is null)
            {
                run.Steps.Add(new ApiPilotStepResult
                {
                    Error = "执行计划已取消。",
                    Name = "执行取消",
                    Passed = false
                });
            }
        }
        catch (Exception exception)
        {
            run.Passed = false;
            run.Steps.Add(new ApiPilotStepResult
            {
                Error = exception.Message,
                Name = "执行器错误",
                Passed = false
            });
        }
        finally
        {
            stopwatch.Stop();
            run.ElapsedMs = stopwatch.ElapsedMilliseconds;
            run.FinishedAt = DateTimeOffset.UtcNow;
            run.Variables = variables.ToDictionary(
                item => item.Key,
                item => SensitiveNames.Contains(item.Key) ? "***" : Truncate(item.Value, 2048),
                StringComparer.OrdinalIgnoreCase);
            RedactRun(run);

            await store.WriteAsync(state =>
            {
                state.Workspace.Runs.Insert(0, run);
                if (state.Workspace.Runs.Count > 100)
                    state.Workspace.Runs.RemoveRange(100, state.Workspace.Runs.Count - 100);
                return true;
            }, CancellationToken.None);

            if (logger is not null)
            {
                try { await logger(run, CancellationToken.None); }
                catch { /* A result sink must not replace the actual test result. */ }
            }
        }

        return run;
    }

    private async Task<ApiPilotStepResult> ExecuteStepAsync(
        ApiPilotStep step,
        ApiPilotOperation api,
        ApiPilotEnvironment environment,
        Dictionary<string, string> variables,
        CancellationToken cancellationToken)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var result = new ApiPilotStepResult
        {
            StepId = step.Id,
            ApiId = api.Id,
            Name = string.IsNullOrWhiteSpace(step.Name) ? api.Name : step.Name,
            Method = api.Method
        };

        if (!string.IsNullOrWhiteSpace(step.PreScript))
            result.Logs.Add("已读取步骤前置脚本；为避免任意代码执行，当前版本仅执行结构化 input 和变量替换。");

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
                path = path.Replace("{" + parameter.Name + "}", Uri.EscapeDataString(Render(provided, variables)), StringComparison.Ordinal);
            }
            if (PathPlaceholder().IsMatch(path))
                throw new InvalidOperationException("有未提供的路径参数。");

            var route = path.StartsWith('/') ? path : "/" + path;
            var targetUri = new Uri(baseUri, route);
            if (!IsSameOrigin(baseUri, targetUri))
                throw new SecurityException("解析后的请求超出执行环境的 HTTP origin。");

            var requestInput = step.Input;
            targetUri = AppendQuery(targetUri, FindInput(requestInput, "query"), variables);
            if (!IsSameOrigin(baseUri, targetUri))
                throw new SecurityException("解析后的请求超出执行环境的 HTTP origin。");
            result.Url = targetUri.ToString();

            using var request = new HttpRequestMessage(new HttpMethod(api.Method), targetUri);
            foreach (var pair in environment.Headers)
                AddHeader(request, pair.Key, Render(pair.Value, variables));
            foreach (var pair in GetInputStrings(FindInput(requestInput, "headers"), variables))
                AddHeader(request, pair.Key, pair.Value);
            foreach (var pair in GetInputStrings(FindInput(requestInput, "cookies"), variables))
                AddCookie(request, pair.Key, pair.Value);

            if (requestInput["auth"] is JsonObject auth)
            {
                ApplyAuth(request, auth, variables);
            }

            if (step.Input.TryGetPropertyValue("body", out var bodyNode) && bodyNode is not null)
            {
                var body = RenderNode(bodyNode, variables);
                var contentType = api.RequestContentType ?? "application/json";
                if (contentType.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
                    request.Content = CreateMultipart(body);
                else if (contentType.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
                    request.Content = CreateFormUrlEncoded(body);
                else if (contentType.Equals("text/plain", StringComparison.OrdinalIgnoreCase))
                    request.Content = new StringContent(GetScalarText(body), Encoding.UTF8, "text/plain");
                else
                    request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, contentType);
            }

            stopwatch.Stop();
            stopwatch.Restart();
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var responseBuffer = new MemoryStream();
            var chunk = new byte[8192];
            int count;
            while ((count = await responseStream.ReadAsync(chunk.AsMemory(), cancellationToken)) > 0)
            {
                if (responseBuffer.Length + count > 2_000_000) throw new InvalidOperationException("响应超过 2 MB，停止读取。");
                responseBuffer.Write(chunk, 0, count);
            }
            var responseBytes = responseBuffer.ToArray();
            var responseText = Encoding.UTF8.GetString(responseBytes);
            var responseJson = ParseJson(responseText);
            result.StatusCode = (int)response.StatusCode;
            result.ResponseBody = responseJson?.AsJsonElement().Clone();

            foreach (var extraction in step.Extract)
            {
                var value = ReadJsonPath(responseJson, extraction.JsonPath);
                if (value is not null)
                    variables[extraction.Name] = value is JsonValue scalar
                        ? scalar.TryGetValue<string>(out var text) ? text : scalar.ToJsonString()
                        : value.ToJsonString();
            }

            if (!string.IsNullOrWhiteSpace(step.PostScript))
                result.Logs.Add("已读取步骤后置脚本；当前版本使用 Extract 字段完成确定性响应提取。");

            foreach (var assertion in step.Assertions)
                result.Assertions.Add(EvaluateAssertion(assertion, response.StatusCode, responseJson, responseText));

            var responseSucceeded = response.StatusCode >= HttpStatusCode.OK && response.StatusCode < HttpStatusCode.MultipleChoices;
            result.Passed = responseSucceeded && result.Assertions.All(assertion => assertion.Passed);
            if (!responseSucceeded)
                result.Error = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            result.Error = exception.Message;
            result.Passed = false;
        }
        finally
        {
            stopwatch.Stop();
            result.ElapsedMs = stopwatch.ElapsedMilliseconds;
        }

        return result;
    }

    private static List<string> Validate(ApiPilotPlan plan, ApiPilotWorkspace workspace)
    {
        var errors = new List<string>();
        var schemaSource = plan.SchemasSnapshot.ValueKind == JsonValueKind.Object && plan.SchemasSnapshot.GetRawText() != "{}"
            ? plan.SchemasSnapshot : workspace.Schemas;
        if (string.IsNullOrWhiteSpace(plan.Id)) errors.Add("执行计划必须有 ID。");
        if (string.IsNullOrWhiteSpace(plan.Name)) errors.Add("执行计划必须有名称。");
        if (plan.Steps.Count == 0) errors.Add("执行计划至少要包含一个步骤。");
        if (plan.Steps.Count > 100) errors.Add("执行计划最多包含 100 个步骤。");
        var environment = workspace.Environments.FirstOrDefault(item => item.Id == plan.EnvironmentId);
        if (environment is null) errors.Add($"未找到环境 {plan.EnvironmentId}。");
        else if (!Uri.TryCreate(environment.BaseUrl, UriKind.Absolute, out var baseUri) ||
                 (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps) ||
                 !string.IsNullOrEmpty(baseUri.UserInfo))
            errors.Add("环境基础地址必须是有效的 HTTP(S) 地址。");

        var apis = workspace.Apis.ToDictionary(api => api.Id, StringComparer.OrdinalIgnoreCase);
        var stepIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var declaredVariables = new HashSet<string>((IEnumerable<string>?)environment?.Variables.Keys ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        foreach (var step in plan.Steps)
        {
            if (string.IsNullOrWhiteSpace(step.Id) || !stepIds.Add(step.Id))
                errors.Add($"步骤 ID 为空或重复：{step.Name}。");
            var api = step.ApiSnapshot;
            if (api is null && !apis.TryGetValue(step.ApiId, out api))
            {
                errors.Add($"步骤 {step.Name} 引用的接口不存在：{step.ApiId}。");
                continue;
            }

            foreach (var parameter in api.Parameters.Where(item => item.Required))
            {
                var containerName = parameter.In == "header" ? "headers" : parameter.In == "cookie" ? "cookies" : parameter.In;
                var input = FindInput(step.Input, containerName);
                var fromEnvironment = parameter.In == "header" && environment?.Headers.ContainsKey(parameter.Name) == true;
                var fromAuth = parameter.In == "header" && parameter.Name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && step.Input["auth"] is JsonObject;
                if (input?[parameter.Name] is null && !fromEnvironment && !fromAuth)
                    errors.Add($"步骤 {step.Name} 缺少必填 {containerName} 参数 {parameter.Name}。");
            }

            if (step.Input.TryGetPropertyValue("body", out var body) && body is not null)
            {
                var contentType = api.RequestContentType;
                if (contentType is null)
                    errors.Add($"步骤 {step.Name} 为无请求体定义的接口设置了 body。");
                else if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase) &&
                         api.RequestSchema is { } schema &&
                         !ValidateJsonSchema(body, schema, schemaSource, api.Id, out var schemaError))
                    errors.Add($"步骤 {step.Name} 请求体未通过 OpenAPI schema 校验：{schemaError}");
            }

            foreach (var name in FindVariables(step.Input))
                if (!declaredVariables.Contains(name))
                    errors.Add($"步骤 {step.Name} 使用的变量 {name} 未在环境或之前步骤中声明。");

            foreach (var assertion in step.Assertions)
            {
                if (assertion.Kind == "jsonPath" && string.IsNullOrWhiteSpace(assertion.Path))
                    errors.Add($"步骤 {step.Name} 的 JSON 断言缺少路径。");
                if (assertion.Kind is not ("jsonPath" or "httpStatus" or "contains") || assertion.Operator is not ("equals" or "notEquals" or "contains" or "exists" or "greaterThan"))
                    errors.Add($"步骤 {step.Name} 使用不支持的断言类型或操作符。");
            }

            foreach (var extraction in step.Extract)
            {
                if (string.IsNullOrWhiteSpace(extraction.Name) || string.IsNullOrWhiteSpace(extraction.JsonPath))
                    errors.Add($"步骤 {step.Name} 的响应提取必须提供变量名与 JSON 路径。");
                else declaredVariables.Add(extraction.Name);
            }
        }

        return errors;
    }

    private static bool ValidateJsonSchema(JsonNode body, JsonElement schema, JsonElement workspaceSchemas, string apiId, out string error, int depth = 0)
    {
        error = "";
        if (depth > 40) { error = "schema 引用或数据嵌套超过限制。"; return false; }
        if (schema.ValueKind != JsonValueKind.Object) return true;
        if (body is JsonValue placeholder && placeholder.TryGetValue<string>(out var template) && VarRegex.IsMatch(template)) return true;
        if (schema.TryGetProperty("$ref", out var reference))
        {
            const string prefix = "#/components/schemas/";
            var path = reference.GetString() ?? "";
            if (!path.StartsWith(prefix) || workspaceSchemas.ValueKind != JsonValueKind.Object ||
                !workspaceSchemas.TryGetProperty(path[prefix.Length..].Replace("~1", "/").Replace("~0", "~"), out var target))
            { error = "无法解析 schema 引用 " + path; return false; }
            return ValidateJsonSchema(body, target, workspaceSchemas, apiId, out error, depth + 1);
        }
        if (schema.TryGetProperty("allOf", out var allOf))
            foreach (var part in allOf.EnumerateArray())
                if (!ValidateJsonSchema(body, part, workspaceSchemas, apiId, out error, depth + 1)) return false;

        if (schema.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String)
        {
            var type = typeElement.GetString();
            var valid = type switch
            {
                "object" => body is JsonObject,
                "array" => body is JsonArray,
                "string" => body is JsonValue stringValue && stringValue.TryGetValue<string>(out _),
                "integer" => body is JsonValue integerValue && integerValue.TryGetValue<long>(out _),
                "number" => body is JsonValue numberValue && numberValue.TryGetValue<double>(out _),
                "boolean" => body is JsonValue booleanValue && booleanValue.TryGetValue<bool>(out _),
                _ => true
            };
            if (!valid)
            {
                error = $"{apiId} 根类型需要 {type}。";
                return false;
            }
        }

        if (body is JsonObject objectNode && schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array)
        {
            foreach (var property in required.EnumerateArray())
            {
                var name = property.GetString();
                if (name is not null && !objectNode.ContainsKey(name))
                {
                    error = $"缺少 OpenAPI 必填字段 {name}。";
                    return false;
                }
            }
        }

        if (body is JsonObject objectWithProperties && schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var pair in properties.EnumerateObject())
            {
                if (objectWithProperties.TryGetPropertyValue(pair.Name, out var value) && value is not null &&
                    !ValidateJsonSchema(value, pair.Value, workspaceSchemas, apiId + "." + pair.Name, out error, depth + 1)) return false;
            }
        }

        if (body is JsonArray arrayNode && schema.TryGetProperty("items", out var itemSchema))
        {
            for (var index = 0; index < arrayNode.Count; index++)
                if (arrayNode[index] is { } item && !ValidateJsonSchema(item, itemSchema, workspaceSchemas, $"{apiId}[{index}]", out error, depth + 1)) return false;
        }

        return true;
    }

    private static ApiPilotAssertionResult EvaluateAssertion(
        ApiPilotAssertion assertion,
        HttpStatusCode statusCode,
        JsonNode? body,
        string responseText)
    {
        try
        {
            JsonNode? actual = assertion.Kind switch
            {
                "httpStatus" => JsonValue.Create((int)statusCode),
                "contains" => JsonValue.Create(responseText.Contains(assertion.Expected.ToString(), StringComparison.Ordinal)),
                "jsonPath" => ReadJsonPath(body, assertion.Path ?? ""),
                _ => throw new InvalidOperationException($"不支持的断言类型：{assertion.Kind}。")
            };
            var expected = JsonNode.Parse(assertion.Expected.GetRawText());
            var passed = assertion.Operator switch
            {
                "equals" => ApiPilotJson.DeepEquals(actual, expected),
                "notEquals" => !ApiPilotJson.DeepEquals(actual, expected),
                "contains" => actual is JsonArray array && array.Any(item => ApiPilotJson.DeepEquals(item, expected)) ||
                              actual is JsonValue text && text.TryGetValue<string>(out var value) && value.Contains(expected?.ToString() ?? "", StringComparison.Ordinal),
                "exists" => actual is not null,
                "greaterThan" => TryGetDecimal(actual, out var left) && TryGetDecimal(expected, out var right) && left > right,
                _ => throw new InvalidOperationException($"不支持的断言操作符：{assertion.Operator}。")
            };
            return new ApiPilotAssertionResult
            {
                Message = assertion.Message,
                Passed = passed,
                Actual = actual?.DeepClone().AsJsonElement()
            };
        }
        catch (Exception exception)
        {
            return new ApiPilotAssertionResult { Message = assertion.Message, Passed = false, Error = exception.Message };
        }
    }

    private static bool TryGetDecimal(JsonNode? value, out decimal result)
    {
        result = 0;
        if (value is not JsonValue scalar) return false;
        if (scalar.TryGetValue<decimal>(out result)) return true;
        return decimal.TryParse(scalar.ToJsonString(), NumberStyles.Number, CultureInfo.InvariantCulture, out result);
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
        if (SensitiveHeaders.Contains(name) && string.IsNullOrWhiteSpace(value)) return;
        if (!request.Headers.TryAddWithoutValidation(name, value))
        {
            request.Content ??= new ByteArrayContent(Array.Empty<byte>());
            request.Content.Headers.TryAddWithoutValidation(name, value);
        }
    }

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

    private static MultipartFormDataContent CreateMultipart(JsonNode body)
    {
        if (body is not JsonObject fields) throw new InvalidOperationException("multipart/form-data 请求体必须是 JSON 对象。");
        var form = new MultipartFormDataContent();
        foreach (var field in fields)
        {
            if (field.Value is null) continue;
            var value = GetScalarText(field.Value);
            form.Add(new StringContent(value, Encoding.UTF8), field.Key);
        }
        return form;
    }

    private static FormUrlEncodedContent CreateFormUrlEncoded(JsonNode body)
    {
        if (body is not JsonObject fields) throw new InvalidOperationException("urlencoded 请求体必须是 JSON 对象。");
        return new FormUrlEncodedContent(fields.Where(field => field.Value is not null)
            .Select(field => new KeyValuePair<string, string>(field.Key, GetScalarText(field.Value!))));
    }

    private static string GetScalarText(JsonNode? value)
    {
        if (value is null) return "";
        if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text)) return text;
        return value.ToJsonString();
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

    private static Dictionary<string, string> GetInputStrings(JsonObject? value, Dictionary<string, string> variables)
    {
        if (value is null) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return value.ToDictionary(pair => pair.Key, pair => Render(GetScalarText(pair.Value), variables), StringComparer.OrdinalIgnoreCase);
    }

    private static JsonNode? ParseJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text); }
        catch { return JsonValue.Create(Truncate(text, 64_000)); }
    }

    private static JsonNode? ReadJsonPath(JsonNode? root, string path)
    {
        if (root is null || string.IsNullOrWhiteSpace(path) || path[0] != '$') return null;
        var segments = path[1..].Split('.', StringSplitOptions.RemoveEmptyEntries);
        JsonNode? current = root;
        foreach (var segment in segments)
        {
            var match = JsonPathSegment().Match(segment);
            if (!match.Success) return null;
            if (current is JsonObject obj)
                current = obj[match.Groups["name"].Value];
            else
                return null;
            if (match.Groups["index"].Success)
            {
                if (current is not JsonArray array || !int.TryParse(match.Groups["index"].Value, out var index) || index < 0 || index >= array.Count) return null;
                current = array[index];
            }
        }
        return current;
    }

    private static IEnumerable<string> FindVariables(JsonNode? node)
    {
        if (node is JsonValue scalar && scalar.TryGetValue<string>(out var text))
        {
            foreach (Match match in VariablePattern().Matches(text)) yield return match.Groups["name"].Value;
        }
        else if (node is JsonObject obj)
        {
            foreach (var property in obj)
                foreach (var name in FindVariables(property.Value)) yield return name;
        }
        else if (node is JsonArray array)
        {
            foreach (var item in array)
                foreach (var name in FindVariables(item)) yield return name;
        }
    }

    private static string Render(string text, Dictionary<string, string> variables) =>
        VariablePattern().Replace(text, match => variables.TryGetValue(match.Groups["name"].Value, out var value)
            ? value
            : throw new InvalidOperationException($"变量 {match.Groups["name"].Value} 尚未定义。"));

    private static JsonNode RenderNode(JsonNode node, Dictionary<string, string> variables)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text)) return JsonValue.Create(Render(text, variables))!;
        if (node is JsonObject obj)
        {
            var result = new JsonObject();
            foreach (var pair in obj) result[pair.Key] = pair.Value is null ? null : RenderNode(pair.Value, variables);
            return result;
        }
        if (node is JsonArray array)
        {
            var result = new JsonArray();
            foreach (var item in array) result.Add(item is null ? null : RenderNode(item, variables));
            return result;
        }
        return node.DeepClone();
    }

    private static void RedactRun(ApiPilotRun run)
    {
        for (var stepIndex = 0; stepIndex < run.Steps.Count; stepIndex++)
        {
            var step = run.Steps[stepIndex];
            if (step.Url.Length > 0 && Uri.TryCreate(step.Url, UriKind.Absolute, out var uri))
            {
                var builder = new UriBuilder(uri);
                if (!string.IsNullOrEmpty(builder.UserName)) builder.UserName = "***";
                if (!string.IsNullOrEmpty(builder.Password)) builder.Password = "***";
                var parts = builder.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                    .Select(part =>
                    {
                        var split = part.Split('=', 2);
                        var key = WebUtility.UrlDecode(split[0]);
                        return SensitiveNames.Contains(key) ? split[0] + "=***" : part;
                    });
                builder.Query = string.Join("&", parts);
                step.Url = builder.Uri.ToString();
            }
            if (step.ResponseBody is { } response)
            {
                var redacted = RedactNode(JsonNode.Parse(response.GetRawText()));
                step.ResponseBody = redacted?.AsJsonElement().Clone();
            }
            for (var assertionIndex = 0; assertionIndex < step.Assertions.Count; assertionIndex++)
            {
                var assertion = step.Assertions[assertionIndex];
                if (assertion.Actual is { } actual)
                {
                    var redacted = RedactNode(JsonNode.Parse(actual.GetRawText()));
                    assertion.Actual = redacted?.AsJsonElement().Clone();
                }
            }
        }
    }

    private static JsonNode? RedactNode(JsonNode? node, string? propertyName = null)
    {
        if (node is JsonObject obj)
        {
            var clone = new JsonObject();
            foreach (var pair in obj)
                clone[pair.Key] = SensitiveNames.Contains(pair.Key)
                    ? JsonValue.Create("***")
                    : RedactNode(pair.Value, pair.Key);
            return clone;
        }
        if (node is JsonArray array)
        {
            var clone = new JsonArray();
            foreach (var item in array) clone.Add(RedactNode(item));
            return clone;
        }
        return node?.DeepClone();
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "…";

    private static bool IsSameOrigin(Uri left, Uri right) =>
        left.Scheme.Equals(right.Scheme, StringComparison.OrdinalIgnoreCase) &&
        left.Host.Equals(right.Host, StringComparison.OrdinalIgnoreCase) &&
        left.Port == right.Port;

    private static readonly HttpRequestOptionsKey<List<string>> CookiePairs = new("ApiPilot.CookiePairs");
    private static readonly Regex VarRegex = new(@"\{\{(?<name>[A-Za-z_][A-Za-z0-9_.-]*)\}\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex JsonRegex = new(@"^(?<name>[A-Za-z_][A-Za-z0-9_-]*)(?:\[(?<index>\d+)\])?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RouteRegex = new(@"\{[^{}]+\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static Regex VariablePattern() => VarRegex;
    private static Regex JsonPathSegment() => JsonRegex;
    private static Regex PathPlaceholder() => RouteRegex;

    /// <summary>
    /// 可选的审计记录写入委托。调用方只应写入已脱敏后的运行结果。
    /// </summary>
    public delegate Task ApiPilotRunLogger(ApiPilotRun redactedRun, CancellationToken cancellationToken);
}

