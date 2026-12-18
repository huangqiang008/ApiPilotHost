using System.Text.Json;
using TestPilot.Database;

internal static class CatalogStorageChecks
{
    internal static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        var root = Path.Combine(Path.GetTempPath(), "testpilot-catalog-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
        static void Check(bool ok, string error) { if (!ok) throw new Exception(error); }
        try
        {
            var store = new TestPilotStore();
            using var db = store.Settings.Database.Open();
            await new WorkspaceInitializer(store, store.Settings).InitializeAsync(default);
            var restarted = new TestPilotStore();
            await new WorkspaceInitializer(restarted, restarted.Settings).InitializeAsync(default);
            Check(!db.Queryable<ApiRow>().Any() && db.Queryable<ProjectRow>().Single().SchemasJson == "{}" &&
                db.Queryable<EnvironmentRow>().Count() == 1, "首次启动或重启写入了示例接口、模型或重复的环境");
            const string id = "POST:/items";
            await store.WriteAsync(s =>
            {
                var w = s.Workspace;
                w.Apis = [new() { Id = id, Path = "/items", Method = "POST", Notes = "保留备注",
                    RequestSchema = JsonSerializer.SerializeToElement(new { type = "object" }),
                    Responses = JsonSerializer.SerializeToElement(new { ok = new { description = "成功" } }) }];
                w.Schemas = JsonSerializer.SerializeToElement(new { Item = new { type = "object", description = new string('a', 70000) } });
                w.LastScan = new() { Added = [id] };
                return true;
            });
            var project = db.Queryable<ProjectRow>().Single();
            var api = db.Queryable<ApiRow>().Single();
            Check(project.SchemasJson!.Length > 70000 && project.ScanJson != null && api.SpecJson.Contains("/items") &&
                !db.Queryable<AttachmentRow>().Any() && !Directory.Exists(Path.Combine(store.Settings.ProjectDataRoot, "objects")),
                "接口定义、模型或扫描结果未直接入库");
            var summary = (await store.ProjectSummariesAsync(default)).Single();
            Check(summary.ApiCount == 1 && summary.PlanCount == 0 && summary.Active, "接口项目汇总错误");

            Check(db.Queryable<WorkspaceRow>().Single().SchemaVersion == TestPilotDatabase.SchemaVersion, "新库表结构版本错误");
            var reopened = new TestPilotStore();
            var entry = await reopened.ReadApiAsync(id, default, "local");
            var dashboard = await reopened.ReadDashboardAsync(default);
            Check(entry?.Notes == "保留备注" && entry.Responses.GetProperty("ok").GetProperty("description").GetString() == "成功" &&
                dashboard.LastScan?.Added.Single() == id && dashboard.Schemas.GetProperty("Item").GetProperty("description").GetString()!.Length == 70000,
                "无附件重开目录失败");
            await reopened.WriteAsync(s => { s.Workspace.Apis.Add(new() { Id = "GET:/new", Path = "/new" }); s.Workspace.LastScan = null; return true; });
            Check((await reopened.ReadApisAsync(default, "local")).Count == 2 && db.Queryable<ProjectRow>().Single().ScanJson == null &&
                !Directory.Exists(Path.Combine(store.Settings.ProjectDataRoot, "objects")),
                "写入目录仍使用附件或未清除扫描结果");
            Console.WriteLine("PASS: database-only API catalog, large schemas, scan changes and reopen without files.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous);
            Directory.Delete(root, true);
        }
    }
}
