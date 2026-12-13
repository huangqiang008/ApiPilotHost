using System.Globalization;
using System.Net;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// 用已保存的 API 定义执行用户确认过的顺序式业务计划。
/// </summary>
public sealed partial class ApiVerifyRunner
{
    private static readonly HashSet<string> SensitiveHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "X-Api-Key", "loginToken", "token"
    };

    private static readonly HashSet<string> SensitiveNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "passwd", "secret", "token", "access_token", "refresh_token", "authorization", "cookie", "api_key", "apikey", "loginToken"
    };

    private readonly HttpClient client;
    private readonly ApiVerifyStore store;
    private readonly ApiVerifyRunLogger? logger;

    /// <summary>
    /// 创建使用调用方注入的 HttpClient 和本地工作区运行器。
    /// </summary>
    public ApiVerifyRunner(HttpClient client, ApiVerifyStore store, ApiVerifyRunLogger? logger = null)
    {
        this.client = client;
        this.store = store;
        this.logger = logger;
    }

    /// <summary>
    /// 验证计划中的接口、环境、变量引用和断言操作符。
    /// </summary>
    public async Task<List<string>> ValidateAsync(ApiVerifyPlan plan, CancellationToken cancellationToken = default)
    {
        return await store.ReadAsync(state => Validate(plan, state.Workspace), cancellationToken);
    }

    /// <summary>
    /// 不执行网络请求地验证计划并检查它是否引用现有接口和环境。
    /// </summary>
    public static List<string> ValidateForStorage(ApiVerifyPlan plan, ApiVerifyWorkspace workspace) =>
        Validate(plan, workspace, forExecution: false);

    internal static List<string> ValidateForExecution(ApiVerifyPlan plan, ApiVerifyWorkspace workspace) => Validate(plan, workspace);

    /// <summary>
    /// 按接口目录和所选本地环境直接执行单个请求。
    /// </summary>
    public async Task<ApiVerifyStepResult> TryApiAsync(string apiId, string environmentId, JsonObject input, CancellationToken cancellationToken = default)
    {
        var snapshot = await store.ReadAsync(state => new
        {
            Api = state.Workspace.Apis.FirstOrDefault(api => api.Id == apiId),
            Environment = state.Workspace.Environments.FirstOrDefault(environment => environment.Id == environmentId)
        }, cancellationToken);
        if (snapshot.Api is null) throw new KeyNotFoundException("未找到该接口。");
        if (snapshot.Environment is null) throw new InvalidOperationException("未找到所选执行环境。");
        if (input.ToJsonString().Length > 300_000) throw new InvalidOperationException("请求参数不能超过 300 KB。");

        var step = new ApiVerifyStep { Id = "try_" + Guid.NewGuid().ToString("N"), ApiId = apiId, Name = snapshot.Api.Name, Input = input };
        var result = await ExecuteStepAsync(step, snapshot.Api, snapshot.Environment,
            new Dictionary<string, string>(snapshot.Environment.Variables, StringComparer.OrdinalIgnoreCase), cancellationToken);
        RedactRun(new ApiVerifyRun { Steps = new List<ApiVerifyStepResult> { result } });
        return result;
    }

    /// <summary>
    /// 执行一个保存的计划，不支持调用者临时指定 URL 或额外目标主机。
    /// </summary>
    public async Task<ApiVerifyRun> RunAsync(string planId, CancellationToken cancellationToken = default,
        string? projectId = null, Action<ApiVerifyRun>? progress = null, ApiVerifyWorkspace? frozenWorkspace = null)
    {
        var workspaceSnapshot = frozenWorkspace ?? await store.ReadAsync(state => projectId is null ? state.Workspace :
            state.Projects.FirstOrDefault(p => p.Id == projectId)?.Workspace ?? throw new KeyNotFoundException("项目不存在。"), cancellationToken);
        var storedPlan = workspaceSnapshot.Plans.FirstOrDefault(p => p.Id == planId);
        var snapshot = new { Workspace = workspaceSnapshot, Plan = storedPlan is null ? null : BindEnvironmentInputs(storedPlan, workspaceSnapshot.Environments.FirstOrDefault(e => e.Id == storedPlan.EnvironmentId)) };

        if (snapshot.Plan is null) throw new KeyNotFoundException("未找到该执行计划。");
        var errors = Validate(snapshot.Plan, snapshot.Workspace);
        if (errors.Count > 0) throw new InvalidOperationException("执行计划校验失败：" + string.Join("；", errors));

        var environment = snapshot.Workspace.Environments.First(item => item.Id == snapshot.Plan.EnvironmentId);
        var apis = snapshot.Workspace.Apis.ToDictionary(api => api.Id, StringComparer.OrdinalIgnoreCase);
        var run = new ApiVerifyRun
        {
            Id = $"run_{Guid.NewGuid():N}",
            PlanId = snapshot.Plan.Id,
            PlanName = snapshot.Plan.Name,
            PlanCategory = snapshot.Plan.Category?.Trim() ?? "",
            EnvironmentId = environment.Id,
            EnvironmentName = environment.Name,
            StartedAt = DateTimeOffset.UtcNow,
            TotalSteps = ApiVerifyDataRows.StepCount(snapshot.Plan),
            Status = "running",
            Passed = true
        };
        run.DataRows = snapshot.Plan.DataRows.Where(r => r.Enabled).Select(r => new ApiVerifyDataRowResult { Id = r.Id, Name = r.Name }).ToList();
        void Publish()
        {
            if (progress is null) return;
            var copy = JsonSerializer.Deserialize<ApiVerifyRun>(JsonSerializer.Serialize(run))!;
            copy.ElapsedMs = (long)(DateTimeOffset.UtcNow - run.StartedAt).TotalMilliseconds;
            RedactRun(copy);
            progress(copy);
        }

        var variables = PlanVariables(snapshot.Plan, environment);
        var parameterValues = snapshot.Plan.Parameters.Where(p => p.Value is not null).ToDictionary(p => p.Name, p => p.Value!, StringComparer.OrdinalIgnoreCase);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        ApiVerifyDataRow? currentRow = null;

        try
        {
            var rows = snapshot.Plan.DataRows.Count == 0 ? new List<ApiVerifyDataRow?> { null }
                : snapshot.Plan.DataRows.Where(r => r.Enabled).Cast<ApiVerifyDataRow?>().ToList();
            foreach (var row in rows)
            {
                currentRow = row;
                cancellationToken.ThrowIfCancellationRequested();
                var plan = row is null ? snapshot.Plan : ApiVerifyDataRows.Materialize(snapshot.Plan, row);
                var rowResult = row is null ? null : run.DataRows.First(r => r.Id == row.Id);
                if (rowResult is not null) rowResult.Status = "running";
                var rowClock = System.Diagnostics.Stopwatch.StartNew();
                var firstResult = run.Steps.Count;
                variables = PlanVariables(plan, environment);
                parameterValues = plan.Parameters.Where(p => p.Value is not null).ToDictionary(p => p.Name, p => p.Value!, StringComparer.OrdinalIgnoreCase);
                var rowCompleted = false;
                try
                {
                    var scenarioFailed = false;
                    foreach (var step in plan.Steps)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (scenarioFailed && !step.AlwaysRun)
                        {
                            run.Steps.Add(new ApiVerifyStepResult
                            {
                                StepId = step.Id,
                                ApiId = step.ApiId,
                                Name = step.Name,
                                DataRowId = row?.Id,
                                DataRowName = row?.Name,
                                Scenario = step.Scenario,
                                Skipped = true,
                                Error = "本场景前置步骤失败，已跳过。"
                            });
                            continue;
                        }
                        run.CurrentStepId = step.Id; run.CurrentStepName = row is null ? step.Name : row.Name + " / " + step.Name;
                        Publish();
                        var api = step.ApiSnapshot ?? apis[step.ApiId];
                        var result = await ExecuteStepAsync(step, api, environment, variables, cancellationToken, parameterValues);
                        result.DataRowId = row?.Id; result.DataRowName = row?.Name;
                        run.Steps.Add(result);
                        Publish();
                        if (!result.Passed)
                        {
                            run.Passed = false;
                            scenarioFailed = true;
                        }
                    }
                    rowCompleted = true;
                }
                finally
                {
                    if (rowResult is not null)
                    {
                        rowResult.ElapsedMs = rowClock.ElapsedMilliseconds;
                        rowResult.Status = cancellationToken.IsCancellationRequested ? "cancelled" : rowCompleted && run.Steps.Skip(firstResult).All(s => s.Passed || s.Skipped) ? "passed" : "failed";
                        rowResult.Variables = variables.ToDictionary(p => p.Key, p => SensitiveNames.Contains(p.Key) || plan.Parameters.Any(x => x.Name.Equals(p.Key, StringComparison.OrdinalIgnoreCase)) ? "***" : Truncate(p.Value, 2048), StringComparer.OrdinalIgnoreCase);
                        Publish();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            run.Passed = false;
            run.Status = "cancelled";
            foreach (var row in run.DataRows.Where(r => r.Status == "queued")) row.Status = "cancelled";
            if (run.Steps.Count == 0 || run.Steps[^1].Error is null)
            {
                run.Steps.Add(new ApiVerifyStepResult
                {
                    DataRowId = currentRow?.Id,
                    DataRowName = currentRow?.Name,
                    Error = "执行计划已取消。",
                    Name = "执行取消",
                    Passed = false
                });
            }
        }
        catch (Exception exception)
        {
            run.Passed = false;
            run.Steps.Add(new ApiVerifyStepResult
            {
                DataRowId = currentRow?.Id,
                DataRowName = currentRow?.Name,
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
            run.Status = run.Status == "cancelled" ? "cancelled" : run.Passed ? "passed" : "failed";
            foreach (var row in run.DataRows.Where(r => r.Status is "running" or "queued")) row.Status = run.Status == "cancelled" ? "cancelled" : "failed";
            run.CurrentStepId = null; run.CurrentStepName = null;
            run.Variables = variables.ToDictionary(
                item => item.Key,
                item => SensitiveNames.Contains(item.Key) || snapshot.Plan.Parameters.Any(p => p.Name.Equals(item.Key, StringComparison.OrdinalIgnoreCase)) ? "***" : Truncate(item.Value, 2048),
                StringComparer.OrdinalIgnoreCase);
            RedactRun(run);

            await store.WriteAsync(state =>
            {
                var workspace = state.Projects.FirstOrDefault(p => p.Id == snapshot.Workspace.ProjectId)?.Workspace;
                // 项目可能在请求执行期间被删除，结果不得写入其他项目。
                if (workspace is null) return false;
                workspace.Runs.Insert(0, run);
                ApiVerifyResultOverview.Remember(workspace, run);
                if (workspace.Runs.Count > 100)
                    workspace.Runs.RemoveRange(100, workspace.Runs.Count - 100);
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

    private async Task<ApiVerifyStepResult> SendStepAsync(
        ApiVerifyStep step,
        ApiVerifyOperation api,
        ApiVerifyEnvironment environment,
        Dictionary<string, string> variables,
        CancellationToken cancellationToken,
        Dictionary<string, JsonNode>? parameterValues = null)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var result = new ApiVerifyStepResult
        {
            StepId = step.Id,
            ApiId = api.Id,
            Name = string.IsNullOrWhiteSpace(step.Name) ? api.Name : step.Name,
            Scenario = step.Scenario,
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
                var body = RenderNode(bodyNode, variables, parameterValues)!;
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
            // ResponseHeadersRead只让HttpClient约束响应头等待，正文读取也须遵守同一超时。
            using var responseTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (client.Timeout != Timeout.InfiniteTimeSpan) responseTimeout.CancelAfter(client.Timeout);
            var responseToken = responseTimeout.Token;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, responseToken);
            await using var responseStream = await response.Content.ReadAsStreamAsync(responseToken);
            using var responseBuffer = new MemoryStream();
            var chunk = new byte[8192];
            int count;
            while ((count = await responseStream.ReadAsync(chunk.AsMemory(), responseToken)) > 0)
            {
                if (responseBuffer.Length + count > 2_000_000) throw new InvalidOperationException("响应超过 2 MB，停止读取。");
                responseBuffer.Write(chunk, 0, count);
            }
            var responseBytes = responseBuffer.ToArray();
            var responseText = Encoding.UTF8.GetString(responseBytes);
            var responseJson = step.Kind == "download" ? JsonSerializer.SerializeToNode(new
            {
                size = responseBytes.Length,
                sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(responseBytes)).ToLowerInvariant(),
                contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream",
                fileName = Path.GetFileName(response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? "download")
            }) : ParseJson(responseText);
            result.StatusCode = (int)response.StatusCode;
            result.ResponseBody = responseJson?.AsJsonElement().Clone();

            foreach (var extraction in step.Extract)
            {
                var value = ReadJsonPath(responseJson, extraction.JsonPath);
                if (value is not null)
                {
                    variables[extraction.Name] = value is JsonValue scalar
                        ? scalar.TryGetValue<string>(out var text) ? text : scalar.ToJsonString()
                        : value.ToJsonString();
                    if (parameterValues is not null) parameterValues[extraction.Name] = value.DeepClone();
                }
            }

            if (!string.IsNullOrWhiteSpace(step.PostScript))
                result.Logs.Add("已读取步骤后置脚本；当前版本使用 Extract 字段完成确定性响应提取。");

            var resolvedAssertions = new List<ApiVerifyAssertion>();
            foreach (var assertion in step.Assertions)
            {
                var resolved = new ApiVerifyAssertion
                {
                    Kind = assertion.Kind,
                    Path = assertion.Path,
                    Operator = assertion.Operator,
                    Message = assertion.Message,
                    Expected = RenderNode(JsonNode.Parse(assertion.Expected.GetRawText()), variables, parameterValues)?.AsJsonElement() ?? JsonSerializer.SerializeToElement<object?>(null)
                };
                resolvedAssertions.Add(resolved);
                result.Assertions.Add(EvaluateAssertion(resolved, response.StatusCode, responseJson, responseText));
            }

            var responseSucceeded = response.StatusCode >= HttpStatusCode.OK && response.StatusCode < HttpStatusCode.MultipleChoices;
            var expectedHttpError = resolvedAssertions.Any(assertion => assertion.Kind == "httpStatus" && assertion.Operator == "equals" &&
                assertion.Expected.ValueKind == JsonValueKind.Number && assertion.Expected.TryGetInt32(out var status) && status == (int)response.StatusCode);
            result.Passed = (responseSucceeded || expectedHttpError) && result.Assertions.All(assertion => assertion.Passed);
            if (!responseSucceeded && !expectedHttpError)
                result.Error = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            result.Error = "请求超时，当前步骤失败。";
            result.Passed = false;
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

    private static Dictionary<string, string> PlanVariables(ApiVerifyPlan plan, ApiVerifyEnvironment environment)
    {
        var variables = new Dictionary<string, string>(environment.Variables, StringComparer.OrdinalIgnoreCase);
        foreach (var p in plan.Parameters.Where(p => p.Value is not null)) variables[p.Name] = GetScalarText(p.Value);
        return variables;
    }

    private static JsonNode ResolveParameters(JsonNode input, ApiVerifyPlan plan)
    {
        var placeholders = FindVariables(input).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(n => n, n => "{{" + n + "}}", StringComparer.OrdinalIgnoreCase);
        var values = plan.Parameters.Where(p => p.Value is not null).ToDictionary(p => p.Name, p => p.Value!, StringComparer.OrdinalIgnoreCase);
        foreach (var p in values) placeholders[p.Key] = GetScalarText(p.Value);
        return RenderNode(input, placeholders, values)!;
    }

    private static List<string> Validate(ApiVerifyPlan plan, ApiVerifyWorkspace workspace, bool forExecution = true)
    {
        var errors = ApiVerifyDataRows.CheckStructure(plan);
        if (forExecution) errors.AddRange(ApiVerifyCompactPolicy.Unsupported(plan));
        if (errors.Count > 0) return errors;
        if (plan.DataRows.Count == 0) return ValidateSingle(plan, workspace, forExecution);
        if (plan.Parameters is null || plan.Steps is null || plan.Parameters.Any(p => p is null) || plan.Steps.Any(s => s is null))
            return new() { "参数和步骤不能为 null。" };
        if (forExecution && !plan.DataRows.Any(r => r.Enabled)) errors.Add("请至少启用一行测试数据。");
        foreach (var row in plan.DataRows)
            errors.AddRange(ValidateSingle(ApiVerifyDataRows.Materialize(plan, row), workspace, forExecution && row.Enabled).Select(e => $"数据行 {row.Name}：{e}"));
        return errors;
    }

    private static List<string> ValidateSingle(ApiVerifyPlan plan, ApiVerifyWorkspace workspace, bool forExecution = true)
    {
        plan = BindEnvironmentInputs(plan, workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId));
        var errors = new List<string>();
        if (forExecution && plan.NeedsReview) errors.Add("接口定义已变更，请复查计划：" + string.Join("；", plan.ReviewReasons));
        if (forExecution && plan.Design?.PendingConfirmations.Count > 0)
            errors.AddRange(plan.Design.PendingConfirmations.Select(p => "业务预期待确认：" + p));
        if (plan.Parameters is null || plan.Parameters.Any(p => p is null)) return new List<string> { "场景参数列表及参数项不能为 null；未填写的 value 可以为 null。" };
        if (plan.Steps is null || plan.Coverage is null || plan.Coverage.Any(c => c is null) || plan.Parameters.Any(p => p.Choices is null) ||
            plan.Steps.Any(s => s is null || s.Input is null || s.Extract is null || s.Assertions is null ||
                s.Extract.Any(e => e is null) || s.Assertions.Any(a => a is null) || s.Poll?.FailureValues is null && s.Poll is not null))
            return new List<string> { "步骤、参数选项、覆盖清单、提取或断言结构无效，不能为 null。" };
        var schemaSource = plan.SchemasSnapshot.ValueKind == JsonValueKind.Object && plan.SchemasSnapshot.GetRawText() != "{}"
            ? plan.SchemasSnapshot : workspace.Schemas;
        if (string.IsNullOrWhiteSpace(plan.Id)) errors.Add("执行计划必须有 ID。");
        if (string.IsNullOrWhiteSpace(plan.Name)) errors.Add("执行计划必须有名称。");
        if (plan.Category is null || plan.Category.Length > 60) errors.Add("测试大分类名称最多 60 字，旧计划可留空。");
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
        var initialVariables = new HashSet<string>((IEnumerable<string>?)environment?.Variables.Keys ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var parameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in plan.Parameters)
        {
            if (p.Type is not ("auto" or "string" or "integer" or "number" or "boolean" or "object" or "array" or "file")) errors.Add("不支持的参数类型：" + p.Name);
            if (p.Type == "file" && p.Value is not null && (p.Value is not JsonObject file || file["fileName"] is null || file["base64"] is null)) errors.Add("文件参数需要 fileName、base64 和可选 contentType：" + p.Name);
            if (p.Value is not null && p.Type is not ("auto" or "file") && !ValidateJsonSchema(p.Value,
                JsonSerializer.SerializeToElement(new { type = p.Type }), workspace.Schemas, p.Name, out var typeError)) errors.Add(typeError);
            if (p.Value is not null && p.Choices.Count > 0 && !p.Choices.Any(c => ApiVerifyJson.DeepEquals(c, p.Value))) errors.Add("参数值不在可选范围内：" + p.Name);
            if (string.IsNullOrWhiteSpace(p.Name) || !Regex.IsMatch(p.Name, "^[A-Za-z_][A-Za-z0-9_]*$") || !parameterNames.Add(p.Name)) errors.Add("待补参数名称为空、非法或重复：" + p.Name);
            if (string.IsNullOrWhiteSpace(p.Description)) errors.Add("场景参数必须说明用途和填写要求：" + p.Name);
            if (p.Value is not null && FindVariables(p.Value).Any()) errors.Add("场景参数值不能再引用其他变量：" + p.Name);
            var uses = plan.Steps.Where(s => FindVariables(s.Input).Contains(p.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            var deliberateEmpty = uses.Count > 0 && uses.All(s => s.AllowInvalidInput) &&
                !plan.Steps.Any(s => s.Assertions.Any(a => FindVariables(JsonNode.Parse(a.Expected.GetRawText())).Contains(p.Name, StringComparer.OrdinalIgnoreCase)));
            if (forExecution && (p.Value is null || !deliberateEmpty && p.Value is JsonValue scalar && scalar.TryGetValue<string>(out var text) && string.IsNullOrWhiteSpace(text)))
                errors.Add($"待补参数 {p.Name}：{p.Description}");
            initialVariables.Add(p.Name);
        }
        var declaredVariables = new HashSet<string>(initialVariables, StringComparer.OrdinalIgnoreCase);
        var scenarios = new HashSet<string>(StringComparer.Ordinal);
        string? scenario = null;
        var hasScenarios = plan.Steps.Any(step => !string.IsNullOrWhiteSpace(step.Scenario));

        foreach (var step in plan.Steps)
        {
            if (hasScenarios && string.IsNullOrWhiteSpace(step.Scenario)) errors.Add($"步骤 {step.Name} 缺少场景名称，不能混用独立场景和旧顺序步骤。");
            if (scenario != step.Scenario)
            {
                scenario = step.Scenario;
                if (!scenarios.Add(scenario)) errors.Add($"场景 {scenario} 的步骤必须连续排列。");
                declaredVariables = new HashSet<string>(initialVariables, StringComparer.OrdinalIgnoreCase);
            }
            if (step.Kind is not ("api" or "manual" or "download")) errors.Add("不支持的步骤类型：" + step.Kind);
            if (string.IsNullOrWhiteSpace(step.Id) || !stepIds.Add(step.Id)) errors.Add($"步骤 ID 为空或重复：{step.Name}。");
            if (step.Kind == "manual")
            {
                if (string.IsNullOrWhiteSpace(step.Instructions)) errors.Add("人工步骤必须保留操作、输入输出和验收逻辑：" + step.Name);
                if (!string.IsNullOrEmpty(step.ApiId) || step.Extract.Count > 0) errors.Add("人工步骤不能冒充接口或自动提取变量：" + step.Name);
                if (forExecution) errors.Add($"待实现或人工衔接步骤 {step.Name}：{step.Instructions}");
                continue;
            }
            if (hasScenarios && step.Assertions.Count == 0) errors.Add($"场景步骤 {step.Name} 必须包含响应断言。");
            if (step.AllowInvalidInput && !HasFailureAssertion(step, plan, forExecution))
                errors.Add($"步骤 {step.Name} 的非法输入负例必须提供明确的 HTTP 错误码或业务失败值断言。");
            var api = step.ApiSnapshot;
            if (api is null && !apis.TryGetValue(step.ApiId, out api))
            {
                errors.Add($"步骤 {step.Name} 引用的接口不存在：{step.ApiId}。");
                continue;
            }
            if (step.Kind == "download" && api.Method != "GET") errors.Add("文件下载仅支持 GET 接口。" + step.Name);
            if (step.Poll is { } poll && (api.Method != "GET" || step.Kind != "api" || string.IsNullOrWhiteSpace(poll.Path) ||
                poll.Equals is null || poll.IntervalMs is < 100 or > 60000 || poll.TimeoutMs is < 100 or > 300000 || poll.MaxAttempts is < 1 or > 300))
                errors.Add("轮询仅支持 GET api 步骤，须设置 JSON 路径、期望值、100–60000ms 间隔、最多300秒超时和1–300次尝试。");
            if (forExecution)
            {
                try
                {
                    if (api.RequestContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) == true)
                        ValidateFileValues(ResolveParameters(step.Input, plan)["body"]);
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException) { errors.Add(step.Name + "：" + e.Message); }
            }

            if (api.RequestContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) == true && api.RequestSchema is { } multipartSchema &&
                parameterNames.Count == plan.Parameters.Count)
            {
                try { ValidateMultipartBody(ResolveParameters(step.Input["body"] ?? new JsonObject(), plan), multipartSchema, schemaSource, step.AllowInvalidInput); }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException) { errors.Add(step.Name + "：" + e.Message); }
            }

            foreach (var parameter in api.Parameters.Where(item => item.Required))
            {
                var containerName = parameter.In == "header" ? "headers" : parameter.In == "cookie" ? "cookies" : parameter.In;
                var input = FindInput(step.Input, containerName);
                var fromEnvironment = parameter.In == "header" && environment?.Headers.ContainsKey(parameter.Name) == true;
                var fromAuth = parameter.In == "header" && parameter.Name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && step.Input["auth"] is JsonObject;
                if (input?[parameter.Name] is null && !fromEnvironment && !fromAuth && (!step.AllowInvalidInput || parameter.In == "path"))
                    errors.Add($"步骤 {step.Name} 缺少必填 {containerName} 参数 {parameter.Name}。");
            }

            if (step.Input.TryGetPropertyValue("body", out var body) && body is not null)
            {
                var contentType = api.RequestContentType;
                if (contentType is null)
                    errors.Add($"步骤 {step.Name} 为无请求体定义的接口设置了 body。");
                else if (!step.AllowInvalidInput && contentType.Contains("json", StringComparison.OrdinalIgnoreCase) &&
                         api.RequestSchema is { } schema &&
                         !ValidateJsonSchema(parameterNames.Count == plan.Parameters.Count && plan.Parameters.All(p => !string.IsNullOrWhiteSpace(p.Name)) ? ResolveParameters(body, plan) : body, schema, schemaSource, api.Id, out var schemaError))
                    errors.Add($"步骤 {step.Name} 请求体未通过 OpenAPI schema 校验：{schemaError}");
            }

            foreach (var name in FindVariables(step.Input).Concat(step.Assertions.SelectMany(a => FindVariables(JsonNode.Parse(a.Expected.GetRawText())))))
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
                else if (parameterNames.Contains(extraction.Name)) errors.Add("提取变量不能覆盖计划参数：" + extraction.Name);
                else declaredVariables.Add(extraction.Name);
            }
        }

        foreach (var item in plan.Coverage)
        {
            if (!string.IsNullOrWhiteSpace(item.Scenario) && !apis.ContainsKey(item.ApiId) && !plan.Steps.Any(s => s.ApiSnapshot?.Id == item.ApiId)) errors.Add("覆盖清单引用未知接口：" + item.ApiId);
            if (string.IsNullOrWhiteSpace(item.Evidence)) errors.Add("覆盖项缺少源码或测例依据：" + item.ApiId);
            if (string.IsNullOrWhiteSpace(item.Scenario))
            {
                if (string.IsNullOrWhiteSpace(item.Reason)) errors.Add("未覆盖项必须说明原因：" + item.ApiId);
            }
            else if (!plan.Steps.Any(s => s.ApiId.Equals(item.ApiId, StringComparison.OrdinalIgnoreCase) && s.Scenario == item.Scenario))
                errors.Add("覆盖项没有对应的可执行场景步骤：" + item.Scenario + " / " + item.ApiId);
        }
        if (plan.Coverage.Count > 0)
            foreach (var step in plan.Steps)
                if (step.Kind != "manual" && !plan.Coverage.Any(c => c.ApiId.Equals(step.ApiId, StringComparison.OrdinalIgnoreCase) && c.Scenario == step.Scenario))
                    errors.Add("场景步骤未列入覆盖清单：" + step.Name);

        return errors;
    }

    private static bool HasFailureAssertion(ApiVerifyStep step, ApiVerifyPlan plan, bool forExecution)
    {
        foreach (var assertion in step.Assertions.Where(a => a.Operator == "equals"))
        {
            if (!forExecution && assertion.Kind == "httpStatus" && assertion.Expected.ValueKind == JsonValueKind.String &&
                plan.Parameters.Any(p => p.Value is null && assertion.Expected.GetString() == "{{" + p.Name + "}}")) return true;
            var value = JsonNode.Parse(assertion.Expected.GetRawText());
            try { if (value is not null) value = ResolveParameters(value, plan); }
            catch (ArgumentException) { continue; }
            if (assertion.Kind == "httpStatus" && value is JsonValue scalar && scalar.TryGetValue<int>(out var status) && status is >= 400 and <= 599) return true;
            if (assertion.Kind == "jsonPath" && value is not null) return true;
        }
        return false;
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
                "integer" => body is JsonValue integerValue && integerValue.GetValueKind() == JsonValueKind.Number && JsonSerializer.SerializeToElement(integerValue).TryGetInt64(out _),
                "number" => body is JsonValue numberValue && numberValue.GetValueKind() == JsonValueKind.Number && JsonSerializer.SerializeToElement(numberValue).TryGetDouble(out _),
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

    private static ApiVerifyAssertionResult EvaluateAssertion(
        ApiVerifyAssertion assertion,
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
                "equals" => ApiVerifyJson.DeepEquals(actual, expected),
                "notEquals" => !ApiVerifyJson.DeepEquals(actual, expected),
                "contains" => actual is JsonArray array && array.Any(item => ApiVerifyJson.DeepEquals(item, expected)) ||
                              actual is JsonValue text && text.TryGetValue<string>(out var value) && value.Contains(expected?.ToString() ?? "", StringComparison.Ordinal),
                "exists" => actual is not null,
                "greaterThan" => TryGetDecimal(actual, out var left) && TryGetDecimal(expected, out var right) && left > right,
                _ => throw new InvalidOperationException($"不支持的断言操作符：{assertion.Operator}。")
            };
            return new ApiVerifyAssertionResult
            {
                Message = assertion.Message,
                Passed = passed,
                Actual = actual?.DeepClone().AsJsonElement()
            };
        }
        catch (Exception exception)
        {
            return new ApiVerifyAssertionResult { Message = assertion.Message, Passed = false, Error = exception.Message };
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
        // 步骤请求头覆盖环境默认值，不能追加成token1,token2交给服务端校验。
        request.Headers.Remove(name);
        request.Content?.Headers.Remove(name);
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
            if (field.Value is JsonObject file && file.ContainsKey("base64"))
            {
                ValidateFileValues(file);
                var content = new ByteArrayContent(Convert.FromBase64String(file["base64"]!.GetValue<string>()));
                content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(file["contentType"]?.GetValue<string>() ?? "application/octet-stream");
                form.Add(content, field.Key, Path.GetFileName(file["fileName"]!.GetValue<string>()));
            }
            else form.Add(new StringContent(GetScalarText(field.Value), Encoding.UTF8), field.Key);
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

    private static JsonNode? RenderNode(JsonNode? node, Dictionary<string, string> variables, Dictionary<string, JsonNode>? parameterValues = null)
    {
        if (node is null) return null;
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            var match = VariablePattern().Match(text);
            if (match.Success && match.Length == text.Length && parameterValues?.TryGetValue(match.Groups["name"].Value, out var parameter) == true) return parameter.DeepClone();
            return JsonValue.Create(Render(text, variables))!;
        }
        if (node is JsonObject obj)
        {
            var result = new JsonObject();
            foreach (var pair in obj) result[pair.Key] = pair.Value is null ? null : RenderNode(pair.Value, variables, parameterValues);
            return result;
        }
        if (node is JsonArray array)
        {
            var result = new JsonArray();
            foreach (var item in array) result.Add(item is null ? null : RenderNode(item, variables, parameterValues));
            return result;
        }
        return node.DeepClone();
    }

    private static void RedactRun(ApiVerifyRun run)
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

    private static readonly HttpRequestOptionsKey<List<string>> CookiePairs = new("ApiVerify.CookiePairs");
    private static readonly Regex VarRegex = new(@"\{\{(?<name>[A-Za-z_][A-Za-z0-9_.-]*)\}\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex JsonRegex = new(@"^(?<name>[A-Za-z_][A-Za-z0-9_-]*)(?:\[(?<index>\d+)\])?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex RouteRegex = new(@"\{[^{}]+\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static Regex VariablePattern() => VarRegex;
    private static Regex JsonPathSegment() => JsonRegex;
    private static Regex PathPlaceholder() => RouteRegex;

    /// <summary>
    /// 可选的审计记录写入委托。调用方只应写入已脱敏后的运行结果。
    /// </summary>
    public delegate Task ApiVerifyRunLogger(ApiVerifyRun redactedRun, CancellationToken cancellationToken);
}

