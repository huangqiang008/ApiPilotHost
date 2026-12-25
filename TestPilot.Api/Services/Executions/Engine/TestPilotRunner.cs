using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

/// <summary>
/// 用已保存的 API 定义执行用户确认过的顺序式业务计划。
/// </summary>
public sealed partial class TestPilotRunner
{
    // SensitiveHeaders 用于请求头覆盖和环境继承，SensitiveNames 用于报告里的字段和变量。
    // 新增认证头时还要核对 TestPilotRoleCredentials 中自定义头的处理。
    private static readonly HashSet<string> SensitiveHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "X-Api-Key", "loginToken", "token"
    };

    private static readonly HashSet<string> SensitiveNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "passwd", "secret", "token", "access_token", "refresh_token", "authorization", "cookie", "api_key", "apikey", "loginToken",
        "openApiSecret", "apiKeyData"
    };

    private readonly HttpClient client;
    private readonly TestPilotStore store;
    private readonly LoginTokenCache loginCache;
    private readonly TestPilotRunLogger? logger;
    private readonly ILogger<TestPilotRunner>? errorLogger;

    /// <summary>
    /// 创建使用调用方注入的 HttpClient 和本地工作区运行器。
    /// </summary>
    public TestPilotRunner(HttpClient client, TestPilotStore store, TestPilotRunLogger? logger = null,
        ILogger<TestPilotRunner>? errorLogger = null, LoginTokenCache? loginCache = null)
    {
        this.client = client;
        this.store = store;
        this.loginCache = loginCache ?? new LoginTokenCache();
        this.logger = logger;
        this.errorLogger = errorLogger;
    }

    /// <summary>
    /// 按接口目录和所选本地环境直接执行单个请求。
    /// </summary>
    public async Task<TestPilotStepResult> TryApiAsync(ApiDebugRequest request, CancellationToken cancellationToken = default)
    {
        var (api, environment, loginApi) = await store.ReadRequestAsync(request, cancellationToken);
        var input = request.Input;
        var variables = new Dictionary<string, string>(environment.Variables, StringComparer.OrdinalIgnoreCase);
        foreach (var (section, value) in input)
        {
            if (section == "body") continue;
            if (section is not ("path" or "query" or "headers" or "cookies") || value is not JsonObject fields)
                throw new BusinessException(FailureKind.Invalid, "请求参数分组无效。");
            foreach (var (key, node) in fields)
            {
                if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl))
                    throw new BusinessException(FailureKind.Invalid, "请求参数名称无效。");
                if (section == "headers" && key.ToLowerInvariant() is "host" or "content-length" or "transfer-encoding" or "connection" or "content-type")
                    throw new BusinessException(FailureKind.Invalid, $"请求头 {key} 由系统管理。");
                if (section == "query") continue;
                string text;
                try { text = Render(GetScalarText(node), variables); }
                catch (InvalidOperationException e) { throw new BusinessException(FailureKind.Invalid, e.Message); }
                if (section == "path" ? text is "." or ".." : text.Any(char.IsControl))
                    throw new BusinessException(FailureKind.Invalid, $"参数 {key} 的值无效。");
            }
        }
        if (api.RequestBodyRequired && input["body"] is null)
            throw new BusinessException(FailureKind.Invalid, "请填写请求体。");

        var step = new TestPilotStep { Id = "try_" + Guid.NewGuid().ToString("N"), ApiId = api.Id, Name = api.Name,
            AuthRole = request.AuthRole ?? "", Input = input };
        var signing = SigningScripts.Applies(environment.Signing, api.Path, step.AuthRole) ? environment.Signing : null;
        if (AutomaticLogin(environment, step, signing) is { } login && !login.Matches(request.ProjectId, loginApi))
            throw new BusinessException(FailureKind.Conflict, LoginSettings.ChangedMessage);
        // 网页调试只发送一次，不参与计划轮询、提取和报告保存。
        var result = await SendStepAsync(step, api, environment, variables, cancellationToken, debug: true);
        RedactStep(result, Secrets(environment));
        return result;
    }

    /// <summary>
    /// 执行一个保存的计划，不支持调用者临时指定 URL 或额外目标主机。
    /// </summary>
    /// <param name="planId">工作区中已保存的计划标识。</param>
    /// <param name="cancellationToken">取消后停止后续请求，仍尝试保存本次运行结果。</param>
    /// <param name="projectId">未传入快照时，指定要读取的项目。省略时使用当前项目。</param>
    /// <param name="progress">同步接收脱敏的进度副本。回调在执行路径上运行，应尽快返回。</param>
    /// <param name="frozenWorkspace">任务启动时读取的工作区。传入后优先使用该快照中的项目、环境和计划。</param>
    /// <returns>已完成、失败或取消的运行报告。找不到计划或预检失败时直接抛出异常，不创建报告。</returns>
    public async Task<TestPilotRun> RunAsync(string planId, CancellationToken cancellationToken = default,
        string? projectId = null, Action<TestPilotRun>? progress = null, TestPilotWorkspace? frozenWorkspace = null)
    {
        // 批量执行时各计划共享启动时的工作区快照，避免中途切换项目或修改环境影响后续请求。
        var workspaceSnapshot = frozenWorkspace ?? await store.ReadPlanningAsync(cancellationToken, planId, projectId);
        var plan = workspaceSnapshot.Plans.FirstOrDefault(p => p.Id == planId) ?? throw new KeyNotFoundException("未找到该执行计划。");
        // 对外委托仍拿到完全独立的副本，内部进度仅读取已经冻结的步骤。
        return await RunPreparedAsync(new Preflight(plan, workspaceSnapshot), cancellationToken, progress is null ? null :
            r => progress(JsonSerializer.Deserialize<TestPilotRun>(JsonSerializer.SerializeToUtf8Bytes(r))!));
    }

    // 绑定后的参数可能含环境凭据。预检对象只在本次执行中传递，不写入进度或工作区。
    internal sealed class Preflight
    {
        internal TestPilotWorkspace Workspace { get; }
        internal TestPilotPlan Plan { get; }
        internal List<string> Errors { get; }

        internal List<BoundGroup> Groups { get; }
        internal RunScope Scope { get; }

        internal Preflight(TestPilotPlan plan, TestPilotWorkspace workspace, List<string>? selected = null,
            string? batchId = null, string mode = "normal")
        {
            Workspace = workspace;
            Plan = plan;
            Errors = Validate(plan, workspace, out var groups, selected: selected);
            Groups = groups;
            Scope = new(RevisionHash.Plan(workspace.ProjectId, plan), RevisionHash.Environment(workspace),
                batchId, plan.DataRows?.Count(r => r?.Enabled == true) ?? 0, groups.Where(g => g.Row != null).Select(g => g.Row!.Id).ToList(), mode);
        }
    }

    internal async Task<TestPilotRun> RunPreparedAsync(Preflight snapshot, CancellationToken cancellationToken, Action<TestPilotRun>? progress = null, bool deferSave = false, Func<Func<Task>, Task>? persist = null, Func<TestPilotRun,Task>? checkpoint = null)
    {
        if (snapshot.Errors.Count > 0) throw new InvalidOperationException("执行计划校验失败：" + string.Join("；", snapshot.Errors));

        var effective = ResolveProfile(snapshot.Plan, snapshot.Workspace);
        var environment = effective.Workspace.Environments.First(item => item.Id == snapshot.Plan.EnvironmentId);
        var secrets = Secrets(environment);
        var apis = snapshot.Plan.Steps.Any(s => s.ApiSnapshot is null)
            ? snapshot.Workspace.Apis.ToDictionary(api => api.Id, StringComparer.OrdinalIgnoreCase) : null;
        var run = new TestPilotRun
        {
            Id = $"run_{Guid.NewGuid():N}",
            PlanId = snapshot.Plan.Id,
            PlanName = snapshot.Plan.Name,
            PlanCategory = snapshot.Plan.Category?.Trim() ?? "",
            EnvironmentId = environment.Id,
            EnvironmentName = environment.Name,
            StartedAt = DateTimeOffset.UtcNow,
            Scope = snapshot.Scope,
            TotalSteps = snapshot.Groups.Sum(g => g.Plan.Steps.Count),
            Status = "running",
            Passed = true
        };
        using var logScope = errorLogger?.BeginScope(new Dictionary<string, object>
        {
            ["PlanId"] = run.PlanId,
            ["RunId"] = run.Id
        });
        run.DataRows = snapshot.Groups.Select(g => g.Row).OfType<TestPilotDataRow>().Select(r => new TestPilotDataRowResult { Id = r.Id, Name = r.Name }).ToList();
        void Publish()
        {
            if (progress is null) return;
            progress(run.Progress());
        }

        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        TestPilotDataRow? currentRow = null;

        try
        {
            // 直接消费预检绑定的副本，避免重新展开时丢失环境凭据。
            foreach (var (row, plan, _) in snapshot.Groups)
            {
                currentRow = row;
                cancellationToken.ThrowIfCancellationRequested();
                var rowResult = row is null ? null : run.DataRows.First(r => r.Id == row.Id);
                if (rowResult is not null)
                {
                    rowResult.Status = "running";
                    if (checkpoint != null) await checkpoint(run.Summary());
                }
                var rowClock = System.Diagnostics.Stopwatch.StartNew();
                var firstResult = run.Steps.Count;
                var runKey = row is null ? run.Id[4..16] : Guid.NewGuid().ToString("N")[..12];
                var parameterValues = plan.Parameters.Where(p => p.Value is not null)
                    .ToDictionary(p => p.Name, p => ParameterValue(p, runKey), StringComparer.OrdinalIgnoreCase);
                variables = PlanVariables(environment, parameterValues);
                var rowCompleted = false;
                try
                {
                    var scenarioFailed = false;
                    var reused = new HashSet<string>();
                    foreach (var step in plan.Steps)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        // 步骤失败后仍尝试 AlwaysRun 清理。上面的取消检查优先，用户停止后连清理请求也不再发出。
                        if (scenarioFailed && !step.AlwaysRun)
                        {
                            run.Steps.Add(new TestPilotStepResult
                            {
                                StepId = step.Id,
                                ApiId = step.ApiId,
                                Name = step.Name,
                                DataRowId = row?.Id,
                                DataRowName = row?.Name,
                                Scenario = step.Scenario,
                                AuthRole = step.AuthRole,
                                Skipped = true,
                                Error = "本场景前置步骤失败，已跳过。"
                            });
                            continue;
                        }
                        var owner = plan.Steps.Find(s => s.Resource?.CleanupStepId == step.Id);
                        if (reused.Contains(step.OnlyWhenCreated ?? step.Id) || owner != null && reused.Contains(owner.Id))
                        {
                            run.Steps.Add(new TestPilotStepResult { StepId = step.Id, ApiId = step.ApiId, Name = step.Name,
                                DataRowId = row?.Id, DataRowName = row?.Name, Skipped = true,
                                Error = "使用已有数据，跳过新建、配置或清理。" });
                            continue;
                        }
                        var resourceIndex = owner == null ? -1 : run.Resources.FindIndex(r => r.RowId == row?.Id && r.StepId == owner.Id);
                        if (owner != null && (owner.Resource!.Policy == "manual" || resourceIndex < 0 || run.Resources[resourceIndex].Key == null))
                        {
                            run.Steps.Add(new TestPilotStepResult { StepId = step.Id, ApiId = step.ApiId, Name = step.Name,
                                DataRowId = row?.Id, DataRowName = row?.Name, Skipped = true,
                                Error = resourceIndex >= 0 && run.Resources[resourceIndex].Key != null
                                    ? "已登记资源，等待手动清理。" : "未确认本组创建的新 ID，未发起清理。" });
                            continue;
                        }
                        run.CurrentStepId = step.Id; run.CurrentStepName = row is null ? step.Name : row.Name + " / " + step.Name;
                        Publish();
                        // 优先使用保存计划时冻结的定义，只有缺少快照的步骤才查询目录。此顺序应与 ValidateSingle 一致。
                        var api = step.ApiSnapshot ?? apis![step.ApiId];
                        if (resourceIndex >= 0)
                        {
                            // 清理请求可能已在远端生效。中途退出时不再提供一键重发。
                            run.Resources[resourceIndex] = run.Resources[resourceIndex] with {
                                Status = "unknown", Detail = "清理结果尚未确认，请核对远端状态。" };
                            if (checkpoint != null) await checkpoint(run.Summary());
                            cancellationToken.ThrowIfCancellationRequested();
                        }
                        var result = await ExecuteStepAsync(step, api, environment, variables, cancellationToken, parameterValues,
                            plan.SchemasSnapshot.ValueKind == JsonValueKind.Object && plan.SchemasSnapshot.EnumerateObject().Any()
                                ? plan.SchemasSnapshot : snapshot.Workspace.Schemas);
                        result.DataRowId = row?.Id; result.DataRowName = row?.Name;
                        if (step.Lookup != null)
                            ResolveSetup(plan, step.Lookup, result, variables, parameterValues, reused);
                        secrets = RedactStep(result, secrets);
                        run.Steps.Add(result);
                        if (step.Resource != null && result.RequestSent)
                        {
                            var asset = Track(step, row?.Id, result, parameterValues, secrets);
                            run.Resources.Add(asset);
                            if (asset.Key == null)
                            {
                                result.Passed = false;
                                result.Error ??= asset.Detail;
                            }
                        }
                        if (resourceIndex >= 0)
                            run.Resources[resourceIndex] = run.Resources[resourceIndex] with {
                                Status = result.Passed && result.StatusCode is >= 200 and < 300 ? "cleaned" :
                                    result.RequestSent && result.StatusCode == null ? "unknown" : "failed",
                                Detail = result.Error ?? $"HTTP {result.StatusCode}" };
                        if (checkpoint != null && (step.Resource != null || resourceIndex >= 0)) await checkpoint(run.Summary());
                        if (!result.Passed)
                        {
                            run.Passed = false;
                            scenarioFailed = true;
                        }
                        Publish();
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    rowCompleted = true;
                }
                finally
                {
                    if (rowResult is not null)
                    {
                        rowResult.ElapsedMs = rowClock.ElapsedMilliseconds;
                        rowResult.Status = cancellationToken.IsCancellationRequested ? "cancelled" : !rowCompleted ? "interrupted" : run.Steps.Skip(firstResult).All(s => s.Passed || s.Skipped) ? "passed" : "failed";
                        rowResult.Variables = variables.ToDictionary(p => p.Key, p => SensitiveNames.Contains(p.Key) || plan.Parameters.Any(x => x.Name.Equals(p.Key, StringComparison.OrdinalIgnoreCase)) ? "***" : Truncate(Mask(p.Value, secrets), 2048), StringComparer.OrdinalIgnoreCase);
                        Publish();
                    }
                }
            }
        }
        // 取消可能发生在请求或轮询间隔中。保留已完成的步骤，并为没有具体错误的中断补一条说明。
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            run.Passed = false;
            run.Status = "cancelled";
            foreach (var row in run.DataRows.Where(r => r.Status == "queued")) row.Status = "not_run";
            if (run.Steps.Count == 0 || run.Steps[^1].Error?.Contains("可能残留测试数据") != true)
            {
                run.Steps.Add(new TestPilotStepResult
                {
                    DataRowId = currentRow?.Id,
                    DataRowName = currentRow?.Name,
                    Error = "执行计划已取消，后续请求和清理已停止，可能残留测试数据。",
                    Name = "执行取消",
                    Passed = false
                });
            }
        }
        catch (Exception exception)
        {
            errorLogger?.LogError(exception, "执行计划异常，当前步骤 {StepId}", run.CurrentStepId);
            run.Passed = false;
            run.Steps.Add(new TestPilotStepResult
            {
                DataRowId = currentRow?.Id,
                DataRowName = currentRow?.Name,
                Error = Mask(exception.Message, secrets),
                Name = "执行器错误",
                Passed = false
            });
        }
        finally
        {
            AddEvidence(snapshot, run, secrets);
            stopwatch.Stop();
            run.ElapsedMs = stopwatch.ElapsedMilliseconds;
            run.FinishedAt = DateTimeOffset.UtcNow;
            run.Status = run.Status == "cancelled" ? "cancelled" : run.Passed ? "passed" : "failed";
            foreach (var row in run.DataRows.Where(r => r.Status is "running" or "queued")) row.Status = row.Status == "queued" ? "not_run" : run.Status == "cancelled" ? "cancelled" : "interrupted";
            run.CurrentStepId = null; run.CurrentStepName = null;
            run.Variables = variables.ToDictionary(
                item => item.Key,
                item => SensitiveNames.Contains(item.Key) || snapshot.Plan.Parameters.Any(p => p.Name.Equals(item.Key, StringComparison.OrdinalIgnoreCase)) ? "***" : Truncate(Mask(item.Value, secrets), 2048),
                StringComparer.OrdinalIgnoreCase);

            if (!deferSave)
            {
                Task Save() => store.WriteAsync(state =>
                {
                    var workspace = state.Projects.First(p => p.Id == snapshot.Workspace.ProjectId).Workspace;
                    store.RememberRun(workspace, run);
                    return true;
                }, projectId: snapshot.Workspace.ProjectId, scope: WriteScope.History);
                if (persist is null) await Save();
                else await persist(Save);
            }

            if (logger is not null)
            {
                try { await logger(run, CancellationToken.None); }
                catch (Exception ex) { errorLogger?.LogError(ex, "写入计划结果回调失败"); }
            }
        }

        return run;
    }

    /// <summary>
    /// 可选的审计记录写入委托。调用方只应写入已脱敏后的运行结果。
    /// </summary>
    public delegate Task TestPilotRunLogger(TestPilotRun redactedRun, CancellationToken cancellationToken);
}
