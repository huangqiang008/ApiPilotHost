using SqlSugar;

namespace TestPilot.Database;

/// <summary>每次操作独占一个连接上下文。数据库须提前创建，空 SQLite 文件由驱动创建。</summary>
public sealed class TestPilotDatabase
{
    public const int SchemaVersion = 2;
    public static IReadOnlyList<Type> Tables { get; } = Array.AsReadOnly<Type>(
    [
        typeof(ProjectRow),
        typeof(WorkspaceRow),
        typeof(AttachmentRow),
        typeof(AttachmentDepRow),
        typeof(ApiRow),
        typeof(EnvironmentRow),
        typeof(RoleCredentialRow),
        typeof(GenerationRow),
        typeof(PlanRow),
        typeof(PlanApiRow),
        typeof(ExecutionRow),
        typeof(BatchRunRow),
        typeof(BatchItemRow),
        typeof(RunRow),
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
                if (Provider == DbType.MySql && column.DbColumnName.EndsWith("_json"))
                    column.DataType = "longtext";
                if (property.PropertyType == typeof(byte[]))
                {
                    column.DataType = Provider switch
                    {
                        DbType.PostgreSQL => "bytea",
                        DbType.MySql when column.DbColumnName.EndsWith("_cipher") => "mediumblob",
                        DbType.MySql when column.DbColumnName.EndsWith("_hash") || column.DbColumnName == "api_key" => "binary(32)",
                        DbType.MySql => "binary(16)",
                        _ => "blob"
                    };
                }
                if (Provider == DbType.MySql && (property.PropertyType == typeof(DateTime) || property.PropertyType == typeof(DateTime?)))
                    column.DataType = "datetime(6)";
            }
        }
    });

    // 只为缺失的表运行 Code First。已有表的变更必须通过显式升级，避免启动时重建用户表。
    public void Initialize(Action<SqlSugarClient>? migrateCatalog = null)
    {
        using var db = Open();
        var names = db.DbMaintenance.GetTableInfoList(false).Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var type in Tables)
        {
            var name = db.EntityMaintenance.GetEntityInfo(type).DbTableName;
            if (names.Contains(name)) continue;
            if (!autoCreate) throw new InvalidOperationException($"数据库缺少 {name}，请先执行建表。");
            db.CodeFirst.InitTables(type);
        }
        var config = db.Queryable<WorkspaceRow>().First();
        if (config?.SchemaVersion == SchemaVersion) return;
        if (config != null && config.SchemaVersion != 1)
            throw new InvalidOperationException("数据库版本与当前程序不匹配。");
        // 旧版仅执行过 --init-database 时，工作台单例尚不存在。
        if (config == null && !db.DbMaintenance.GetColumnInfosByTableName("av_api", false)
            .Any(c => c.DbColumnName == "spec_file")) return;
        if (!autoCreate || migrateCatalog == null)
            throw new InvalidOperationException("旧接口目录需要升级。请使用原附件目录和密钥，开启 Database:AutoCreateTables 后运行 --init-database。");
        migrateCatalog(db);
    }
}
