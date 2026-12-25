using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    /// <summary>
    /// 验证计划中的接口、环境、变量引用和断言操作符。
    /// </summary>
    public async Task<List<string>> ValidateAsync(TestPilotPlan plan, CancellationToken cancellationToken = default)
    {
        return Validate(plan, await store.ReadPlanningAsync(cancellationToken, plan.Id));
    }

    /// <summary>
    /// 不执行网络请求地验证计划并检查它是否引用现有接口和环境。
    /// </summary>
    /// <remarks>允许尚未填写的参数和待确认的业务预期。返回空列表仅表示可以保存，启动任务前仍要执行完整预检。</remarks>
    public static List<string> ValidateForStorage(TestPilotPlan plan, TestPilotWorkspace workspace) =>
        Validate(plan, workspace, forExecution: false);

    /// <summary>检查计划在给定工作区中能否启动，返回所有已发现的阻塞原因。</summary>
    /// <remarks>准备页、批量预检和结果总览共用此入口。校验不发送请求，也无法预测远端业务结果。</remarks>
    internal static List<string> ValidateForExecution(TestPilotPlan plan, TestPilotWorkspace workspace) => Validate(plan, workspace);

    /// <summary>先检查集合结构和当前版本支持的能力，再按单个输入组合校验参数、步骤与断言。</summary>
    private static List<string> Validate(TestPilotPlan plan, TestPilotWorkspace workspace, bool forExecution = true) =>
        Validate(plan, workspace, out _, forExecution);

    internal sealed record BoundGroup(TestPilotDataRow? Row, TestPilotPlan Plan, List<string> Errors);

    private static List<string> Validate(TestPilotPlan plan, TestPilotWorkspace workspace, out List<BoundGroup> groups,
        bool forExecution = true, List<string>? selected = null)
    {
        groups = [];
        var errors = TestPilotDataRows.CheckStructure(plan);
        if (forExecution) errors.AddRange(TestPilotCompactPolicy.Unsupported(plan));
        if (errors.Count == 0 && plan.Checks is { Count: > 0 })
            foreach (var check in plan.Checks)
            {
                var step = plan.Steps?.Find(s => s?.Id == check?.StepId);
                var row = plan.DataRows.Find(r => r.Id == check?.RowId);
                if (check == null || step?.Assertions == null || check.AssertionIndex < 0 ||
                    check.RowId != null && row == null ||
                    check.AssertionIndex >= step.Assertions.Count + (row?.Assertions.GetValueOrDefault(step.Id)?.Count ?? 0))
                    errors.Add("测试点映射须关联有效的数据组、步骤和断言序号。");
            }
        if (errors.Count > 0) return errors;
        if (plan.Profile != null)
        {
            try { (plan, workspace) = ResolveProfile(plan, workspace); }
            catch (ArgumentException ex) { return [ex.Message]; }
        }
        if (selected != null && (selected.Count == 0 || selected.Distinct().Count() != selected.Count ||
            selected.Any(id => !plan.DataRows.Any(r => r.Enabled && r.Id == id))))
            return ["请选择非空、不重复且已启用的数据组。"];
        if (forExecution && plan.Steps is not null && plan.Steps.All(s => s?.Input != null))
        {
            var environment = workspace.Environments.Find(e => e.Id == plan.EnvironmentId);
            errors.AddRange(plan.Steps.Where(s => MissingRole(environment, s)).Select(s => s.AuthRole)
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(RoleMessage));
            errors.AddRange(PendingIssues(plan, workspace));
        }
        if (plan.DataRows.Count == 0)
        {
            errors.AddRange(ValidateSingle(plan, workspace, out var single, forExecution));
            groups.Add(new(null, single, errors));
            return errors;
        }
        if (plan.Parameters is null || plan.Steps is null || plan.Parameters.Any(p => p?.Name is null) ||
            plan.Steps.Any(s => s?.Id is null || s.Assertions is null || s.Assertions.Any(a => a is null)))
            return ["参数、步骤和断言不能为 null。"];
        foreach (var row in plan.DataRows)
        {
            if (forExecution && (!row.Enabled || selected != null && !selected.Contains(row.Id))) continue;
            var expanded = TestPilotDataRows.Materialize(plan, row);
            var rowErrors = ValidateSingle(expanded, workspace, out var bound, forExecution, row);
            if (forExecution) rowErrors.AddRange(row.PendingConfirmations.Select(p => "业务预期待确认：" + p));
            var located = rowErrors.Select(e => $"数据组 {row.Name}（{row.Id}）：{e}").ToList();
            errors.AddRange(located);
            groups.Add(new(row, bound, located));
        }
        if (forExecution && groups.Count == 0) errors.Add("请至少启用一组测试数据。");
        return errors;
    }

    private static bool Conflicting(TestPilotAssertion a, TestPilotAssertion b, TestPilotPlan plan)
    {
        if (a.Kind != b.Kind || a.Kind == "jsonPath" && a.Path != b.Path ||
            a.Operator is not ("equals" or "notEquals" or "arrayLength") ||
            b.Operator is not ("equals" or "notEquals" or "arrayLength")) return false;
        var left = JsonNode.Parse(a.Expected.GetRawText());
        var right = JsonNode.Parse(b.Expected.GetRawText());
        if (left != null) left = ResolveParameters(left, plan);
        if (right != null) right = ResolveParameters(right, plan);
        if (FindVariables(left).Any() || FindVariables(right).Any()) return false;
        var same = TestPilotJson.DeepEquals(left, right);
        if (a.Operator == "arrayLength" || b.Operator == "arrayLength") return a.Operator == b.Operator && !same;
        if (a.Kind == "contains" && !same) return false;
        if (a.Operator != b.Operator) return same;
        return a.Operator == "equals" && !same;
    }

    /// <summary>校验一组参数下的步骤依赖。forExecution 控制是否还要检查执行所需的真实输入与复查状态。</summary>
    private static List<string> ValidateSingle(TestPilotPlan plan, TestPilotWorkspace workspace, out TestPilotPlan boundPlan, bool forExecution, TestPilotDataRow? row = null)
    {
        boundPlan = BindEnvironmentInputs(plan, workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId),
            workspace.Apis, row, out var generatedParameters);
        plan = boundPlan;
        var errors = new List<string>();
        // 草稿允许保留待复查的接口和待确认的业务预期，真正执行前必须解决这些问题。
        if (forExecution && plan.NeedsReview) errors.Add("接口定义已变更，请复查计划：" + string.Join("；", plan.ReviewReasons));
        if (plan.Parameters is null || plan.Parameters.Any(p => p is null)) return new List<string> { "场景参数列表及参数项不能为 null；未填写的 value 可以为 null。" };
        if (plan.Steps is null || plan.Coverage is null || plan.Coverage.Any(c => c is null) || plan.Parameters.Any(p => p.Choices is null) ||
            plan.Steps.Any(s => s is null || s.Input is null || s.Extract is null || s.Assertions is null ||
                s.Extract.Any(e => e is null) || s.Assertions.Any(a => a is null) || s.Poll?.FailureValues is null && s.Poll is not null))
            return new List<string> { "步骤、参数选项、覆盖清单、提取或断言结构无效，不能为 null。" };
        if (plan.Parameters.All(p => !string.IsNullOrWhiteSpace(p.Name)) &&
            plan.Parameters.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == plan.Parameters.Count)
            boundPlan = plan = BindWorkflow(plan, workspace, errors);
        // 步骤快照中的嵌套 $ref 也要用保存时的模型解析，否则修改目录会改变旧计划的预检结果。
        var schemaSource = plan.SchemasSnapshot.ValueKind == JsonValueKind.Object && plan.SchemasSnapshot.EnumerateObject().Any()
            ? plan.SchemasSnapshot : workspace.Schemas;
        if (string.IsNullOrWhiteSpace(plan.Id)) errors.Add("执行计划必须有 ID。");
        if (string.IsNullOrWhiteSpace(plan.Name)) errors.Add("执行计划必须有名称。");
        if (plan.Category is null || plan.Category.Length > 60) errors.Add("测试大分类名称最多 60 字，旧计划可留空。");
        if (plan.Steps.Count == 0) errors.Add("执行计划至少要包含一个步骤。");
        if (plan.Steps.Count > 100) errors.Add("执行计划最多包含 100 个步骤。");
        var environment = workspace.Environments.FirstOrDefault(item => item.Id == plan.EnvironmentId);
        errors.AddRange(CheckResources(plan, workspace, environment));
        if (environment is not null) errors.AddRange(TestPilotRoleCredentials.CheckConfiguration(environment));
        if (environment is null) errors.Add($"未找到环境 {plan.EnvironmentId}。");
        else if (!Uri.TryCreate(environment.BaseUrl, UriKind.Absolute, out var baseUri) ||
                 (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps) ||
                 !string.IsNullOrEmpty(baseUri.UserInfo))
            errors.Add("环境基础地址必须是有效的 HTTP(S) 地址。");

        Dictionary<string, TestPilotOperation>? apis = null;
        Dictionary<string, TestPilotOperation> Catalog() => apis ??= workspace.Apis.ToDictionary(api => api.Id, StringComparer.OrdinalIgnoreCase);
        var stepIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 参数和环境变量在第一步之前可见。后续提取值按步骤加入 declaredVariables，不能提前全量收集。
        var initialVariables = new HashSet<string>((IEnumerable<string>?)environment?.Variables.Keys ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var parameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in plan.Parameters)
        {
            if (string.IsNullOrEmpty(p.Name)) { errors.Add("参数名不能为空。"); continue; }
            if (row?.Values.ContainsKey(p.Name) == true && plan.Steps.Any(s =>
                s.Input["headers"] is JsonObject fields && fields.Any(h => SensitiveHeaders.Contains(h.Key) &&
                    FindVariables(h.Value).Contains(p.Name, StringComparer.OrdinalIgnoreCase))))
                errors.Add($"认证参数 {p.Name} 请由环境或公共输入提供。");
            if (p.Type is not ("auto" or "string" or "integer" or "number" or "boolean" or "object" or "array" or "file")) errors.Add("不支持的参数类型：" + p.Name);
            if (p.Type == "file" && p.Value is not null && (p.Value is not JsonObject file || file["fileName"] is null || file["base64"] is null)) errors.Add("文件参数需要 fileName、base64 和可选 contentType：" + p.Name);
            if (p.Value is not null && p.Type is not ("auto" or "file") && !ValidateJsonSchema(p.Value,
                JsonSerializer.SerializeToElement(new { type = p.Type }), workspace.Schemas, p.Name, out var typeError)) errors.Add(typeError);
            if (p.Value is not null && p.Choices.Count > 0 && !p.Choices.Any(c => TestPilotJson.DeepEquals(c, p.Value))) errors.Add("参数值不在可选范围内：" + p.Name);
            if (string.IsNullOrWhiteSpace(p.Name) || !Regex.IsMatch(p.Name, "^[A-Za-z_][A-Za-z0-9_]*$") || !parameterNames.Add(p.Name)) errors.Add("待补参数名称为空、非法或重复：" + p.Name);
            if (string.IsNullOrWhiteSpace(p.Description)) errors.Add("场景参数必须说明用途和填写要求：" + p.Name);
            if (p.Value is not null && FindVariables(p.Value).Any(name => name != "runKey" || p.Type != "string" ||
                p.Value is not JsonValue value || !value.TryGetValue<string>(out _)))
                errors.Add("场景参数仅允许字符串值引用 {{runKey}}：" + p.Name);
            var uses = plan.Steps.Where(s => FindVariables(s.Input).Contains(p.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            // 数据组可显式传空字符串进行查询。普通计划仍沿用原有的负例规则。
            var deliberateEmpty = row?.Values.ContainsKey(p.Name) == true && p.Type == "string" && p.Value?.ToString() == "" ||
                uses.Count > 0 && uses.All(s => s.AllowInvalidInput) &&
                !plan.Steps.Any(s => s.Assertions.Any(a => FindVariables(JsonNode.Parse(a.Expected.GetRawText())).Contains(p.Name, StringComparer.OrdinalIgnoreCase)));
            if (forExecution && !generatedParameters.Contains(p.Name) && (p.Value is null || !deliberateEmpty && p.Value is JsonValue scalar && scalar.TryGetValue<string>(out var text) && string.IsNullOrWhiteSpace(text)))
                errors.Add($"待补参数 {p.Name}：{p.Description}");
            initialVariables.Add(p.Name);
        }
        var declaredVariables = new HashSet<string>(initialVariables, StringComparer.OrdinalIgnoreCase);
        var pathVariables = new HashSet<string>(parameterNames, StringComparer.OrdinalIgnoreCase);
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
                pathVariables = new HashSet<string>(parameterNames, StringComparer.OrdinalIgnoreCase);
            }
            if (step.Kind is not ("api" or "manual" or "download")) errors.Add("不支持的步骤类型：" + step.Kind);
            if (string.IsNullOrWhiteSpace(step.Id) || !stepIds.Add(step.Id)) errors.Add($"步骤 ID 为空或重复：{step.Name}。");
            if (step.Kind == "manual")
            {
                errors.AddRange(CheckStepRole(step, environment, forExecution: false));
                if (string.IsNullOrWhiteSpace(step.Instructions)) errors.Add("人工步骤必须保留操作、输入输出和验收逻辑：" + step.Name);
                if (!string.IsNullOrEmpty(step.ApiId) || step.Extract.Count > 0) errors.Add("人工步骤不能冒充接口或自动提取变量：" + step.Name);
                if (forExecution) errors.Add($"待实现或人工衔接步骤 {step.Name}：{step.Instructions}");
                continue;
            }
            if (hasScenarios && step.Assertions.Count == 0) errors.Add($"场景步骤 {step.Name} 必须包含响应断言。");
            if (step.AllowInvalidInput && !HasFailureAssertion(step, plan, forExecution))
                errors.Add($"步骤 {step.Name} 的非法输入负例必须提供明确的 HTTP 错误码或业务失败值断言。");
            var api = step.ApiSnapshot;
            if (api is null && !Catalog().TryGetValue(step.ApiId, out api))
            {
                errors.Add($"步骤 {step.Name} 引用的接口不存在：{step.ApiId}。");
                continue;
            }
            if (step.Kind == "download" && api.Method != "GET") errors.Add("文件下载仅支持 GET 接口。" + step.Name);
            // 轮询会重新发送整个步骤，因此仅接受普通 GET。调整范围时同步核对 ExecuteStepAsync 和 MCP 的计划说明。
            if (step.Poll is { } poll && (api.Method != "GET" || step.Kind != "api" || !ValidPath(poll.Path) ||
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

            var signing = SigningScripts.Applies(environment?.Signing, api.Path, step.AuthRole) ? environment!.Signing : null;
            errors.AddRange(CheckStepRole(step, environment, forExecution: false, signing));
            var login = AutomaticLogin(environment, step, signing);
            // 有些 OpenAPI 全局声明 Token 必填，登录和显式免认证接口按环境例外处理。
            var auth = environment?.Authentication;
            var exemptHeader = auth?.Exempt(step.ApiId) == true ? auth.Login?.HeaderName ?? "token" : null;
            if (forExecution && login != null && !login.Matches(workspace.ProjectId, Catalog().GetValueOrDefault(login.ApiId))
                && !errors.Contains(LoginSettings.ChangedMessage))
                errors.Add(LoginSettings.ChangedMessage);
            foreach (var parameter in api.Parameters.Where(item => item.Required))
            {
                if (parameter.In == "header" && (signing?.Generates(parameter.Name) == true ||
                    exemptHeader?.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase) == true ||
                    login?.HeaderName.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase) == true)) continue;
                var containerName = parameter.In == "header" ? "headers" : parameter.In == "cookie" ? "cookies" : parameter.In;
                var input = FindInput(step.Input, containerName);
                // 必填头要按实际发送策略判断来源。选择角色后，不能用本次请求会过滤掉的公共凭据满足必填条件。
                var fromEnvironment = parameter.In == "header" && environment?.Headers.ContainsKey(parameter.Name) == true;
                if (!string.IsNullOrEmpty(step.AuthRole) && parameter.In == "header")
                    fromEnvironment = TestPilotRoleCredentials.Find(environment, step.AuthRole)?.HeaderName.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase) == true ||
                        !TestPilotRoleCredentials.IsAnonymous(step.AuthRole) && TestPilotRoleCredentials.Find(environment, step.AuthRole) is null && SensitiveHeaders.Contains(parameter.Name) ||
                        environment is not null && !IsCredentialHeader(environment, parameter.Name) && environment.Headers.ContainsKey(parameter.Name);
                if (environment != null && (login != null || Exempt(environment, step)) && IsCredentialHeader(environment, parameter.Name))
                    fromEnvironment = false;
                var fromAuth = parameter.In == "header" && parameter.Name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) && step.Input["auth"] is JsonObject;
                if (!(parameter.In == "header" ? input?.Any(h => h.Key.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase) && h.Value is not null) == true : input?[parameter.Name] is not null) && !fromEnvironment && !fromAuth && (!step.AllowInvalidInput || parameter.In == "path"))
                    errors.Add($"步骤 {step.Name} 缺少必填 {containerName} 参数 {parameter.Name}。");
            }

            if (api.RequestBodyRequired && step.Input["body"] is null && !step.AllowInvalidInput)
                errors.Add($"步骤 {step.Name} 缺少必填请求体 body。");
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

            // 先检查输入和断言，再登记当前步骤的提取变量，避免步骤引用自身或后续步骤的输出。
            foreach (var name in FindVariables(step.Input).Concat(step.Assertions.SelectMany(a => FindVariables(JsonNode.Parse(a.Expected.GetRawText())))))
                if (!declaredVariables.Contains(name))
                    errors.Add($"步骤 {step.Name} 使用的变量 {name} 未在环境或之前步骤中声明。");

            var paths = step.Assertions.Where(a => a.Kind == "jsonPath").Select(a => a.Path)
                .Concat(step.Extract.Select(e => e.JsonPath)).Append(step.Poll?.Path).Append(step.Lookup?.MatchesPath);
            foreach (var path in paths)
                foreach (Match match in VariablePattern().Matches(path ?? ""))
                    if (!pathVariables.Contains(match.Groups["name"].Value))
                        errors.Add($"步骤 {step.Name} 的数组筛选须引用计划参数或前序提取值：{match.Value}");

            var firstExtra = step.Assertions.Count - (row?.Assertions.GetValueOrDefault(step.Id)?.Count ?? 0);
            if (plan.Steps.Any(s => s.Transition is { } transition &&
                (transition.BeforeStepId == step.Id || transition.AfterStepId == step.Id))) firstExtra = 1;
            if (parameterNames.Count == plan.Parameters.Count)
            {
                for (var i = firstExtra; i < step.Assertions.Count; i++)
                    if (step.Assertions.Take(i).Any(a => Conflicting(a, step.Assertions[i], plan)))
                        errors.Add($"步骤 {step.Id}（{step.Name}）断言冲突：{step.Assertions[i].Path ?? step.Assertions[i].Kind}。");
            }
            foreach (var assertion in step.Assertions)
            {
                if (assertion.GroupName is { } name && (name.Length is < 1 or > 40 || name is "未分组" or "自动检查" || name.Any(char.IsControl) || name.Contains("{{")))
                    errors.Add($"步骤 {step.Name} 的断言组名须为 1–40 个字符的纯文本，不能包含占位符或使用系统组名“未分组”“自动检查”。");
                if (assertion.Kind == "jsonPath" && !ValidPath(assertion.Path))
                    errors.Add($"步骤 {step.Name} 的 JSON 断言路径无效。");
                if (assertion.Kind == "contains" && (assertion.Operator is not ("equals" or "contains" or "notEquals") ||
                    assertion.Expected.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(assertion.Expected.GetString())))
                    errors.Add($"步骤 {step.Name} 全文包含须使用 equals、contains 或 notEquals，且提供非空字符串。");
                if (assertion.Operator == "arrayLength" && parameterNames.Count == plan.Parameters.Count)
                {
                    var raw = JsonNode.Parse(assertion.Expected.GetRawText());
                    var lengthValue = raw is null ? null : ResolveParameters(raw, plan);
                    if (assertion.Kind != "jsonPath" || !(lengthValue is JsonValue number && number.TryGetValue<int>(out var length) && length >= 0
                        || !forExecution && FindVariables(lengthValue).Any()))
                        errors.Add($"步骤 {step.Name} 的 arrayLength 仅用于 JSON 路径，期望值必须是非负整数。");
                }
                if (assertion.Kind is not ("jsonPath" or "httpStatus" or "contains") || assertion.Operator is not ("equals" or "notEquals" or "contains" or "exists" or "greaterThan" or "arrayLength"))
                    errors.Add($"步骤 {step.Name} 使用不支持的断言类型或操作符。");
            }

            foreach (var extraction in step.Extract)
            {
                if (string.IsNullOrWhiteSpace(extraction.Name) || !ValidPath(extraction.JsonPath))
                    errors.Add($"步骤 {step.Name} 的响应提取必须提供变量名与有效 JSON 路径。");
                else if (parameterNames.Contains(extraction.Name)) errors.Add("提取变量不能覆盖计划参数：" + extraction.Name);
                else
                {
                    declaredVariables.Add(extraction.Name);
                    pathVariables.Add(extraction.Name);
                }
            }
        }

        foreach (var item in plan.Coverage)
        {
            if (!string.IsNullOrWhiteSpace(item.Scenario) && !plan.Steps.Any(s => s.ApiSnapshot?.Id == item.ApiId) && !Catalog().ContainsKey(item.ApiId)) errors.Add("覆盖清单引用未知接口：" + item.ApiId);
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

    /// <summary>检查非法输入用例是否写明 HTTP 错误码或 JSON 路径的等值预期。</summary>
    /// <remarks>这里只检查断言形式。某个业务字段的具体取值是否代表失败，需要根据接口契约判断。</remarks>
    private static bool HasFailureAssertion(TestPilotStep step, TestPilotPlan plan, bool forExecution)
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

    /// <summary>递归检查本地引用、allOf、基础类型、必填字段和数组元素，失败时返回首个错误。</summary>
    /// <remarks>这是执行前的部分结构检查。未实现的关键字不会触发错误，不能把通过预检视为完整的 OpenAPI 合规验证。</remarks>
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

        // required 检查属性是否存在。下面的递归只处理非 null 值，缺失属性与显式 null 的结果可能不同。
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
}
