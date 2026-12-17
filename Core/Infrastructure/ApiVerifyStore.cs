using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;

namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// 接口工作台在本机磁盘上的工作区状态。
/// </summary>
internal sealed class ApiVerifyState
{
    /// <summary>持久化以项目为单位。Workspace 只是当前项目的快捷访问属性，不单独写入文件。</summary>
    public List<ApiVerifyProject> Projects { get; set; } = new();
    public string ActiveProjectId { get; set; } = "local";
    [JsonIgnore]
    public ApiVerifyWorkspace Workspace
    {
        get => Projects.FirstOrDefault(project => project.Id == ActiveProjectId)?.Workspace ?? Projects[0].Workspace;
        set
        {
            var project = Projects.FirstOrDefault(candidate => candidate.Id == ActiveProjectId);
            if (project is null) Projects.Add(new ApiVerifyProject { Id = ActiveProjectId, Workspace = value });
            else project.Workspace = value;
        }
    }
    // 旧文件只有顶层 workspace。加载时将它迁入 Projects，后续保存只写多项目结构。
    [JsonPropertyName("workspace")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApiVerifyWorkspace? LegacyWorkspace { get; set; }
    public ApiVerifyAiConfigurationRequest Ai { get; set; } = new();
    public bool McpEnabled { get; set; }
    public string McpToken { get; set; } = "";
}

/// <summary>
/// 为单机接口工作台提供本地 JSON 持久化。
/// </summary>
public sealed partial class ApiVerifyStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        MaxDepth = 64
    };

    private readonly string statePath;
    private readonly IDataProtector protector;
    // 读写回调都在同一实例的锁内同步执行。回调内不能再次等待该实例的读写操作。
    private readonly SemaphoreSlim gate = new(1, 1);
    private ApiVerifyState? state;
    internal ApiVerifyRuntimeSettings Settings { get; }

    /// <summary>
    /// 全局配置和各项目数据位于工作台 data 下。仅迁移旧版数据时使用解密器。
    /// </summary>
    public ApiVerifyStore(IDataProtectionProvider provider, ApiVerifyRuntimeSettings? settings = null)
    {
        Settings = settings ?? new ApiVerifyRuntimeSettings(new ConfigurationBuilder().Build());
        Directory.CreateDirectory(Settings.ProjectDataRoot);
        RejectLink(Settings.ProjectDataRoot);
        statePath = Path.Combine(Settings.ProjectDataRoot, "workspace.json");
        protector = provider.CreateProtector("ApiVerify.State.v1");
    }

    /// <summary>
    /// 以读操作读取本地工作区状态快照。
    /// </summary>
    /// <remarks>通用回调收到独立的工作区副本，可在锁外修改。高频小查询使用下方的专用入口。</remarks>
    internal Task<T> ReadAsync<T>(Func<ApiVerifyState, T> read, CancellationToken cancellationToken = default) =>
        ReadLockedAsync(current => read(Clone(current)), cancellationToken);

    internal Task<List<ApiVerifyProjectSummary>> ProjectSummariesAsync(CancellationToken cancellationToken) =>
        ReadLockedAsync(state => state.Projects.Select(project => new ApiVerifyProjectSummary
        {
            Id = project.Id,
            Name = project.Name,
            SourcePath = project.SourcePath,
            DataDirectory = Path.Combine(Settings.ProjectDataRoot, folders.GetValueOrDefault(project.Id) ?? ProjectFolder(project.Name)),
            ApiCount = project.Workspace.Apis.Count,
            PlanCount = project.Workspace.Plans.Count,
            EnvironmentCount = project.Workspace.Environments.Count,
            RunCount = project.Workspace.Runs.Count,
            Active = project.Id == state.ActiveProjectId
        }).ToList(), cancellationToken);

    internal Task<ApiVerifyWorkspace> ReadDashboardAsync(CancellationToken ct) => ReadLockedAsync(s =>
    {
        var w = s.Workspace;
        var view = w.PlanningView();
        view.EnvironmentRevision = ApiVerifyController.PreparationEnvironmentRevision(w);
        view.Plans = w.Plans.Select(p => p.WithoutFileContents()).ToList();
        view.Runs = w.Runs.Take(50).Select(r => r.Summary()).ToList();
        view.Executions = w.Executions.Select(e => e.Summary()).ToList();
        view.LatestResults = w.LatestResults;
        return Clone(view);
    }, ct);

    internal Task<ApiVerifyWorkspace> ReadPlanningAsync(CancellationToken ct, string? planId = null, string? projectId = null) =>
        ReadLockedAsync(s => Clone(Project(s, projectId).Workspace.PlanningView(planId)), ct);

    internal Task<ApiVerifyWorkspace> ReadResultsAsync(CancellationToken ct, bool includeSteps = false) =>
        ReadLockedAsync(s =>
        {
            var w = s.Workspace;
            var view = w.PlanningView();
            view.Runs = includeSteps ? w.Runs : w.Runs.Select(r => r.Summary()).ToList();
            view.LatestResults = w.LatestResults;
            view.Executions = w.Executions.Select(e => e.Summary()).ToList();
            return Clone(view);
        }, ct);

    private static ApiVerifyProject Project(ApiVerifyState state, string? id) =>
        state.Projects.FirstOrDefault(p => p.Id == (id ?? state.ActiveProjectId)) ?? throw new KeyNotFoundException("项目不存在。");

    internal Task<ApiVerifyProject> ReadProjectAsync(string? id, CancellationToken ct) => ReadLockedAsync(s =>
    {
        var p = Project(s, id);
        return new ApiVerifyProject { Id = p.Id, Name = p.Name, SourcePath = p.SourcePath, CreatedAt = p.CreatedAt,
            UpdatedAt = p.UpdatedAt, Workspace = Clone(p.Workspace.PlanningView()) };
    }, ct);

    internal Task<bool> NeedsDefaultCatalogAsync() => ReadLockedAsync(state => state.Workspace.ProjectId == "local" &&
        !state.Workspace.ApiCatalogInitialized && state.Workspace.Apis.Count == 0, default);

    internal Task<ApiVerifyProject> ReadCatalogAsync(string projectId, CancellationToken ct) => ReadLockedAsync(s =>
    {
        var p = Project(s, projectId);
        return new ApiVerifyProject { Id = p.Id, Name = p.Name, SourcePath = p.SourcePath,
            Workspace = new() { ProjectId = p.Id, Apis = Clone(p.Workspace.Apis), Schemas = p.Workspace.Schemas.Clone() } };
    }, ct);

    internal Task<(ApiVerifyOperation? Api, ApiVerifyEnvironment? Environment)> ReadRequestAsync(
        string apiId, string environmentId, CancellationToken ct) => ReadLockedAsync(s =>
        (s.Workspace.Apis.FirstOrDefault(a => a.Id == apiId) is { } api ? Clone(api) : null,
         s.Workspace.Environments.FirstOrDefault(e => e.Id == environmentId) is { } env ? Clone(env) : null), ct);

    internal Task<string?> SourcePathAsync(CancellationToken ct) => ReadLockedAsync(s => Project(s, null).SourcePath, ct);
    internal Task<List<ApiVerifyOperation>> ReadApisAsync(CancellationToken ct) => ReadLockedAsync(s => Clone(s.Workspace.Apis), ct);
    internal Task<ApiVerifyOperation?> ReadApiAsync(string id, CancellationToken ct) => ReadLockedAsync(s =>
        s.Workspace.Apis.FirstOrDefault(a => a.Id == id) is { } api ? Clone(api) : null, ct);

    internal Task<string> ActiveProjectIdAsync(CancellationToken ct) => ReadLockedAsync(s => s.ActiveProjectId, ct);
    internal Task<bool> McpEnabledAsync(CancellationToken ct) => ReadLockedAsync(s => s.McpEnabled, ct);

    internal void RememberRun(ApiVerifyWorkspace workspace, ApiVerifyRun run)
    {
        workspace.Runs.Insert(0, run);
        ApiVerifyResultOverview.Remember(workspace, run);
        var limit = Settings.HistoryRetentionCount;
        if (workspace.Runs.Count > limit) workspace.Runs.RemoveRange(limit, workspace.Runs.Count - limit);
    }

    internal Task<ApiVerifyExecution?> ReadExecutionAsync(string id, CancellationToken ct) =>
        ReadLockedAsync(s => s.Workspace.Executions.FirstOrDefault(e => e.Id == id) is { } found ? Clone(found) : null, ct);

    internal Task<ApiVerifyRun?> ReadRunAsync(string id, CancellationToken ct, string? projectId = null) =>
        ReadLockedAsync(s => (projectId is null || s.ActiveProjectId == projectId) &&
            s.Workspace.Runs.FirstOrDefault(r => r.Id == id) is { } found ? Clone(found) : null, ct);

    // 仅限本类内部使用。锁内读取缓存，只允许返回不可变值或已复制的记录。
    private async Task<T> ReadLockedAsync<T>(Func<ApiVerifyState, T> read, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return read(await LoadAsync(ct)); }
        finally { gate.Release(); }
    }

    /// <summary>
    /// 串行更新本地工作区，以 JSON 索引的原子替换作为提交点。
    /// </summary>
    /// <remarks>默认始终保存，包括回调返回 false 时。显式提供 shouldCommit 且判定无需提交时，丢弃副本并返回结果，不更新时间。
    /// 返回值可能引用已提交的缓存对象，调用方后续修改应另走写入流程。</remarks>
    internal async Task<T> WriteAsync<T>(Func<ApiVerifyState, T> write, CancellationToken cancellationToken = default,
        Func<T, bool>? shouldCommit = null, string? projectId = null)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            // 先在副本上执行整批修改。回调或保存抛出异常时，后续读取仍能看到上次成功保存的状态。
            var current = Clone(await LoadAsync(cancellationToken));
            var result = write(current);
            if (shouldCommit is not null && !shouldCommit(result)) return result;
            Project(current, projectId).Workspace.UpdatedAt = DateTimeOffset.UtcNow;
            await SaveAsync(current, cancellationToken);
            state = current;
            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>首次读取负责迁移旧结构和整理接口说明，后续直接使用缓存。</summary>
    private async Task<ApiVerifyState> LoadAsync(CancellationToken cancellationToken)
    {
        if (state is not null) return state;
        var loaded = await ReadStorageAsync(cancellationToken);
        foreach (var project in loaded.Projects)
        {
            ApiVerifyOpenApiImporter.CleanCatalog(project.Workspace);
            RestorePlanOrder(project.Workspace.Plans);
        }
        return state = loaded;
    }

    // 旧版逐条插到首位，同一生成批次的创建时间因而倒序。只修复连续且可确认倒序的批次。
    private static void RestorePlanOrder(List<ApiVerifyPlan> plans)
    {
        for (var start = 0; start < plans.Count;)
        {
            var generationId = plans[start].GenerationId;
            if (string.IsNullOrWhiteSpace(generationId)) { start++; continue; }
            var end = start + 1;
            var descending = true;
            while (end < plans.Count && plans[end].GenerationId == generationId)
            {
                if (plans[end].CreatedAt > plans[end - 1].CreatedAt) descending = false;
                end++;
            }
            if (descending && plans[start].CreatedAt > plans[end - 1].CreatedAt)
                plans.Reverse(start, end - start);
            start = end;
        }
    }

    /// <summary>同目录原子替换索引。替换成功即提交，清理残留文件失败不改变提交结果。</summary>
    private async Task CommitIndexAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        var temporaryPath = $"{statePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, bytes, cancellationToken);
            for (var attempt = 0; ; attempt++)
            {
                try { File.Move(temporaryPath, statePath, overwrite: true); break; }
                // Windows 文件检查程序可能短暂占用替换目标；持续拒绝访问仍向调用方报错。
                catch (Exception exception) when (OperatingSystem.IsWindows() && attempt < 5 &&
                    exception is IOException or UnauthorizedAccessException && (exception.HResult & 0xffff) is 5 or 32 or 33)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(25 * (attempt + 1)), cancellationToken);
                }
            }
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try { File.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static T Clone<T>(T value) where T : class
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        return JsonSerializer.Deserialize<T>(json, JsonOptions)
            ?? throw new InvalidDataException("无法复制 API 工作区状态。");
    }

    /// <summary>将单工作区文件迁入项目列表，并修正工作区所属项目和当前项目的引用。新建空状态也通过这里创建默认项目。</summary>
    private static void MigrateProjects(ApiVerifyState value)
    {
        value.Projects ??= new List<ApiVerifyProject>();
        if (value.Projects.Count == 0)
        {
            var workspace = value.LegacyWorkspace ?? new ApiVerifyWorkspace();
            var id = string.IsNullOrWhiteSpace(workspace.ProjectId) ? "local" : workspace.ProjectId;
            value.Projects.Add(new ApiVerifyProject { Id = id, Name = "默认项目", Workspace = workspace });
            value.ActiveProjectId = id;
        }
        foreach (var project in value.Projects)
        {
            project.Workspace ??= new ApiVerifyWorkspace();
            project.Workspace.ProjectId = project.Id;
        }
        if (!value.Projects.Any(project => project.Id == value.ActiveProjectId))
            value.ActiveProjectId = value.Projects[0].Id;
        value.LegacyWorkspace = null;
    }
}
