using System.Collections.Concurrent;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.Extensions.Hosting;

namespace FarmPaperlessService.ApiVerify;

/// <summary>本机后台运行；开始时冻结项目快照，断开页面不取消，明确停止才取消。</summary>
public sealed class ApiVerifyExecutions(ApiVerifyStore store, IServiceScopeFactory scopes, IHostApplicationLifetime lifetime)
{
    private sealed class Active(ApiVerifyExecution value, CancellationTokenSource cancellation)
    {
        internal readonly object Gate = new();
        internal ApiVerifyExecution Value = value;
        internal readonly CancellationTokenSource Cancellation = cancellation;
    }
    private readonly ConcurrentDictionary<string, Active> active = new();
    private readonly SemaphoreSlim startGate = new(1, 1);
    private static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    internal static string BatchRevision(ApiVerifyWorkspace workspace) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { workspace.ProjectId, workspace.Plans, workspace.Environments, workspace.Apis, workspace.Schemas })));

    internal async Task<ApiVerifyExecution> StartAsync(ApiVerifyExecutionRequest request, CancellationToken ct)
    {
        await startGate.WaitAsync(ct);
        try
        {
            if (active.Count >= 4) throw new InvalidOperationException("最多同时执行4个任务，请先停止或等待已有任务完成。");
            var workspace = await store.ReadAsync(s => s.Workspace, ct);
            var plan = workspace.Plans.FirstOrDefault(p => p.Id == request.TargetId);
            var suite = workspace.Suites.FirstOrDefault(p => p.Id == request.TargetId);
            if (request.Kind == "batch")
            {
                if (request.ProjectId != workspace.ProjectId || request.Revision != BatchRevision(workspace))
                    throw new InvalidOperationException("项目、计划或环境已变化，请重新打开批量执行页面确认。");
                if (request.PlanIds is null || request.PlanIds.Count is < 1 or > 50 || request.PlanIds.Any(string.IsNullOrWhiteSpace) || request.PlanIds.Distinct().Count() != request.PlanIds.Count)
                    throw new ArgumentException("每批请选择1–50条不重复的计划。");
                suite = new() { Id = "batch_" + Guid.NewGuid().ToString("N"), Name = "批量执行 · " + request.PlanIds.Count + " 条计划", PlanIds = request.PlanIds.ToList() };
            }
            var errors = request.Kind switch
            {
                "plan" when plan is not null => ApiVerifyRunner.ValidateForExecution(plan, workspace),
                "suite" when suite is not null => ApiVerifySuites.Check(suite, workspace).SelectMany(i => i.Errors.Select(e => i.Name + "：" + e)).ToList(),
                "batch" => ApiVerifySuites.Check(suite!, workspace).SelectMany(i => i.Errors.Select(e => i.Name + "：" + e)).ToList(),
                _ => throw new ArgumentException("计划或测试集不存在。")
            };
            if (errors.Count > 0) throw new InvalidOperationException(string.Join("；", errors));
            var execution = new ApiVerifyExecution { ProjectId = workspace.ProjectId, Kind = request.Kind, TargetId = request.TargetId,
                Name = request.Kind == "plan" ? plan!.Name : suite!.Name,
                SuiteRun = request.Kind == "batch" ? new() { SuiteId = suite!.Id, Name = suite.Name, ProjectId = workspace.ProjectId, Items = ApiVerifySuites.Check(suite, workspace) } : null };
            await store.WriteAsync(s =>
            {
                var target = s.Projects.FirstOrDefault(p => p.Id == workspace.ProjectId)?.Workspace ?? throw new InvalidOperationException("项目已被删除。");
                target.Executions.Insert(0, Copy(execution));
                if (target.Executions.Count > 100) target.Executions.RemoveRange(100, target.Executions.Count - 100);
                return true;
            }, ct);
            var current = new Active(execution, CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping));
            active[execution.Id] = current;
            _ = Task.Run(async () =>
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    if (request.Kind == "plan")
                    {
                        var run = await scope.ServiceProvider.GetRequiredService<ApiVerifyRunner>().RunAsync(plan!.Id, current.Cancellation.Token, workspace.ProjectId,
                            r => { lock (current.Gate) current.Value.Run = Copy(r); }, workspace);
                        lock (current.Gate) { current.Value.Run = run; current.Value.Status = run.Status; }
                    }
                    else
                    {
                        var result = await scope.ServiceProvider.GetRequiredService<ApiVerifySuites>().RunAsync(suite!, workspace, current.Cancellation.Token,
                            (s, r) => { lock (current.Gate) { current.Value.SuiteRun = Copy(s); current.Value.Run = r is null ? null : Copy(r); } });
                        lock (current.Gate) { current.Value.SuiteRun = result; current.Value.Status = result.Status; }
                    }
                }
                catch (Exception e)
                { lock (current.Gate) { current.Value.Status = current.Cancellation.IsCancellationRequested ? "cancelled" : "failed"; current.Value.Error = e.Message; } }
                finally
                {
                    ApiVerifyExecution final;
                    lock (current.Gate) { current.Value.FinishedAt = DateTimeOffset.UtcNow; final = Copy(current.Value); }
                    try
                    {
                        await store.WriteAsync(s =>
                        {
                            var target = s.Projects.FirstOrDefault(p => p.Id == workspace.ProjectId)?.Workspace;
                            if (target is null) return false;
                            var index = target.Executions.FindIndex(e => e.Id == execution.Id);
                            if (index >= 0) target.Executions[index] = final;
                            return true;
                        }, CancellationToken.None);
                    }
                    finally { active.TryRemove(execution.Id, out _); current.Cancellation.Dispose(); }
                }
            });
            return Copy(execution);
        }
        finally { startGate.Release(); }
    }

    internal async Task<ApiVerifyExecution?> GetAsync(string id, CancellationToken ct)
    {
        var projectId = await store.ReadAsync(s => s.ActiveProjectId, ct);
        if (active.TryGetValue(id, out var current))
        { lock (current.Gate) return current.Value.ProjectId == projectId ? Copy(current.Value) : null; }
        return await store.ReadAsync(s => s.Projects.First(p => p.Id == projectId).Workspace.Executions.FirstOrDefault(e => e.Id == id), ct);
    }

    internal async Task<object> CleanupAsync(ApiVerifyCleanupRequest request, CancellationToken ct)
    {
        // Serialize with starts so a selected plan cannot begin between validation and removal.
        await startGate.WaitAsync(ct);
        try
        {
            var tasks = new List<ApiVerifyExecution>();
            foreach (var current in active.Values)
                lock (current.Gate) tasks.Add(Copy(current.Value));
            return await store.WriteAsync(s => ApiVerifyCleanup.Apply(s.Workspace, request, tasks), ct);
        }
        finally { startGate.Release(); }
    }

    internal async Task<bool> StopAsync(string id, CancellationToken ct)
    {
        if (await GetAsync(id, ct) is null) return false;
        if (active.TryGetValue(id, out var current))
        { try { current.Cancellation.Cancel(); } catch (ObjectDisposedException) { } }
        return true;
    }
}
