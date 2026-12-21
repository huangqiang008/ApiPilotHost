using System.Collections.Concurrent;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TestPilot.Api.Services.Executions;

/// <summary>本机后台运行；开始时冻结项目快照，断开页面不取消，明确停止才取消。</summary>
public sealed class TestPilotExecutions(TestPilotStore store, IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, ILogger<TestPilotExecutions>? logger = null)
{
    /// <summary>并发字典负责按 ID 找到任务，Gate 负责保护同一任务内需要一起更新和读取的进度字段。</summary>
    private sealed class Active(TestPilotExecution value, CancellationTokenSource cancellation)
    {
        internal bool StopRequested;
        internal readonly object Gate = new();
        internal TestPilotExecution Value = value;
        internal readonly CancellationTokenSource Cancellation = cancellation;
    }
    private readonly ConcurrentDictionary<string, Active> active = new();
    private readonly ConcurrentDictionary<string, TestPilotExecution> unsavedFailures = new();
    // 并发上限检查和任务登记必须串行完成，后台执行本身不持有这把锁。
    private readonly SemaphoreSlim startGate = new(1, 1);
    private static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value))!;
    internal static string SingleRevision(TestPilotWorkspace workspace, TestPilotPlan plan, List<string>? selected = null) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            workspace.ProjectId, plan, selected, mode = "normal",
            environment = workspace.Environments.FirstOrDefault(e => e.Id == plan.EnvironmentId),
            apis = plan.Steps.Where(s => s.ApiSnapshot is null)
                .Select(step => workspace.Apis.FirstOrDefault(a => a.Id.Equals(step.ApiId, StringComparison.OrdinalIgnoreCase))),
            schemas = plan.SchemasSnapshot.ValueKind == JsonValueKind.Object && plan.SchemasSnapshot.EnumerateObject().Any()
                ? (JsonElement?)null : TestPilotSchemaReferences.Collect(plan.Steps.Select(s => s.ApiSnapshot ??
                    workspace.Apis.FirstOrDefault(a => a.Id.Equals(s.ApiId, StringComparison.OrdinalIgnoreCase))).OfType<TestPilotOperation>(), workspace.Schemas)
        })));

    internal sealed class Conflict(string message) : InvalidOperationException(message);

    /// <summary>计算批量确认页的版本。计划、环境或接口定义变更后须重新确认，新增历史报告不影响版本。</summary>
    internal static string BatchRevision(TestPilotWorkspace workspace) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { workspace.ProjectId, workspace.Plans, workspace.Environments, workspace.Apis, workspace.Schemas })));

    internal static string ConfirmedBatchRevision(TestPilotWorkspace workspace, TestPilotExecutionRequest request, CoverageBuild? build)
    {
        if (request.Mode is not ("coverage" or "normal") || request.DataRowIds != null ||
            request.Selections?.Any(pair => !request.PlanIds.Contains(pair.Key) || pair.Value == null) == true)
            throw new ArgumentException("执行模式或数据组选择无效。");
        if (request.Mode == "normal" && request.Selections == null)
            return BatchRevision(workspace);
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            Revision = BatchRevision(workspace), request.PlanIds, request.Mode, request.Selections, build?.Fingerprint
        })));
    }

    /// <summary>校验任务并持久化启动记录，登记到内存后交给后台执行。返回的 ID 用于后续查询或停止任务。</summary>
    /// <remarks>ct 只控制启动阶段。后台任务有独立的取消源和服务作用域，不能依赖发起请求的生命周期。</remarks>
    internal async Task<TestPilotExecution> StartAsync(TestPilotExecutionRequest request, CancellationToken ct)
    {
        await startGate.WaitAsync(ct);
        try
        {
            if (active.Count >= store.Settings.MaxConcurrentTasks)
                throw new InvalidOperationException($"最多同时执行{store.Settings.MaxConcurrentTasks}个任务，请先停止或等待已有任务完成。");
            // 从同一份快照解析目标、核对版本、完成预检并执行。任务记录和报告则要合并回最新工作区。
            TestPilotRunner.Preflight? single = null;
            TestPilotSuites.Preflight? batch = null;
            var execution = await store.WriteWorkspaceAsync(request.ProjectId, target =>
            {
                var workspace = target.PlanningView(request.Kind == "plan" ? request.TargetId : null);
                if (request.ProjectId != workspace.ProjectId)
                    throw new Conflict("项目已变化，请刷新后重新确认。");
                var plan = workspace.Plans.FirstOrDefault(p => p.Id == request.TargetId);
                TestPilotSuite? suite = null;
                if (request.Kind == "batch")
                {
                    if (request.PlanIds is null || request.PlanIds.Count is < 1 or > 100 || request.PlanIds.Any(string.IsNullOrWhiteSpace) || request.PlanIds.Distinct().Count() != request.PlanIds.Count)
                        throw new ArgumentException("每批请选择1–100条不重复的计划。");
                    // 临时批次借用测试集的顺序执行逻辑，不加入工作区的已保存测试集。
                    suite = new() { Id = "batch_" + Guid.NewGuid().ToString("N"), Name = "批量执行 · " + request.PlanIds.Count + " 条计划", PlanIds = request.PlanIds.ToList() };
                }
                if (request.Kind == "plan" && plan is not null)
                {
                    if (request.Mode != "normal" || request.Selections != null || request.Revision != SingleRevision(workspace, plan, request.DataRowIds))
                        throw new Conflict("计划或环境已变化，请重新校验并确认执行目标。");
                    single = new(plan, workspace, request.DataRowIds);
                    if (single.Errors.Count > 0) throw new InvalidOperationException(string.Join("；", single.Errors));
                }
                else if (suite is not null)
                {
                    batch = TestPilotSuites.Preflight.Prepare(suite, workspace, request);
                    if (request.Revision != ConfirmedBatchRevision(workspace, request, batch.Run.Coverage.Build))
                        throw new Conflict("项目、计划、数据组、模式、构建或环境已变化，请重新确认。");
                }
                else throw new ArgumentException("计划或测试集不存在。");

                var record = new TestPilotExecution { ProjectId = workspace.ProjectId, Kind = request.Kind, TargetId = request.TargetId,
                    Scope = single?.Scope, Name = single?.Plan.Name ?? batch!.Run.Name,
                    SuiteRun = request.Kind == "batch" ? Copy(batch!.Run) : null };
                target.Executions.Insert(0, Copy(record));
                store.Settings.TrimExecutions(target.Executions);
                return record;
            }, ct);
            // 请求结束后任务继续运行。服务关闭和用户主动停止都能取消任务，浏览器断开不会取消。
            var current = new Active(execution, CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping));
            active[execution.Id] = current;
            var initial = Copy(execution);
            _ = Task.Run(() => ExecuteAsync(current, single, batch));
            return initial;
        }
        finally { startGate.Release(); }
    }

    private async Task ExecuteAsync(Active current, TestPilotRunner.Preflight? single, TestPilotSuites.Preflight? batch)
    {
        var execution = current.Value;
        // 只记录每组开始时的脱敏摘要。服务异常退出后标记中断，不能重放请求。
        Task Checkpoint(TestPilotRun report) => Persist(() => store.WriteAsync(s =>
        {
            var workspace = s.Projects.First(p => p.Id == execution.ProjectId).Workspace;
            workspace.Executions.Single(e => e.Id == execution.Id).Checkpoint = report;
            return true;
        }, projectId: execution.ProjectId, scope: WriteScope.History));

        // 磁盘暂时不可写时只重试同一份报告或终态。绝不再次调用业务步骤。
        async Task Persist(Func<Task> save)
        {
            var delay = 250;
            while (true)
            {
                try { await save(); break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (lifetime.ApplicationStopping.IsCancellationRequested) throw;
                    lock (current.Gate) execution.PersistencePending = true;
                    logger?.LogWarning(e, "任务 {Id} 保存失败，{Delay}ms 后重试", execution.Id, delay);
                    await Task.Delay(delay, lifetime.ApplicationStopping);
                    delay = Math.Min(delay * 2, 10000);
                }
            }
            lock (current.Gate) execution.PersistencePending = false;
        }

        try
        {
            try
            {
                using var scope = scopes.CreateScope();
                if (single is not null)
                {
                    var run = await scope.ServiceProvider.GetRequiredService<TestPilotRunner>().RunPreparedAsync(
                        single, current.Cancellation.Token, r => { lock (current.Gate) execution.Run = r; }, deferSave: true, checkpoint: Checkpoint);
                    lock (current.Gate) { execution.Run = run; execution.Status = run.Status; execution.PersistencePending = true; }
                }
                else
                {
                    var result = await scope.ServiceProvider.GetRequiredService<TestPilotSuites>().RunPreparedAsync(
                        batch!, current.Cancellation.Token,
                        (s, r) => { lock (current.Gate) { execution.SuiteRun = Copy(s); execution.Run = r; } }, Persist, Checkpoint);
                    lock (current.Gate) { execution.SuiteRun = result; execution.Status = result.Status; execution.PersistencePending = true; }
                }
            }
            catch (Exception e)
            {
                if (!current.Cancellation.IsCancellationRequested)
                    logger?.LogError(e, "后台任务 {Id} 执行异常", execution.Id);
                lock (current.Gate)
                {
                    execution.Status = current.Cancellation.IsCancellationRequested ? "cancelled" : "failed";
                    execution.Error = e.Message;
                    execution.PersistencePending = true;
                }
            }
            TestPilotExecution final;
            lock (current.Gate)
            {
                execution.FinishedAt = DateTimeOffset.UtcNow;
                final = Copy(execution);
                final.PersistencePending = false;
            }
            // 单计划报告与任务终态一起提交，批次的逐项报告已独立保存。
            await Persist(() => store.WriteAsync(s =>
            {
                var target = s.Projects.First(p => p.Id == final.ProjectId).Workspace;
                var index = target.Executions.FindIndex(e => e.Id == final.Id);
                if (index < 0) throw new InvalidOperationException("找不到启动记录。");
                if (single is not null && final.Run is { FinishedAt: var end } run && end != default)
                    store.RememberRun(target, run);
                target.Executions[index] = final;
                store.Settings.TrimExecutions(target.Executions);
                return true;
            }, projectId: final.ProjectId, scope: WriteScope.History));
        }
        catch (Exception e)
        {
            logger?.LogError(e, "无法保存任务 {Id} 的最终状态", execution.Id);
            // 若完整报告无法序列化，仍尝试把启动记录标记为失败，避免项目一直被占用。
            var failure = new TestPilotExecution { Scope = execution.Scope, Id = execution.Id, ProjectId = execution.ProjectId, Kind = execution.Kind,
                Name = execution.Name, TargetId = execution.TargetId, StartedAt = execution.StartedAt, FinishedAt = DateTimeOffset.UtcNow,
                Status = "failed", Error = "任务终态保存失败：" + e.Message };
            lock (current.Gate) current.Value = failure;
            try
            {
                await store.WriteAsync(s =>
                {
                    var target = s.Projects.FirstOrDefault(p => p.Id == failure.ProjectId)?.Workspace;
                    var index = target?.Executions.FindIndex(item => item.Id == failure.Id) ?? -1;
                    if (index < 0) return false;
                    target!.Executions[index] = failure;
                    return true;
                }, shouldCommit: saved => saved, projectId: failure.ProjectId, scope: WriteScope.History);
            }
            catch (Exception fallback)
            {
                logger?.LogError(fallback, "无法写入任务 {Id} 的失败状态", failure.Id);
                unsavedFailures[failure.Id] = failure;
            }
        }
        finally
        {
            active.TryRemove(execution.Id, out _);
            current.Cancellation.Dispose();
        }
    }

    /// <summary>先限定到请求指定的项目，再优先读取内存进度。任务退出内存后回退到工作区中的记录。</summary>
    internal async Task<TestPilotExecution?> GetAsync(string id, CancellationToken ct, string projectId)
    {
        if (!active.TryGetValue(id, out var current))
        {
            var saved = await store.ReadExecutionAsync(id, ct, projectId);
            return saved?.Status == "running" && unsavedFailures.TryGetValue(id, out var failure) &&
                failure.ProjectId == saved.ProjectId ? Copy(failure) : saved;
        }
        lock (current.Gate) return current.Value.ProjectId == projectId ? Copy(current.Value) : null;
    }

    /// <summary>收集运行中和排队中的任务供删除校验。逐个复制后即释放任务锁，避免持有任务锁等待工作区写入。</summary>
    internal async Task<CleanupDto> CleanupAsync(TestPilotCleanupRequest request, CancellationToken ct)
    {
        // 清理和任务启动共用同一把锁，避免检查通过后、实际删除前又有任务引用所选计划。
        await startGate.WaitAsync(ct);
        try
        {
            var tasks = new List<TestPilotExecution>();
            foreach (var current in active.Values)
                lock (current.Gate) tasks.Add(Copy(current.Value.Summary()));
            return await store.WriteWorkspaceAsync(request.ProjectId, workspace => TestPilotCleanup.Apply(workspace, request, tasks), ct);
        }
        finally { startGate.Release(); }
    }

    internal async Task<bool> StopAsync(string id, CancellationToken ct, string projectId)
    {
        if (!active.TryGetValue(id, out var current) || current.Value.ProjectId != projectId) return false;
        lock (current.Gate)
        {
            if (current.Value.Status != "running" || current.StopRequested) return false;
            current.StopRequested = true;
        }
        try { await current.Cancellation.CancelAsync(); return true; }
        catch (ObjectDisposedException) { return false; }
    }
}
