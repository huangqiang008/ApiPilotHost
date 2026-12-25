using System.Text.Json;
using TestPilot.Database;

internal static class UpgradeChecks
{
    public static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        var root = Path.Combine(Path.GetTempPath(), $"pilot-v5-{Guid.NewGuid():N}");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
        try
        {
            var store = new TestPilotStore();
            var data = store.Settings.ProjectDataRoot;
            using var db = store.Settings.Database.Open();
            await store.WriteAsync(state =>
            {
                var w = state.Workspace;
                w.Environments.Add(new() { Id = "dev" });
                w.Plans.Add(new() { Id = "old", Name = "原计划", EnvironmentId = "dev" });
                w.Apis.Add(new() { Id = "GET:/old", Path = "/old", Description = "老目录" });
                w.LastScan = new() { Added = ["GET:/old"] };
                w.SuiteRuns.Add(new() { Id = "batch" });
                return true;
            });
            var originalPlan = db.Queryable<PlanRow>().Single();
            foreach (var (table, column) in new[] { ("av_project","schemas"), ("av_project","scan"),
                ("av_api","spec"), ("av_execution_scope","scope") })
            {
                var path = db.Ado.GetString($"SELECT {column}_file FROM {table}");
                var json = File.ReadAllText(Path.Combine(data, path));
                if (column == "scope") json = JsonDocument.Parse(json).RootElement.GetProperty("data").GetRawText();
                db.Ado.ExecuteCommand($"ALTER TABLE {table} RENAME COLUMN {column}_file TO {column}_json");
                db.Ado.ExecuteCommand($"UPDATE {table} SET {column}_json=@json", new { json });
                db.Ado.ExecuteCommand("DELETE FROM av_attachment WHERE storage_key=@path", new { path });
                File.Delete(Path.Combine(data, path));
            }
            var secret = new string('密', 2000);
            db.Ado.ExecuteCommand("ALTER TABLE av_environment DROP COLUMN private_file");
            db.Ado.ExecuteCommand("UPDATE av_environment SET headers_json=@json", new { json = JsonSerializer.Serialize(new { token = secret }) });
            db.Ado.ExecuteCommand("UPDATE av_workspace SET schema_version=5");
            var spec = db.Ado.GetString("SELECT spec_json FROM av_api");
            // 模拟已提交项目文件后数据库拒绝写入，保留一份可直接恢复的有效 v5 备份。
            db.Ado.ExecuteCommand("CREATE TRIGGER simulate_stop BEFORE UPDATE OF spec_file ON av_api BEGIN SELECT RAISE(ABORT,'simulate_stop'); END");
            try { _ = new TestPilotStore(); throw new Exception("故障注入没有中止升级"); }
            catch (Exception ex) when (ex.Message.Contains("simulate_stop")) { }
            db.Ado.ExecuteCommand("DROP TRIGGER simulate_stop");
            db.Ado.ExecuteCommand("UPDATE av_api SET spec_json='{'");
            try { _ = new TestPilotStore(); throw new Exception("损坏目录未中止升级"); }
            catch (InvalidDataException) { }
            if (db.Ado.GetInt("SELECT schema_version FROM av_workspace") != 5) throw new Exception("升级失败提前切换版本");
            var model = db.Ado.GetString("SELECT schemas_file FROM av_project");
            db.Ado.ExecuteCommand("UPDATE av_api SET spec_json=@spec", new { spec });
            var backupFile = Path.Combine(Directory.GetDirectories(data, "backup-v5-*").Single(), "apiverify.db");
            File.Move(backupFile, backupFile + ".away");
            try { _ = new TestPilotStore(); throw new Exception("缺少备份时仍允许切换版本"); }
            catch (InvalidDataException ex) when (ex.Message.Contains("备份缺失")) { }
            File.Move(backupFile + ".away", backupFile);
            var backupPlan = Path.Combine(Path.GetDirectoryName(backupFile)!, originalPlan.PlanFile);
            var intact = File.ReadAllBytes(backupPlan);
            File.AppendAllText(backupPlan, "damage");
            try { _ = new TestPilotStore(); throw new Exception("备份文件内容损坏时仍允许迁移"); }
            catch (InvalidDataException ex) when (ex.Message.Contains("备份校验失败")) { }
            File.WriteAllBytes(backupPlan, intact);
            db.Ado.ExecuteCommand("ALTER TABLE av_project DROP COLUMN schemas_json");
            var modelPath = Path.Combine(data, model);
            File.Move(modelPath, modelPath + ".away");
            try { _ = new TestPilotStore(); throw new Exception("已删除原列且文件缺失时未中止"); }
            catch (IOException ex) when (ex.Message.Contains(model)) { }
            File.Move(modelPath + ".away", modelPath);
            _ = new TestPilotStore();
            var migrated = await new TestPilotStore().ReadAsync(s => s.Workspace);
            if (migrated.Apis.Single().Description != "老目录" || migrated.Environments.Single().Headers["token"] != secret ||
                migrated.Plans.Single().Name != "原计划" || migrated.LastScan!.Added.Single() != "GET:/old" ||
                migrated.SuiteRuns.Single().Id != "batch" || db.Queryable<ProjectRow>().Single().SchemasFile != model ||
                db.Queryable<EnvironmentRow>().Single().HeadersJson != "{}" || db.Queryable<WorkspaceRow>().Single().SchemaVersion != 6 ||
                db.Ado.GetInt("SELECT COUNT(*) FROM pragma_table_info('av_api') WHERE name='spec_json'") != 0 ||
                !File.Exists(Path.Combine(Directory.GetDirectories(data,"backup-v5-*").Single(),"apiverify.db")))
                throw new Exception("旧库升级不完整");
            var unchanged = db.Queryable<PlanRow>().Single();
            if (originalPlan.Version != unchanged.Version || originalPlan.PlanFile != unchanged.PlanFile)
                throw new Exception("迁移重写了旧计划或版本");
            string Restore(string source, string folder)
            {
                var restore = Path.Combine(root, folder);
                var destination = Path.Combine(restore, "data");
                foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(source, file);
                    if (relative.StartsWith("backup-v5-") || relative == "writer.lock") continue;
                    var target = Path.Combine(destination, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target);
                }
                Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", restore);
                return destination;
            }
            Restore(Directory.GetDirectories(data, "backup-v5-*").Single(), "restore-old");
            var settings = new TestPilot.Api.Options.TestPilotRuntimeSettings(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
            using (var restored = settings.Database.Open())
            {
                if (restored.Ado.GetInt("SELECT schema_version FROM av_workspace") != 5 ||
                    restored.Ado.GetString("SELECT spec_json FROM av_api") != spec)
                    throw new Exception("v5 数据库备份与升级前不符");
                restored.Ado.ExecuteCommand("DROP TRIGGER simulate_stop");
            }
            var recovered = await new TestPilotStore().ReadAsync(s => s.Workspace);
            if (recovered.Plans.Single().Name != "原计划" || recovered.Apis.Single().Description != "老目录" ||
                recovered.Environments.Single().Headers["token"] != secret || recovered.SuiteRuns.Single().Id != "batch")
                throw new Exception("从 v5 备份重新升级失败");

            var copy = Restore(data, "restore-new");
            var key = Path.Combine(copy, "environment.key");
            var encrypted = Path.Combine(copy, db.Queryable<EnvironmentRow>().Single().PrivateFile!);
            File.Move(key, key + ".bak");
            try { await new TestPilotStore().ReadAsync(s => s.Workspace); throw new Exception("缺失密钥未被拒绝"); }
            catch (InvalidDataException) { }
            File.Move(key + ".bak", key);
            if (await new TestPilotStore().ReadAsync(s => s.Workspace.Environments.Single().Headers["token"]) != secret)
                throw new Exception("v6 恢复后环境配置不一致");
            File.AppendAllText(encrypted, "tamper");
            try { await new TestPilotStore().ReadAsync(s => s.Workspace); throw new Exception("损坏配置未被拒绝"); }
            catch (InvalidDataException) { }
            Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
            var boundary = new TestPilotStore();
            var env = migrated.Environments.Single();
            env.Headers["token"] = "";
            var overhead = JsonSerializer.SerializeToUtf8Bytes(new
            {
                env.Headers, env.Variables, env.RoleCredentials, env.Signing, env.Authentication
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web)).Length;
            foreach (var bytes in new[] { 4096, 4097, 4096 })
            {
                var token = "密" + new string('x', bytes - overhead - 3);
                await boundary.WriteAsync(state =>
                {
                    state.Workspace.Environments.Single().Headers["token"] = token;
                    return true;
                });
                var row = db.Queryable<EnvironmentRow>().Single();
                if ((row.PrivateFile != null) != (bytes > 4096) ||
                    (bytes > 4096 && row.HeadersJson != "{}") ||
                    db.Queryable<AttachmentRow>().Count(r => r.Kind == "private") != (bytes > 4096 ? 1 : 0) ||
                    await new TestPilotStore().ReadAsync(state => state.Workspace.Environments.Single().Headers["token"]) != token)
                    throw new Exception($"环境配置 {bytes} 字节迁移或回收错误");
            }
            Console.WriteLine("PASS: v5 restore and re-upgrade, interrupted resume, v6 restore, missing key, corrupt file, UTF-8 4096/4097 and inline recovery.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous);
            Directory.Delete(root, true);
        }
    }
}
