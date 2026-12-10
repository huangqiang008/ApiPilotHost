using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;

namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// 接口工作台在本机磁盘上的加密状态。
/// </summary>
internal sealed class ApiVerifyState
{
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
    [JsonPropertyName("workspace")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApiVerifyWorkspace? LegacyWorkspace { get; set; }
    public ApiVerifyAiConfigurationRequest Ai { get; set; } = new();
    public bool McpEnabled { get; set; }
    public string McpToken { get; set; } = "";
}

/// <summary>
/// 为单机接口工作台提供受保护的本地持久化。
/// </summary>
public sealed class ApiVerifyStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        MaxDepth = 64
    };

    private readonly string statePath;
    private readonly IDataProtector protector;
    private readonly SemaphoreSlim gate = new(1, 1);
    private ApiVerifyState? state;

    /// <summary>
    /// 创建一个以 Windows 当前用户本地应用数据目录保存的加密工作区。
    /// </summary>
    public ApiVerifyStore(IDataProtectionProvider provider)
    {
        var root = Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR") ??
            Environment.GetEnvironmentVariable("APIPILOT_DATA_DIR");
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FarmPaperlessSercvice",
                "ApiPilot");
        }

        Directory.CreateDirectory(root);
        statePath = Path.Combine(root, "workspace.v1.protected");
        protector = provider.CreateProtector("FarmPaperlessSercvice.ApiPilot.State.v1");
    }

    /// <summary>
    /// 以读操作读取本地工作区状态快照。
    /// </summary>
    internal async Task<T> ReadAsync<T>(Func<ApiVerifyState, T> read, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var current = await LoadAsync(cancellationToken);
            return read(Clone(current));
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// 串行更新本地工作区，并将整个状态加密后原子落盘。
    /// </summary>
    internal async Task<T> WriteAsync<T>(Func<ApiVerifyState, T> write, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var current = Clone(await LoadAsync(cancellationToken));
            var result = write(current);
            current.Workspace.UpdatedAt = DateTimeOffset.UtcNow;
            await SaveAsync(current, cancellationToken);
            state = current;
            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<ApiVerifyState> LoadAsync(CancellationToken cancellationToken)
    {
        if (state is not null) return state;
        if (!File.Exists(statePath))
        {
            state = new ApiVerifyState();
            MigrateProjects(state);
            return state;
        }

        var protectedBytes = await File.ReadAllBytesAsync(statePath, cancellationToken);
        var protectedText = System.Text.Encoding.UTF8.GetString(protectedBytes);
        var clearText = protector.Unprotect(protectedText);
        state = JsonSerializer.Deserialize<ApiVerifyState>(clearText, JsonOptions)
            ?? throw new InvalidDataException("本地 API 工作区数据格式无效。");
        MigrateProjects(state);
        foreach (var project in state.Projects) ApiVerifyOpenApiImporter.CleanCatalog(project.Workspace);
        return state;
    }

    private async Task SaveAsync(ApiVerifyState value, CancellationToken cancellationToken)
    {
        var clearText = JsonSerializer.Serialize(value, JsonOptions);
        var protectedText = protector.Protect(clearText);
        var bytes = System.Text.Encoding.UTF8.GetBytes(protectedText);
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

    private static ApiVerifyState Clone(ApiVerifyState value)
    {
        var json = JsonSerializer.Serialize(value, JsonOptions);
        return JsonSerializer.Deserialize<ApiVerifyState>(json, JsonOptions)
            ?? throw new InvalidDataException("无法复制 API 工作区状态。");
    }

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
