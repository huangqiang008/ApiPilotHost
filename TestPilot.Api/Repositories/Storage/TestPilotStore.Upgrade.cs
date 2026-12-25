using SqlSugar;
using System.Text.Json;
using TestPilot.Database;

namespace TestPilot.Api.Repositories.Storage;

public sealed partial class TestPilotStore
{
    private sealed record LegacyField(string Table, string Key, string Name, string Kind);
    private static readonly LegacyField[] LegacyFields =
    [
        new("av_project", "project_id", "schemas", "catalogmodels"),
        new("av_project", "project_id", "scan", "scan"),
        new("av_api", "id", "spec", "apispec"),
        new("av_execution_scope", "scope_id", "scope", "scope")
    ];

    // 与工作区写入共用文件锁。远程数据库再用会话锁，MySQL DDL 隐式提交也不释放。
    private void UpgradeStorage()
    {
        using var db = database.Open();
        db.CurrentConnectionConfig.IsAutoCloseConnection = false;
        var tables = db.DbMaintenance.GetTableInfoList(false).Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Has(string table, string name) => tables.Contains(table) &&
            db.DbMaintenance.GetColumnInfosByTableName(table, false).Any(c => c.DbColumnName == name);
        int? Version() => tables.Contains("av_workspace") ? db.Queryable<WorkspaceRow>().First()?.SchemaVersion : null;
        var version = Version();
        var marker = Path.Combine(Settings.ProjectDataRoot, "upgrade-v5-v6.txt");
        if (version == TestPilotDatabase.SchemaVersion)
        {
            if (LegacyFields.Any(f => tables.Contains(f.Table) && (!Has(f.Table, f.Name + "_file") || Has(f.Table, f.Name + "_json"))) ||
                !Has("av_environment", "private_file"))
                throw new InvalidDataException("数据库版本与 v6 文件引用列不匹配，请核对升级记录与备份。");
            return;
        }
        if (version == null && !LegacyFields.Any(f => Has(f.Table, f.Name + "_json")) &&
            !(tables.Contains("av_project") && File.Exists(marker))) return;
        if (version is not (5 or null)) return;
        if (!Has("av_api", "id") || !Has("av_attachment", "attachment_id") || !Has("av_environment", "headers_json"))
            throw new InvalidOperationException("数据库版本不匹配，不能安全升级到 v6。");

        if (database.Provider == DbType.MySql && db.Ado.GetInt("SELECT GET_LOCK('testpilot_v6', 30)") != 1)
            throw new IOException("无法获取升级锁。");
        if (database.Provider == DbType.PostgreSQL) db.Ado.ExecuteCommand("SELECT pg_advisory_lock(90317006)");
        try
        {
            if (Version() == TestPilotDatabase.SchemaVersion) return;
            var fields = LegacyFields.Where(f => tables.Contains(f.Table)).ToArray();
            foreach (var f in fields)
                if (!Has(f.Table, f.Name + "_json") && !Has(f.Table, f.Name + "_file"))
                    throw new InvalidDataException($"缺少升级源列 {f.Table}.{f.Name}");
            if (fields.All(f => Has(f.Table, f.Name + "_json")) && !Has("av_environment", "private_file"))
            {
                var backup = BackupV5(db, tables);
                var temp = marker + "." + Guid.NewGuid().ToString("N");
                File.WriteAllText(temp, backup);
                File.Move(temp, marker, true);
            }
            else
            {
                if (!File.Exists(marker) || File.GetAttributes(marker).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("未找到升级备份记录，禁止继续清除旧字段。请核对数据目录。");
                var lines = File.ReadAllLines(marker);
                if (lines.Length != 2 || !System.Text.RegularExpressions.Regex.IsMatch(lines[0], @"^backup-v5-[0-9]{14}-[0-9a-f]{32}\z"))
                    throw new InvalidDataException("升级备份记录无效。");
                VerifyBackup(Path.Combine(Settings.ProjectDataRoot, lines[0]), lines[1]);
            }
            // 部分较早的 v5 环境未安装签名、登录及范围扩展表。
            foreach (var extension in new[] { typeof(EnvironmentAuthRow), typeof(SigningScriptRow), typeof(RequestSigningRow),
                typeof(ExecutionScopeRow), typeof(ProfileRow) })
                if (!tables.Contains(db.EntityMaintenance.GetEntityInfo(extension).DbTableName)) db.CodeFirst.InitTables(extension);
            var type = database.Provider == DbType.MySql ? "varchar(384) CHARACTER SET ascii COLLATE ascii_bin" : "varchar(384)";
            void Add(string table, string column)
            {
                if (!Has(table, column)) db.Ado.ExecuteCommand($"ALTER TABLE {table} ADD COLUMN {column} {type} NULL");
            }
            Add("av_environment", "private_file");
            foreach (var f in fields) Add(f.Table, f.Name + "_file");
            var remaining = fields.Where(f => Has(f.Table, f.Name + "_json")).ToArray();
            foreach (var id in db.Queryable<ProjectRow>().Select(p => p.ProjectId).ToList())
            {
                foreach (var field in remaining) MigrateColumn(db, id, field);
                // 若上一次在多条 DROP COLUMN 之间退出，已移除源列的文件也需再次验证。
                foreach (var field in fields.Except(remaining))
                {
                    var files = new Attachments(this, db, id, null, true);
                    var sql = $"SELECT {field.Name}_file FROM {field.Table} WHERE project_id=@id AND {field.Name}_file IS NOT NULL";
                    foreach (var path in db.Ado.SqlQuery<string>(sql, new { id })) files.Verify(path, field.Kind);
                }
                UpgradeTransaction(db, published => new Session(this, db, default, published: published).UpgradeEnvironments(id));
            }
            // 引用列兼作检查点。所有文件经逐字节比对后才允许清除旧列。
            foreach (var f in fields)
            {
                var required = f.Table == "av_project" ? $"{f.Name}_json IS NOT NULL AND " : "";
                if (f.Table == "av_project" && !remaining.Contains(f)) continue;
                if (db.Ado.GetInt($"SELECT COUNT(*) FROM {f.Table} WHERE {required}{f.Name}_file IS NULL") != 0)
                    throw new InvalidDataException($"未完成迁移 {f.Table}.{f.Name}");
            }
            foreach (var f in remaining)
                db.Ado.ExecuteCommand($"ALTER TABLE {f.Table} DROP COLUMN {f.Name}_json");
            if (version == 5 && db.Ado.ExecuteCommand("UPDATE av_workspace SET schema_version=6 WHERE schema_version=5") != 1)
                throw new InvalidOperationException("工作区版本已变更。");
            File.Delete(marker);
        }
        finally
        {
            if (database.Provider == DbType.MySql) db.Ado.ExecuteCommand("SELECT RELEASE_LOCK('testpilot_v6')");
            if (database.Provider == DbType.PostgreSQL) db.Ado.ExecuteCommand("SELECT pg_advisory_unlock(90317006)");
        }
    }

    private static void UpgradeTransaction(SqlSugarClient db, Action<List<string>> run)
    {
        var published = new List<string>();
        db.Ado.BeginTran();
        try { run(published); }
        catch
        {
            db.Ado.RollbackTran();
            Session.RemoveFiles(published);
            throw;
        }
        db.Ado.CommitTran();
    }

    private void MigrateColumn(SqlSugarClient db, long project, LegacyField field)
    {
        var (table, key, name, kind) = field;
        object? after = null;
        while (true)
        {
            var filter = after == null ? "" : $" AND {key}>@after";
            var sql = $"SELECT {key}, {name}_json, {name}_file FROM {table} WHERE project_id=@project AND {name}_json IS NOT NULL{filter} ORDER BY {key} LIMIT 64";
            var batch = db.Ado.GetDataTable(sql, new { project, after });
            if (batch.Rows.Count == 0) return;
            UpgradeTransaction(db, published =>
            {
                var files = new Attachments(this, db, project, published, true);
                foreach (System.Data.DataRow row in batch.Rows)
                {
                    after = row[0];
                    var json = (string)row[1];
                    try
                    {
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
                        if (kind == "apispec") _ = doc.RootElement.Deserialize<TestPilotOperation>(JsonOptions);
                        if (kind == "scan") _ = doc.RootElement.Deserialize<TestPilotScanChanges>(JsonOptions);
                        if (kind == "scope")
                        {
                            var keyName = after.ToString()!;
                            var element = doc.RootElement;
                            var shape = keyName.StartsWith("active/", StringComparison.Ordinal) ? typeof(TestPilotRun) :
                                element.TryGetProperty("dataRows", out _) ? typeof(Session.GroupSummary) : typeof(BatchCoverage);
                            _ = element.Deserialize(shape, JsonOptions) ?? throw new JsonException();
                            var scopeType = Attachments.ScopeType(keyName, shape);
                            json = JsonSerializer.Serialize(new { key = keyName, type = scopeType, data = element }, FileJson);
                        }
                    }
                    catch (JsonException)
                    {
                        throw new InvalidDataException($"升级中断，项目 {project} 的 {table}.{name} 记录 {after} 无效。请修复后重启。");
                    }
                    var previous = row[2] as string;
                    var file = files.Migrate(kind, json, previous);
                    if (previous == null && db.Ado.ExecuteCommand(
                        $"UPDATE {table} SET {name}_file=@file WHERE project_id=@project AND {key}=@item AND {name}_file IS NULL",
                        new { file, project, item = after }) != 1)
                        throw new InvalidOperationException($"升级期间 {table} 已变化。");
                }
            });
        }
    }
}
