namespace TestPilot.Api.Options;

/// <summary>服务启动时读取并验证的部署配置。业务环境和测试凭据保存在数据库中。</summary>
public sealed class TestPilotRuntimeSettings
{
    internal global::TestPilot.Database.TestPilotDatabase Database { get; }
    public int PassedDetailDays => Retention.PassedDetailDays;
    public int FailedDetailDays => Retention.FailedDetailDays;
    public int SummaryDays => Retention.SummaryDays;
    public long DetailBudget => Retention.DetailQuotaMiB * 1024L * 1024;
    public ExecutionOptions Execution { get; }
    public AccessOptions Access { get; }
    public RetentionOptions Retention { get; }
    public string DataRoot { get; }
    public string ProjectDataRoot { get; }
    public string DefaultEnvironmentBaseUrl { get; }
    public int RequestTimeoutSeconds => Execution.RequestTimeoutSeconds;
    /// <summary>所有项目共用的后台任务上限。一个批次占用一个任务名额，内部计划依次执行。</summary>
    public int MaxConcurrentTasks => Execution.MaxConcurrentTasks;
    /// <summary>按项目分别限制计划报告、批次报告和任务记录的保留条数。仍在运行的任务暂时保留。</summary>
    public int HistoryRetentionCount => Execution.HistoryRetentionCount;
    public int SessionHours => Access.SessionHours;
    public int LoginAttemptsPerMinute => Access.LoginAttemptsPerMinute;

    /// <summary>从宿主配置读取并校验默认环境、执行和访问参数，任一显式配置非法时终止初始化。</summary>
    public TestPilotRuntimeSettings(IConfiguration configuration, string? contentRoot = null)
    {
        Execution = ExecutionOptions.Load(configuration);
        Access = AccessOptions.Load(configuration);
        Retention = RetentionOptions.Load(configuration);
        var dataRoot = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR") ??
            Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR");
        // 保留历史密钥目录和数据库文件名，改名不迁移用户数据。
        DataRoot = string.IsNullOrWhiteSpace(dataRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ApiVerify")
            : Path.GetFullPath(dataRoot);
        // 预览和测试显式指定数据目录时，连同项目文件一起隔离。
        ProjectDataRoot = Path.Combine(string.IsNullOrWhiteSpace(dataRoot)
            ? contentRoot ?? Directory.GetCurrentDirectory() : DataRoot, "data");
        var provider = configuration["Database:Provider"] ?? "Sqlite";
        var connection = configuration["Database:ConnectionString"];
        if (provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            var sqlite = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connection ?? "");
            if (string.IsNullOrWhiteSpace(sqlite.DataSource)) sqlite.DataSource = Path.Combine(ProjectDataRoot, "apiverify.db");
            if (Path.GetFullPath(sqlite.DataSource) != Path.Combine(ProjectDataRoot, "apiverify.db"))
                throw new ArgumentException("SQLite 数据库固定在工作台数据目录，使用 TESTPILOT_DATA_DIR 指定目录。");
            sqlite.Pooling = false;
            connection = sqlite.ToString();
        }
        Database = new(provider, connection ?? "", configuration.GetValue("Database:AutoCreateTables", true));
        DefaultEnvironmentBaseUrl = configuration["DefaultEnvironmentBaseUrl"] ?? "http://localhost:8001";
        if (!Uri.TryCreate(DefaultEnvironmentBaseUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("DefaultEnvironmentBaseUrl须为不含凭据、查询参数或片段的HTTP/HTTPS地址。");
    }

    /// <summary>为新项目或尚无环境的工作区创建独立的本机环境。修改部署默认地址不会覆盖已保存的环境。</summary>
    internal TestPilotEnvironment CreateDefaultEnvironment() =>
        new() { Id = "local", Name = "本机开发", BaseUrl = DefaultEnvironmentBaseUrl };

    /// <summary>按最新记录在前的顺序裁剪历史。插入启动记录和写回最终状态后均需调用。</summary>
    internal void TrimExecutions(List<TestPilotExecution> executions)
    {
        // 运行中的任务即使超出保留条数也保留，完成落盘后再回收，避免丢失状态和停止入口。
        for (var index = executions.Count - 1; index >= HistoryRetentionCount; index--)
            if (executions[index].Status != "running") executions.RemoveAt(index);
    }
}
