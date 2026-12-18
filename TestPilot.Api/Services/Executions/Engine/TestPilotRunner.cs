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
        "password", "passwd", "secret", "token", "access_token", "refresh_token", "authorization", "cookie", "api_key", "apikey", "loginToken"
    };

    private readonly HttpClient client;
    private readonly TestPilotStore store;
    private readonly TestPilotRunLogger? logger;
    private readonly ILogger<TestPilotRunner>? errorLogger;

    /// <summary>
    /// 创建使用调用方注入的 HttpClient 和本地工作区运行器。
    /// </summary>
    public TestPilotRunner(HttpClient client, TestPilotStore store, TestPilotRunLogger? logger = null,
        ILogger<TestPilotRunner>? errorLogger = null)
    {
        this.client = client;
        this.store = store;
        this.logger = logger;
        this.errorLogger = errorLogger;
    }

    /// <summary>
    /// 按接口目录和所选本地环境直接执行单个请求。
    /// </summary>
    public async Task<TestPilotStepResult> TryApiAsync(ApiDebugRequest request, CancellationToken cancellationToken = default)
    {
        var (api, environment) = await store.ReadRequestAsync(request, cancellationToken);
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

        var step = new TestPilotStep { Id = "try_" + Guid.NewGuid().ToString("N"), ApiId = api.Id, Name = api.Name, Input = input };
        // 网页调试只发送一次，不参与计划轮询、提取和报告保存。
        var result = await SendStepAsync(step, api, environment, variables, cancellationToken, debug: true);
        RedactStep(result);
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

        internal Preflight(TestPilotPlan plan, TestPilotWorkspace workspace)
        {
            Workspace = workspace;
            Errors = Validate(plan, workspace, out var boundPlan);
            Plan = boundPlan;
        }
    }

    internal async Task<TestPilotRun> RunPreparedAsync(Preflight snapshot, CancellationToken cancellationToken, Action<TestPilotRun>? progress = null, bool deferSave = false, Func<Func<Task>, Task>? persist = null)
    {
        if (snapshot.Errors.Count > 0) throw new InvalidOperationException("执行计划校验失败：" + string.Join("；", snapshot.Errors));

        var environment = snapshot.Workspace.Environments.First(item => item.Id == snapshot.Plan.EnvironmentId);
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
            TotalSteps = TestPilotDataRows.StepCount(snapshot.Plan),
            Status = "running",
            Passed = true
        };
        using var logScope = errorLogger?.BeginScope(new Dictionary<string, object>
        {
            ["PlanId"] = run.PlanId,
            ["RunId"] = run.Id
        });
        run.DataRows = snapshot.Plan.DataRows.Where(r => r.Enabled).Select(r => new TestPilotDataRowResult { Id = r.Id, Name = r.Name }).ToList();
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
            // 普通计划用一个空行标记进入循环一次。旧数据行逻辑仅为兼容保留，当前执行入口已由 CompactPolicy 拦截。
            var rows = snapshot.Plan.DataRows.Count == 0 ? new List<TestPilotDataRow?> { null }
                : snapshot.Plan.DataRows.Where(r => r.Enabled).Cast<TestPilotDataRow?>().ToList();
            foreach (var row in rows)
            {
                currentRow = row;
                cancellationToken.ThrowIfCancellationRequested();
                var plan = row is null ? snapshot.Plan : TestPilotDataRows.Materialize(snapshot.Plan, row);
                var rowResult = row is null ? null : run.DataRows.First(r => r.Id == row.Id);
                if (rowResult is not null) rowResult.Status = "running";
                var rowClock = System.Diagnostics.Stopwatch.StartNew();
                var firstResult = run.Steps.Count;
                var parameterValues = plan.Parameters.Where(p => p.Value is not null)
                    .ToDictionary(p => p.Name, p => ParameterValue(p, run.Id[4..16]), StringComparer.OrdinalIgnoreCase);
                variables = PlanVariables(environment, parameterValues);
                var rowCompleted = false;
                try
                {
                    var scenarioFailed = false;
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
                        run.CurrentStepId = step.Id; run.CurrentStepName = row is null ? step.Name : row.Name + " / " + step.Name;
                        Publish();
                        // 优先使用保存计划时冻结的定义，只有缺少快照的步骤才查询目录。此顺序应与 ValidateSingle 一致。
                        var api = step.ApiSnapshot ?? apis![step.ApiId];
                        var result = await ExecuteStepAsync(step, api, environment, variables, cancellationToken, parameterValues);
                        result.DataRowId = row?.Id; result.DataRowName = row?.Name;
                        RedactStep(result);
                        run.Steps.Add(result);
                        if (!result.Passed)
                        {
                            run.Passed = false;
                            scenarioFailed = true;
                        }
                        Publish();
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
        // 取消可能发生在请求或轮询间隔中。保留已完成的步骤，并为没有具体错误的中断补一条说明。
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            run.Passed = false;
            run.Status = "cancelled";
            foreach (var row in run.DataRows.Where(r => r.Status == "queued")) row.Status = "cancelled";
            if (run.Steps.Count == 0 || run.Steps[^1].Error is null)
            {
                run.Steps.Add(new TestPilotStepResult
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
            errorLogger?.LogError(exception, "执行计划异常，当前步骤 {StepId}", run.CurrentStepId);
            run.Passed = false;
            run.Steps.Add(new TestPilotStepResult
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

            if (!deferSave)
            {
                Task Save() => store.WriteAsync(state =>
                {
                    var workspace = state.Projects.First(p => p.Id == snapshot.Workspace.ProjectId).Workspace;
                    store.RememberRun(workspace, run);
                    return true;
                }, projectId: snapshot.Workspace.ProjectId, historyOnly: true);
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
