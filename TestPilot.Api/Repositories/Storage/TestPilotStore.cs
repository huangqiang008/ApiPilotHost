using System.Text.Json;
using TestPilot.Database;
using SqlSugar;

namespace TestPilot.Api.Repositories.Storage;

internal enum WriteScope { Full, History, Startup }

/// <summary>
/// 按项目组织工作区，读取和写入都使用独立的数据库会话。
/// </summary>
public sealed partial class TestPilotStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        MaxDepth = 64
    };

    // 读写回调都在同一实例的锁内同步执行。回调内不能再次等待该实例的读写操作。
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly TestPilotDatabase database;
    internal TestPilotRuntimeSettings Settings { get; }

    public TestPilotStore(TestPilotRuntimeSettings? settings = null)
    {
        Settings = settings ?? new TestPilotRuntimeSettings(new ConfigurationBuilder().Build());
        Directory.CreateDirectory(Settings.ProjectDataRoot);
        if ((File.GetAttributes(Settings.ProjectDataRoot) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("数据目录不能为链接。");
        database = Settings.Database;
        using var lease = AcquireWriter(CancellationToken.None).GetAwaiter().GetResult();
        UpgradeStorage();
        database.Initialize();
    }

    /// <summary>
    /// 以读操作读取本地工作区状态快照。
    /// </summary>
    /// <remarks>通用回调收到独立的工作区副本，可在锁外修改。高频小查询使用下方的专用入口。</remarks>
    internal Task<T> ReadAsync<T>(Func<TestPilotState, T> read, CancellationToken cancellationToken = default) =>
        WithSession(session =>
        {
            var state = session.Load(true);
            foreach (var project in state.Projects) _ = project.Workspace;
            return read(state);
        }, cancellationToken);

    internal Task<List<TestPilotProjectSummary>> ProjectSummariesAsync(CancellationToken cancellationToken) =>
        WithSession(session => session.Summaries(), cancellationToken);

    internal Task<TestPilotWorkspace> ReadDashboardAsync(CancellationToken ct, bool compact = false, string? projectId = null) =>
        compact ? WithSession(session => session.CompactDashboard(projectId), ct)
                : ReadLockedAsync(s => Clone(Project(s, projectId).Workspace.DashboardView()), ct);

    internal Task<TestPilotWorkspace> ReadPlanningAsync(CancellationToken ct, string? planId = null, string? projectId = null) =>
        WithSession(session => session.Planning(projectId, planId), ct);

    internal Task<TestPilotWorkspace> ReadResultsAsync(CancellationToken ct, string projectId, bool includeSteps = false) =>
        WithSession(session =>
        {
            var w = Project(session.Load(includeSteps), projectId).Workspace;
            var view = w.PlanningView();
            view.Runs = includeSteps ? w.Runs : w.Runs.Select(r => r.Summary()).ToList();
            view.SuiteRuns = w.SuiteRuns;
            view.LatestResults = w.LatestResults;
            view.Executions = w.Executions.Select(e => e.Summary()).ToList();
            return Clone(view);
        }, ct);

    private static TestPilotProject Project(TestPilotState state, string? id) =>
        state.Projects.FirstOrDefault(p => p.Id == (id ?? state.ActiveProjectId)) ?? throw new KeyNotFoundException("项目不存在。");

    internal Task<TestPilotProject> ReadProjectAsync(string? id, CancellationToken ct) => ReadLockedAsync(s =>
    {
        var p = Project(s, id);
        return new TestPilotProject { Id = p.Id, Name = p.Name, SourcePath = p.SourcePath, CreatedAt = p.CreatedAt,
            UpdatedAt = p.UpdatedAt, Workspace = Clone(p.Workspace.PlanningView()) };
    }, ct);

    internal Task<bool> CanImportInitialCatalogAsync() => WithSession(session => session.CanImportInitialCatalog(), default);

    internal Task<TestPilotProject> ReadCatalogAsync(string projectId, CancellationToken ct) =>
        WithSession(session => session.Catalog(projectId), ct);

    internal Task<(TestPilotOperation Api, TestPilotEnvironment Environment, TestPilotOperation? LoginApi)> ReadRequestAsync(
        ApiDebugRequest request, CancellationToken ct) => WithSession(session => session.DebugTarget(request), ct);

    internal Task<string?> SourcePathAsync(CancellationToken ct, string projectId) => ReadLockedAsync(s => Project(s, projectId).SourcePath, ct);
    internal Task<List<TestPilotOperation>> ReadApisAsync(CancellationToken ct, string projectId) => WithSession(session => session.Catalog(projectId).Workspace.Apis, ct);
    internal Task<TestPilotOperation?> ReadApiAsync(string id, CancellationToken ct, string projectId) => WithSession(session =>
        session.Catalog(projectId, id).Workspace.Apis.SingleOrDefault(a => a.Id == id), ct);

    internal Task<string> ActiveProjectIdAsync(CancellationToken ct) => ReadLockedAsync(s => s.ActiveProjectId, ct);
    internal Task<bool> McpEnabledAsync(CancellationToken ct) => ReadLockedAsync(s => s.McpEnabled, ct);

    internal void RememberRun(TestPilotWorkspace workspace, TestPilotRun run)
    {
        workspace.Runs.Insert(0, run);
        TestPilotResultOverview.Remember(workspace, run);
        var limit = Settings.HistoryRetentionCount;
        if (workspace.Runs.Count > limit) workspace.Runs.RemoveRange(limit, workspace.Runs.Count - limit);
    }

    internal Task<TestPilotExecution?> ReadExecutionAsync(string id, CancellationToken ct, string projectId) =>
        WithSession(session => session.FindExecution(id, projectId), ct);

    internal Task<CoverageDetails?> ReadCoverageAsync(string id, CancellationToken ct, string projectId) =>
        WithSession(session => session.FindCoverage(id, projectId), ct);

    internal Task<TestPilotRun?> ReadRunAsync(string id, CancellationToken ct, string projectId) =>
        WithSession(session => session.FindRun(id, projectId), ct);

    private Task<T> ReadLockedAsync<T>(Func<TestPilotState, T> read, CancellationToken ct) =>
        WithSession(session => read(session.Load(false)), ct);

    private async Task<T> WithSession<T>(Func<Session,T> action, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            using var db = database.Open();
            return action(new Session(this, db, ct));
        }
        finally { gate.Release(); }
    }

    // 目标项目的解析、版本检查和写入在同一个事务内完成。禁止缺省到其他项目。
    internal Task<T> WriteWorkspaceAsync<T>(string? projectId, Func<TestPilotWorkspace, T> write, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw new BusinessException(FailureKind.Invalid, "请指定项目 ID。");
        return WriteAsync(state => write(Project(state, projectId).Workspace), ct, projectId: projectId);
    }

    internal Task<T> WriteAsync<T>(Func<TestPilotState, T> write, CancellationToken cancellationToken = default,
        Func<T, bool>? shouldCommit = null, string? projectId = null, WriteScope scope = WriteScope.Full, bool touchWorkspace = true)
        => WriteSession(session =>
        {
            var state = session.Load(false);
            var result = write(state);
            if (shouldCommit is not null && !shouldCommit(result)) return (result, false);
            if (touchWorkspace) Project(state, projectId).Workspace.UpdatedAt = DateTimeOffset.UtcNow;
            session.Save(state);
            return (result, true);
        }, cancellationToken, scope);

    internal Task SaveCheckpointAsync(string projectId, string executionId, TestPilotRun checkpoint) =>
        WriteSession(session =>
        {
            session.WriteCheckpoint(projectId, executionId, checkpoint);
            return (true, true);
        }, CancellationToken.None, WriteScope.History);

    private async Task<T> WriteSession<T>(Func<Session, (T Result, bool Commit)> change, CancellationToken cancellationToken, WriteScope scope)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            // 串行化同一附件目录中的写者，防止清理器与文件发布交错。
            using var lease = await AcquireWriter(cancellationToken);
            using var db = database.Open();
            db.Ado.BeginTran();
            var published = new List<string>();
            var committing = false;
            try
            {
                var session = new Session(this, db, cancellationToken, scope, published);
                var (result, commit) = change(session);
                if (!commit)
                {
                    db.Ado.RollbackTran();
                    Session.RemoveFiles(published);
                    return result;
                }
                cancellationToken.ThrowIfCancellationRequested();
                committing = true;
                db.Ado.CommitTran();
                session.Cleanup();
                return result;
            }
            catch
            {
                db.Ado.RollbackTran();
                // 提交结果不确定时保留文件，防止删除数据库已引用的内容。
                if (!committing) Session.RemoveFiles(published);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    private async Task<FileStream> AcquireWriter(CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return File.Open(Path.Combine(Settings.ProjectDataRoot, "writer.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 5) { await Task.Delay(25 * (attempt + 1), ct).ConfigureAwait(false); }
        }
    }

    private static T Clone<T>(T value) where T : class
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        var copy = JsonSerializer.Deserialize<T>(json, JsonOptions)
            ?? throw new InvalidDataException("无法复制 API 工作区状态。");
        // 共享值不参与工作区对外序列化，但在内部预检、MCP 上下文和报告核对时仍需可用。
        if (value is TestPilotWorkspace workspace && copy is TestPilotWorkspace view && workspace.Profiles.Count > 0)
            view.Profiles = Clone(workspace.Profiles);
        return copy;
    }
}
