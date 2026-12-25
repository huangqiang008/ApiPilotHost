using System.Text.Json;
using TestPilot.Database;
using TestPilot.Api.Options;

/// <summary>由 tests/database-upgrade.py 启动临时实例。仅创建随机命名的测试库，不读取宿主配置。</summary>
internal static class DatabaseUpgradeChecks
{
    public static async Task RunAsync(string provider, int port)
    {
        var password = Environment.GetEnvironmentVariable("TESTPILOT_FIXTURE_PASSWORD");
        if (provider is not ("mysql" or "postgresql") || port is < 1024 or > 65535 ||
            password is not { Length: 48 } || !password.All(char.IsAsciiHexDigit))
            throw new ArgumentException("需要隔离测试实例。");
        var mysql = provider == "mysql";
        string Connect(string database) => (mysql
            ? $"Server=127.0.0.1;Port={port};User ID=root;SslMode=None;"
            : $"Host=127.0.0.1;Port={port};Username=postgres;SSL Mode=Disable;") +
            $"Database={database};Password={password};Pooling=False;";
        using var admin = new TestPilotDatabase(provider, Connect(mysql ? "mysql" : "postgres"), false).Open();
        Console.WriteLine($"Testing {provider} {admin.Ado.GetString("SELECT VERSION()")}");
        TestPilotRuntimeSettings Create(bool script, string? legacy = null)
        {
            var database = $"tp_fixture_{Guid.NewGuid():N}";
            admin.Ado.ExecuteCommand($"CREATE DATABASE {database}" + (mysql ? " CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin" : ""));
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Provider"] = provider, ["Database:ConnectionString"] = Connect(database),
                ["Database:AutoCreateTables"] = (!script).ToString()
            }).Build();
            var root = Path.Combine(Path.GetTempPath(), database);
            Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
            var settings = new TestPilotRuntimeSettings(config);
            if (script)
            {
                using var db = settings.Database.Open();
                db.Ado.ExecuteCommand(File.ReadAllText(legacy ?? "docs/设计文档/09-附件存储表结构.sql"));
            }
            if (legacy == null) _ = new TestPilotStore(settings);
            return settings;
        }

        var columns = new[] { ("av_project", "schemas"), ("av_project", "scan"), ("av_api", "spec"), ("av_execution_scope", "scope") };
        void ToV5(TestPilotRuntimeSettings settings, bool seed)
        {
            using var db = settings.Database.Open();
            foreach (var (table, column) in columns)
            {
                var key = column == "spec" ? "id" : column == "scope" ? "scope_id" : "project_id";
                var type = mysql ? "LONGTEXT" : "TEXT";
                db.Ado.ExecuteCommand($"ALTER TABLE {table} ADD COLUMN {column}_json {type}");
                var paths = db.Ado.GetDataTable($"SELECT {key}, {column}_file FROM {table} WHERE {column}_file IS NOT NULL");
                foreach (System.Data.DataRow row in paths.Rows)
                {
                    var path = (string)row[1];
                    var file = Path.Combine(settings.ProjectDataRoot, path);
                    var json = File.ReadAllText(file);
                    if (column == "scope") json = JsonDocument.Parse(json).RootElement.GetProperty("data").GetRawText();
                    db.Ado.ExecuteCommand($"UPDATE {table} SET {column}_json=@json WHERE {key}=@id", new { json, id = row[0] });
                    db.Ado.ExecuteCommand("DELETE FROM av_attachment WHERE storage_key=@path", new { path });
                    File.Delete(file);
                }
                db.Ado.ExecuteCommand($"ALTER TABLE {table} DROP COLUMN {column}_file");
            }
            db.Ado.ExecuteCommand("ALTER TABLE av_environment DROP COLUMN private_file");
            db.Ado.ExecuteCommand("DROP TABLE av_profile");
            if (seed)
            {
                db.Ado.ExecuteCommand("UPDATE av_environment SET headers_json=@json",
                    new { json = JsonSerializer.Serialize(new { token = new string('x', 5000) }) });
                db.Ado.ExecuteCommand("UPDATE av_workspace SET schema_version=5");
            }
        }

        const string label = "测试 'A' \\ 目录 @example 🌏";
        async Task Verify(TestPilotRuntimeSettings settings)
        {
            var store = new TestPilotStore(settings);
            var w = await new TestPilotStore(settings).ReadAsync(s => s.Workspace);
            using var db = settings.Database.Open();
            if (db.Ado.GetInt("SELECT schema_version FROM av_workspace") != 6 || w.Apis.Count != 65 ||
                w.Apis.Last().Description != label || w.Plans.Single().Name != label ||
                w.SuiteRuns.Single().Id != "batch" || w.LastScan?.Added.Count != 1 ||
                w.Environments.Single().Headers["token"].Length != 5000 ||
                w.Apis[0].Description != label + new string('中', 70000) ||
                w.LatestResults.Single().DataRows.Single().Name != label ||
                w.SuiteRuns.Single().Items.Single().Scope?.SelectedIds.Single() != "case" ||
                w.Runs.Single().Steps.Single().Name != label || w.Runs.Single().DataRows.Single().Id != "case" ||
                db.Queryable<PlanRow>().Single().Version != 1 ||
                db.Queryable<EnvironmentRow>().Single().HeadersJson != "{}" ||
                Directory.GetDirectories(settings.ProjectDataRoot, "backup-v5-*").Length != 1)
                throw new Exception("迁移结果不完整。");
            if ((await store.ReadDirectoryAsync(new() { ProjectId = "local", Kind = "apis", Search = "目录" }, default)).Total != 65)
                throw new Exception("迁移后搜索异常。");
            await store.WriteAsync(state =>
            {
                state.Workspace.Apis.Add(new() { Id = "GET:/new", Path = "/new", Method = "GET" });
                state.Workspace.Plans.Single().Name = "更新名称";
                return true;
            });
            if (db.Queryable<ApiRow>().Count() != 66 || db.Queryable<PlanRow>().Single().Version != 2)
                throw new Exception("迁移后自增主键或附加写入异常。");
        }

        foreach (var script in mysql ? new[] { false, true } : new[] { false })
        {
            var original = Create(script);
            await new TestPilotStore(original).WriteAsync(state =>
            {
                var w = state.Workspace;
                w.Environments.Add(new() { Id = "dev", Name = "本地", BaseUrl = "http://fixture.invalid" });
                w.Plans.Add(new() { Id = "p", Name = label, EnvironmentId = "dev", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
                for (int i = 0; i < 65; i++) w.Apis.Add(new() { Id = $"GET:/api/{i}", Method = "GET",
                    Name = label, Path = $"/api/{i}", Description = i == 0 ? label + new string('中', 70000) : label });
                w.LastScan = new() { Added = ["GET:/api/0"] };
                var now = DateTimeOffset.UtcNow;
                var scope = new RunScope("plan-revision", "env-revision", "batch", 1, ["case"], "all");
                List<TestPilotDataRowResult> rows = [new() { Id = "case", Name = label, Status = "passed" }];
                w.Runs.Add(new() { Id = "report", PlanId = "p", PlanName = label, Passed = true, Status = "passed",
                    EnvironmentId = "dev", StartedAt = now, FinishedAt = now, Scope = scope, DataRows = rows,
                    Steps = [new() { StepId = "step", ApiId = "GET:/api/1", Name = label, Passed = true }] });
                w.LatestResults.Add(new() { PlanId = "p", RunId = "report", Status = "passed",
                    StartedAt = now, EnvironmentId = "dev", Scope = scope, DataRows = rows });
                w.SuiteRuns.Add(new() { Id = "batch", Status = "passed", StartedAt = now, FinishedAt = now,
                    Items = [new() { PlanId = "p", RunId = "report", Name = label, Status = "passed", Scope = scope, DataRows = rows }] });
                return true;
            });
            ToV5(original, true);
            // 第二批拒绝更新，确保首批和原有计划引用在重启时都被保留。
            string first;
            using (var db = original.Database.Open())
            {
                if (mysql)
                    db.Ado.ExecuteCommand("""
                        CREATE TRIGGER simulate_stop BEFORE UPDATE ON av_api FOR EACH ROW
                        BEGIN IF OLD.id=65 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='simulate_stop'; END IF; END
                        """);
                else
                    db.Ado.ExecuteCommand("""
                        CREATE FUNCTION stop_second() RETURNS trigger LANGUAGE plpgsql AS $$
                        BEGIN IF OLD.id=65 THEN RAISE EXCEPTION 'simulate_stop'; END IF; RETURN NEW; END $$;
                        CREATE TRIGGER simulate_stop BEFORE UPDATE ON av_api FOR EACH ROW EXECUTE FUNCTION stop_second()
                        """);
                try { _ = new TestPilotStore(original); throw new Exception("未触发中断"); }
                catch (Exception ex) when (ex.Message.Contains("simulate_stop")) { }
                if (db.Ado.GetInt("SELECT COUNT(*) FROM av_api WHERE spec_file IS NOT NULL") != 64 ||
                    db.Ado.GetInt("SELECT schema_version FROM av_workspace") != 5)
                    throw new Exception("中断后检查点或版本异常。");
                first = db.Ado.GetString("SELECT spec_file FROM av_api WHERE id=1");
                db.Ado.ExecuteCommand(mysql ? "DROP TRIGGER simulate_stop" : "DROP TRIGGER simulate_stop ON av_api");
            }
            await Verify(original);
            using (var db = original.Database.Open())
                if (db.Ado.GetString("SELECT spec_file FROM av_api WHERE id=1") != first)
                    throw new Exception("重复迁移了已完成的记录。");
            var backup = Directory.GetDirectories(original.ProjectDataRoot, "backup-v5-*").Single();
            var legacy = script ? Environment.GetEnvironmentVariable("TESTPILOT_FIXTURE_MYSQL_V5") : null;
            var restored = Create(script, legacy);
            if (legacy == null) ToV5(restored, false);
            foreach (var file in Directory.EnumerateFiles(Path.Combine(backup, "objects"), "*", SearchOption.AllDirectories))
            {
                var copy = Path.Combine(restored.ProjectDataRoot, Path.GetRelativePath(backup, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
            using (var db = restored.Database.Open())
                db.Ado.ExecuteCommand(File.ReadAllText(Path.Combine(backup, "restore.sql")));
            await Verify(restored);
            Console.WriteLine($"PASS: {provider} {(script ? "SQL" : "Code First")}, v5 interruption, resume, history, restore.sql, re-upgrade, search, edit and restart. Legacy DDL: {legacy != null}.");
        }
    }
}
