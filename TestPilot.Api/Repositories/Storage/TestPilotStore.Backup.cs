using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SqlSugar;
using TestPilot.Database;

namespace TestPilot.Api.Repositories.Storage;

public sealed partial class TestPilotStore
{
    // 备份目录完成校验后才发布。远程库输出可在同类型空 v5 表上恢复的 INSERT 脚本。
    private string BackupV5(SqlSugarClient db, HashSet<string> tables)
    {
        var root = Settings.ProjectDataRoot;
        var destination = Path.Combine(root, $"backup-v5-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}");
        var staging = destination + ".partial";
        Directory.CreateDirectory(staging);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(staging, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var attachments = db.Queryable<AttachmentRow>().ToList();
        var estimate = attachments.Sum(r => r.RawBytes);
        var inventory = new List<string>();
        var manifest = new List<string>();
        foreach (var (table, field) in LegacyFields.Select(f => (f.Table, f.Name + "_json"))
            .Concat(new[] { ("av_environment","headers_json"), ("av_environment","variables_json"),
                ("av_request_signing","secret"), ("av_environment_auth","auth_json"), ("av_signing_script","script_json"),
                ("av_role_credential","token") }).Where(x => tables.Contains(x.Item1)))
        {
            var length = database.Provider == DbType.PostgreSQL ? $"octet_length({field})" :
                database.Provider == DbType.Sqlite ? $"length(CAST({field} AS BLOB))" : $"length({field})";
            var totals = db.Ado.GetDataTable($"SELECT project_id, COUNT(*), SUM({length}), MAX({length}), SUM(CASE WHEN {length}>4096 THEN 1 ELSE 0 END) FROM {table} WHERE {field} IS NOT NULL GROUP BY project_id");
            foreach (System.Data.DataRow row in totals.Rows)
            {
                inventory.Add($"{table}.{field}," + string.Join(",", row.ItemArray));
                estimate += Convert.ToInt64(row[2]) * 3;
            }
        }
        if (new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace < estimate)
            throw new IOException("升级备份空间不足，请释放磁盘空间后重启。");
        File.WriteAllLines(Path.Combine(staging, "inventory.csv"), inventory.Prepend("field,project,count,bytes,max,over4096"));
        var account = Path.Combine(root, "workspace-account.json");
        if (File.Exists(account))
        {
            if (File.GetAttributes(account).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("工作台账号文件不能为链接。");
            File.Copy(account, Path.Combine(staging, "workspace-account.json"));
            manifest.Add($"{BackupHash(account)}  workspace-account.json");
        }
        foreach (var row in attachments)
        {
            var path = new Attachments(this, db, row.ProjectId, null, true).BackupSource(row);
            var target = Path.Combine(staging, row.StorageKey);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(path, target);
            if (new FileInfo(target).Length != row.RawBytes)
                throw new InvalidDataException($"升级备份长度校验失败 {row.StorageKey}");
            manifest.Add($"{row.ContentHash}  {row.StorageKey}");
        }
        if (database.Provider == DbType.Sqlite)
        {
            var path = Path.Combine(staging, "apiverify.db");
            db.Ado.ExecuteCommand("VACUUM INTO @target", new { target = path });
            using var copy = new TestPilotDatabase("sqlite", new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                { DataSource = path, Pooling = false, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly }.ToString(), false).Open();
            if (copy.Ado.GetString("PRAGMA integrity_check") != "ok") throw new InvalidDataException("SQLite 备份损坏。");
        }
        else
        {
            var mysql = database.Provider == DbType.MySql;
            var quote = mysql ? "`" : "\"";
            string Literal(object value) => value switch
            {
                DBNull => "NULL",
                bool flag => flag ? "TRUE" : "FALSE",
                DateTime date => $"'{date:yyyy-MM-dd HH:mm:ss.ffffff}'",
                string { Length: 0 } => "''",
                string text => mysql ? $"CONVERT(0x{Convert.ToHexString(Encoding.UTF8.GetBytes(text))} USING utf8mb4)" :
                    "'" + text.Replace("'", "''") + "'",
                _ => Convert.ToString(value, CultureInfo.InvariantCulture)!
            };
            using var output = new StreamWriter(Path.Combine(staging, "restore.sql"));
            output.WriteLine(mysql ? "SET FOREIGN_KEY_CHECKS=0;" : "SET standard_conforming_strings=on;");
            foreach (var type in TestPilotDatabase.Tables)
            {
                var name = db.EntityMaintenance.GetEntityInfo(type).DbTableName;
                if (!tables.Contains(name)) continue;
                using var reader = db.Ado.GetDataReader($"SELECT * FROM {name}");
                var columns = Enumerable.Range(0, reader.FieldCount).Select(i => quote + reader.GetName(i) + quote);
                var prefix = $"INSERT INTO {name} ({string.Join(",", columns)}) VALUES (";
                var values = new object[reader.FieldCount];
                while (reader.Read())
                {
                    reader.GetValues(values);
                    output.WriteLine(prefix + string.Join(",", values.Select(Literal)) + ");");
                }
            }
            if (mysql) output.WriteLine("SET FOREIGN_KEY_CHECKS=1;");
            else
                foreach (var (table, key) in new[] { ("av_project","project_id"), ("av_api","id"), ("av_attachment","attachment_id") })
                    output.WriteLine($"SELECT setval(pg_get_serial_sequence('{table}','{key}'), COALESCE(MAX({key}),1), MAX({key}) IS NOT NULL) FROM {table};");
        }
        var payload = database.Provider == DbType.Sqlite ? "apiverify.db" : "restore.sql";
        foreach (var name in new[] { payload, "inventory.csv" })
            manifest.Add($"{BackupHash(Path.Combine(staging, name))}  {name}");
        var checksum = Path.Combine(staging, "manifest.sha256");
        File.WriteAllLines(checksum, manifest);
        var digest = BackupHash(checksum);
        VerifyBackup(staging, digest);
        Directory.Move(staging, destination);
        return Path.GetFileName(destination) + "\n" + digest;
    }

    private static string BackupHash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    // 重启续迁前也要核对备份，避免备份被截断后继续删除旧列。
    private static void VerifyBackup(string location, string digest)
    {
        var manifest = Path.Combine(location, "manifest.sha256");
        if (!File.Exists(manifest) || File.GetAttributes(location).HasFlag(FileAttributes.ReparsePoint) ||
            File.GetAttributes(manifest).HasFlag(FileAttributes.ReparsePoint) || BackupHash(manifest) != digest)
            throw new InvalidDataException("升级备份清单缺失或校验失败。");
        foreach (var line in File.ReadLines(manifest))
        {
            if (line.Length <= 66 || line[64..66] != "  ")
                throw new InvalidDataException("升级备份清单格式错误。");
            var relative = line[66..];
            var path = location;
            foreach (var part in relative.Split('/'))
            {
                if (part is "" or "." or ".." || part.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')))
                    throw new InvalidDataException("升级备份路径无效。");
                path = Path.Combine(path, part);
                if (!File.Exists(path) && !Directory.Exists(path))
                    throw new InvalidDataException($"升级备份缺失 {relative}");
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("升级备份路径不能为链接。");
            }
            if (BackupHash(path) != line[..64])
                throw new InvalidDataException($"升级备份校验失败 {relative}");
        }
    }
}
