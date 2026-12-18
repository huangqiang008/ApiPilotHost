using System.Text.Json;
using TestPilot.Database;
using SqlSugar;
using Microsoft.AspNetCore.DataProtection;

namespace TestPilot.Api.Repositories.Storage;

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

    private readonly IDataProtector protector;
    // 读写回调都在同一实例的锁内同步执行。回调内不能再次等待该实例的读写操作。
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly TestPilotDatabase database;
    internal TestPilotRuntimeSettings Settings { get; }

    /// <summary>
    /// 保护环境凭据和附件，密钥由宿主管理。
    /// </summary>
    public TestPilotStore(IDataProtectionProvider provider, TestPilotRuntimeSettings? settings = null)
    {
        Settings = settings ?? new TestPilotRuntimeSettings(new ConfigurationBuilder().Build());
        Directory.CreateDirectory(Settings.ProjectDataRoot);
        if ((File.GetAttributes(Settings.ProjectDataRoot) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("数据目录不能为链接。");
        protector = provider.CreateProtector("ApiVerify.Database.v1");
        database = Settings.Database;
        database.Initialize(MigrateCatalog);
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

    internal Task<TestPilotWorkspace> ReadDashboardAsync(CancellationToken ct) => ReadLockedAsync(s =>
        Clone(s.Workspace.DashboardView()), ct);

    internal Task<TestPilotWorkspace> ReadPlanningAsync(CancellationToken ct, string? planId = null, string? projectId = null) =>
        WithSession(session => session.Planning(projectId, planId), ct);

    internal Task<TestPilotWorkspace> ReadResultsAsync(CancellationToken ct, bool includeSteps = false) =>
        WithSession(session =>
        {
            var w = session.Load(includeSteps).Workspace;
            var view = w.PlanningView();
            view.Runs = includeSteps ? w.Runs : w.Runs.Select(r => r.Summary()).ToList();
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

    internal Task<bool> NeedsDefaultCatalogAsync() => ReadLockedAsync(state => state.Workspace.ProjectId == "local" &&
        !state.Workspace.ApiCatalogInitialized && state.Workspace.Apis.Count == 0, default);

    internal Task<TestPilotProject> ReadCatalogAsync(string projectId, CancellationToken ct) =>
        WithSession(session => session.Catalog(projectId), ct);

    internal Task<(TestPilotOperation? Api, TestPilotEnvironment? Environment)> ReadRequestAsync(
        string apiId, string environmentId, CancellationToken ct) => ReadLockedAsync(s =>
        (s.Workspace.Apis.FirstOrDefault(a => a.Id == apiId) is { } api ? Clone(api) : null,
         s.Workspace.Environments.FirstOrDefault(e => e.Id == environmentId) is { } env ? Clone(env) : null), ct);

    internal Task<string?> SourcePathAsync(CancellationToken ct) => ReadLockedAsync(s => Project(s, null).SourcePath, ct);
    internal Task<List<TestPilotOperation>> ReadApisAsync(CancellationToken ct) => WithSession(session => session.Catalog().Workspace.Apis, ct);
    internal Task<TestPilotOperation?> ReadApiAsync(string id, CancellationToken ct) => WithSession(session =>
        session.Catalog(apiId: id).Workspace.Apis.SingleOrDefault(a => a.Id == id), ct);

    internal Task<string> ActiveProjectIdAsync(CancellationToken ct) => ReadLockedAsync(s => s.ActiveProjectId, ct);
    internal Task<bool> McpEnabledAsync(CancellationToken ct) => ReadLockedAsync(s => s.McpEnabled, ct);

    internal void RememberRun(TestPilotWorkspace workspace, TestPilotRun run)
    {
        workspace.Runs.Insert(0, run);
        TestPilotResultOverview.Remember(workspace, run);
        var limit = Settings.HistoryRetentionCount;
        if (workspace.Runs.Count > limit) workspace.Runs.RemoveRange(limit, workspace.Runs.Count - limit);
    }

    internal Task<TestPilotExecution?> ReadExecutionAsync(string id, CancellationToken ct) =>
        WithSession(session => session.FindExecution(id), ct);

    internal Task<TestPilotRun?> ReadRunAsync(string id, CancellationToken ct, string? projectId = null) =>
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

    internal async Task<T> WriteAsync<T>(Func<TestPilotState, T> write, CancellationToken cancellationToken = default,
        Func<T, bool>? shouldCommit = null, string? projectId = null, bool historyOnly = false)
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
                var session = new Session(this, db, cancellationToken, historyOnly, published);
                var state = session.Load(false);
                var result = write(state);
                if (shouldCommit is not null && !shouldCommit(result))
                {
                    db.Ado.RollbackTran();
                    return result;
                }
                Project(state, projectId).Workspace.UpdatedAt = DateTimeOffset.UtcNow;
                session.Save(state);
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
            catch (IOException) when (attempt < 5) { await Task.Delay(25 * (attempt + 1), ct); }
        }
    }

    private static T Clone<T>(T value) where T : class
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        return JsonSerializer.Deserialize<T>(json, JsonOptions)
            ?? throw new InvalidDataException("无法复制 API 工作区状态。");
    }
}
