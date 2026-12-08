using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Hosting;

namespace FarmPaperlessService.ApiPilot;

/// <summary>本机后台运行；开始时冻结项目快照，断开页面不取消，明确停止才取消。</summary>
public sealed class ApiPilotExecutions(ApiPilotStore store, IServiceScopeFactory scopes, IHostApplicationLifetime lifetime)
{
    private sealed class Active(ApiPilotExecution value, CancellationTokenSource cancellation)
    {
        internal readonly object Gate = new();
        internal ApiPilotExecution Value = value;
        internal readonly CancellationTokenSource Cancellation = cancellation;
    }
    private readonly ConcurrentDictionary<string, Active> active = new();
    private readonly SemaphoreSlim startGate = new(1, 1);
    private static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    internal async Task<ApiPilotExecution> StartAsync(ApiPilotExecutionRequest request, CancellationToken ct)
    {
        await startGate.WaitAsync(ct);
        try
        {
            if (active.Count >= 4) throw new InvalidOperationException("最多同时执行4个任务，请先停止或等待已有任务完成。");
            var workspace = await store.ReadAsync(s => s.Workspace, ct);
            var plan = workspace.Plans.FirstOrDefault(p => p.Id == request.TargetId);
            var suite = workspace.Suites.FirstOrDefault(p => p.Id == request.TargetId);
            var errors = request.Kind switch
            {
                "plan" when plan is not null => ApiPilotRunner.ValidateForExecution(plan, workspace),
                "suite" when suite is not null => ApiPilotSuites.Check(suite, workspace).SelectMany(i => i.Errors.Select(e => i.Name + "：" + e)).ToList(),
                _ => throw new ArgumentException("计划或测试集不存在。")
            };
            if (errors.Count > 0) throw new InvalidOperationException(string.Join("；", errors));
            var execution = new ApiPilotExecution { ProjectId = workspace.ProjectId, Kind = request.Kind, TargetId = request.TargetId,
                Name = request.Kind == "plan" ? plan!.Name : suite!.Name };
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
                        var run = await scope.ServiceProvider.GetRequiredService<ApiPilotRunner>().RunAsync(plan!.Id, current.Cancellation.Token, workspace.ProjectId,
                            r => { lock (current.Gate) current.Value.Run = Copy(r); }, workspace);
                        lock (current.Gate) { current.Value.Run = run; current.Value.Status = run.Status; }
                    }
                    else
                    {
                        var result = await scope.ServiceProvider.GetRequiredService<ApiPilotSuites>().RunAsync(suite!, workspace, current.Cancellation.Token,
                            (s, r) => { lock (current.Gate) { current.Value.SuiteRun = Copy(s); current.Value.Run = r is null ? null : Copy(r); } });
                        lock (current.Gate) { current.Value.SuiteRun = result; current.Value.Status = result.Status; }
                    }
                }
                catch (Exception e)
                { lock (current.Gate) { current.Value.Status = current.Cancellation.IsCancellationRequested ? "cancelled" : "failed"; current.Value.Error = e.Message; } }
                finally
                {
                    ApiPilotExecution final;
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

    internal async Task<ApiPilotExecution?> GetAsync(string id, CancellationToken ct)
    {
        var projectId = await store.ReadAsync(s => s.ActiveProjectId, ct);
        if (active.TryGetValue(id, out var current))
        { lock (current.Gate) return current.Value.ProjectId == projectId ? Copy(current.Value) : null; }
        return await store.ReadAsync(s => s.Projects.First(p => p.Id == projectId).Workspace.Executions.FirstOrDefault(e => e.Id == id), ct);
    }

    internal async Task<bool> StopAsync(string id, CancellationToken ct)
    {
        if (await GetAsync(id, ct) is null) return false;
        if (active.TryGetValue(id, out var current))
        { try { current.Cancellation.Cancel(); } catch (ObjectDisposedException) { } }
        return true;
    }
}
