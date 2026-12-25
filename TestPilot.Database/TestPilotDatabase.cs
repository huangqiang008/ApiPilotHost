using SqlSugar;

namespace TestPilot.Database;

/// <summary>每次操作独占一个连接上下文。数据库须提前创建，空 SQLite 文件由驱动创建。</summary>
public sealed class TestPilotDatabase
{
    public const int SchemaVersion = 6;
    public static IReadOnlyList<Type> Tables { get; } = Array.AsReadOnly<Type>(
    [
        typeof(ProjectRow),
        typeof(WorkspaceRow),
        typeof(AttachmentRow),
        typeof(AttachmentDepRow),
        typeof(ApiRow),
        typeof(EnvironmentRow),
        typeof(ProfileRow),
        typeof(RequestSigningRow),
        typeof(SigningScriptRow),
        typeof(EnvironmentAuthRow),
        typeof(RoleCredentialRow),
        typeof(GenerationRow),
        typeof(PlanRow),
        typeof(PlanApiRow),
        typeof(ExecutionRow),
        typeof(BatchRunRow),
        typeof(BatchItemRow),
        typeof(RunRow),
        typeof(ExecutionScopeRow),
        typeof(LatestResultRow),
    ]);

    public DbType Provider { get; }
    private readonly string connectionString;
    private readonly bool autoCreate;

    public TestPilotDatabase(string provider, string connectionString, bool autoCreate)
    {
        Provider = provider.Trim().ToLowerInvariant() switch
        {
            "sqlite" => DbType.Sqlite,
            "mysql" => DbType.MySql,
            "postgresql" => DbType.PostgreSQL,
            _ => throw new ArgumentException("Database:Provider 仅支持 Sqlite、MySql、PostgreSql。")
        };
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("请设置 Database:ConnectionString。");
        this.connectionString = connectionString;
        this.autoCreate = autoCreate;
    }

    public SqlSugarClient Open() => new(new ConnectionConfig
    {
        DbType = Provider,
        ConnectionString = connectionString,
        IsAutoCloseConnection = true,
        InitKeyType = InitKeyType.Attribute,
        ConfigureExternalServices = new ConfigureExternalServices
        {
            EntityService = (property, column) =>
            {
                if (Provider == DbType.Sqlite && column.IsIdentity) column.DataType = "INTEGER";
                if (Provider == DbType.MySql && (column.DbColumnName.EndsWith("_json") || column.DbColumnName == "token"))
                    column.DataType = "text";
                // 两个路径和项目 ID 组成依赖表主键。路径使用 ASCII，避免超过 MySQL 的索引长度。
                if (Provider == DbType.MySql && (column.DbColumnName.EndsWith("_file") || column.DbColumnName == "storage_key"))
                {
                    column.DataType = "varchar(384) CHARACTER SET ascii COLLATE ascii_bin";
                    column.Length = 0;
                }
                if (Provider == DbType.MySql && (property.PropertyType == typeof(DateTime) || property.PropertyType == typeof(DateTime?)))
                    column.DataType = "datetime(6)";
            }
        }
    });

    public void Initialize()
    {
        using var db = Open();
        var names = db.DbMaintenance.GetTableInfoList(false).Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 工作区升级由文件存储层完成。只建过表、没有工作台记录的旧库也要在写入前识别。
        if ((names.Contains("av_workspace") && db.Queryable<WorkspaceRow>().First() is { } config && config.SchemaVersion != SchemaVersion)
            || (names.Contains("av_api") && !db.DbMaintenance.GetColumnInfosByTableName("av_api", false)
                .Any(c => c.DbColumnName == "id"))
            || (names.Contains("av_attachment") && !db.DbMaintenance.GetColumnInfosByTableName("av_attachment", false)
                .Any(c => c.DbColumnName == "attachment_id" && c.DataType.Contains("int", StringComparison.OrdinalIgnoreCase)))
            || (names.Contains("av_environment") && !db.DbMaintenance.GetColumnInfosByTableName("av_environment", false)
                .Any(c => c.DbColumnName == "headers_json")))
            throw new InvalidOperationException("数据库版本不匹配，请使用已升级的 v6 数据库或空库。");
        foreach (var type in Tables)
        {
            var name = db.EntityMaintenance.GetEntityInfo(type).DbTableName;
            if (names.Contains(name)) continue;
            if (!autoCreate) throw new InvalidOperationException($"数据库缺少 {name}，请先执行建表。");
            db.CodeFirst.InitTables(type);
        }
    }
}
