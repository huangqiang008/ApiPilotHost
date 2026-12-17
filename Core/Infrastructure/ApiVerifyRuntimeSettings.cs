namespace FarmPaperlessService.ApiVerify;

/// <summary>服务启动时读取并验证的部署配置。业务环境和测试凭据保存在工作台的 JSON 文件中。</summary>
public sealed class ApiVerifyRuntimeSettings
{
    public string DataRoot { get; }
    public string ProjectDataRoot { get; }
    public string DefaultEnvironmentBaseUrl { get; }
    public int RequestTimeoutSeconds { get; }
    /// <summary>所有项目共用的后台任务上限。一个批次占用一个任务名额，内部计划依次执行。</summary>
    public int MaxConcurrentTasks { get; }
    /// <summary>按项目分别限制计划报告、批次报告和任务记录的保留条数。仍在运行的任务暂时保留。</summary>
    public int HistoryRetentionCount { get; }
    public int SessionHours { get; }
    public int LoginAttemptsPerMinute { get; }

    /// <summary>从宿主配置读取并校验默认环境、执行和访问参数，任一显式配置非法时终止初始化。</summary>
    public ApiVerifyRuntimeSettings(IConfiguration configuration, string? contentRoot = null)
    {
        var dataRoot = Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR");
        DataRoot = string.IsNullOrWhiteSpace(dataRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ApiVerify")
            : Path.GetFullPath(dataRoot);
        // 预览和测试显式指定数据目录时，连同项目文件一起隔离。
        ProjectDataRoot = Path.Combine(string.IsNullOrWhiteSpace(dataRoot)
            ? contentRoot ?? Directory.GetCurrentDirectory() : DataRoot, "data");
        DefaultEnvironmentBaseUrl = configuration["DefaultEnvironmentBaseUrl"] ?? "http://localhost:8001";
        if (!Uri.TryCreate(DefaultEnvironmentBaseUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("DefaultEnvironmentBaseUrl须为不含凭据、查询参数或片段的HTTP/HTTPS地址。");
        RequestTimeoutSeconds = Read(configuration, "Execution:RequestTimeoutSeconds", 60, 1, 3600);
        MaxConcurrentTasks = Read(configuration, "Execution:MaxConcurrentTasks", 4, 1, 64);
        HistoryRetentionCount = Read(configuration, "Execution:HistoryRetentionCount", 100, 1, 10000);
        SessionHours = Read(configuration, "Access:SessionHours", 8, 1, 168);
        LoginAttemptsPerMinute = Read(configuration, "Access:LoginAttemptsPerMinute", 5, 1, 1000);
    }

    /// <summary>仅在配置键缺失时使用默认值。显式提供的空值、非整数或越界值会阻止启动，方便定位配置错误。</summary>
    private static int Read(IConfiguration configuration, string key, int fallback, int minimum, int maximum)
    {
        var text = configuration[key];
        if (text is null) return fallback;
        if (!int.TryParse(text, out var value) || value < minimum || value > maximum)
            throw new ArgumentException($"{key}须为{minimum}–{maximum}之间的整数。");
        return value;
    }

    /// <summary>为新项目或尚无环境的工作区创建独立的本机环境。修改部署默认地址不会覆盖已保存的环境。</summary>
    internal ApiVerifyEnvironment CreateDefaultEnvironment() =>
        new() { Id = "local", Name = "本机开发", BaseUrl = DefaultEnvironmentBaseUrl };

    /// <summary>按最新记录在前的顺序裁剪历史。插入启动记录和写回最终状态后均需调用。</summary>
    internal void TrimExecutions(List<ApiVerifyExecution> executions)
    {
        // 运行中的任务即使超出保留条数也保留，完成落盘后再回收，避免丢失状态和停止入口。
        for (var index = executions.Count - 1; index >= HistoryRetentionCount; index--)
            if (executions[index].Status != "running") executions.RemoveAt(index);
    }
}
