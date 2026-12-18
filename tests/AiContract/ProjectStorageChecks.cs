using TestPilot.Database;
using TestPilot.Api;
using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class ProjectStorageChecks
{
    internal static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        var root = Path.Combine(Path.GetTempPath(), "av-db-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
        var keys = new EphemeralDataProtectionProvider();
        static void Check(bool valid, string message) { if (!valid) throw new Exception(message); }
        try
        {
            var store = new TestPilotStore(keys);
            var settings = store.Settings;
            using var db = settings.Database.Open();
            Check(db.DbMaintenance.GetTableInfoList(false).Count(t => t.Name.StartsWith("av_")) == 15, "表结构不完整");
            TestPilotPlan Plan(string id) => new()
            {
                Id = id, Name = id, EnvironmentId = "local",
                SchemasSnapshot = JsonSerializer.SerializeToElement(new { Model = new { type = "object" } }),
                Parameters = [new() { Name = "f", Type = "file", Value = new JsonObject { ["fileName"] = id, ["base64"] = "AQID" } }],
                Steps = new[] { "a","b" }.Select(x => new TestPilotStep { Id = x, ApiId = "POST:/upload",
                    ApiSnapshot = new() { Id = "POST:/upload", Name = "冻结定义" } }).ToList()
            };
            await store.WriteAsync(s =>
            {
                s.Workspace.Plans = [Plan("first"),Plan("second")];
                s.Workspace.Environments.Add(new() { Id = "local", Headers = new() { ["test"] = "secret" } });
                s.Projects.Add(new() { Id = "another", Workspace = new() { Plans = [Plan("first")] } });
                return true;
            });
            Check(db.Queryable<PlanApiRow>().Count() == 3 && db.Queryable<AttachmentDepRow>().Count() == 9,
                "项目内接口未去重，或依赖登记不全");
            Check(db.Queryable<AttachmentRow>().Count(x => x.Kind == "upload") == 2, "上传内容未按项目去重");
            var reopened = new TestPilotStore(keys);
            var view = await reopened.ReadPlanningAsync(default);
            Check(view.Plans[0].Parameters[0].Value!["base64"]!.GetValue<string>() == "AQID" &&
                view.Plans[1].Steps[1].ApiSnapshot!.Name == "冻结定义" && view.Environments.Single().Headers["test"] == "secret", "附件重开失败");
            var unrelated = db.Queryable<PlanRow>().Where(p => p.PlanId == "second").Single();
            var unrelatedFile = db.Queryable<AttachmentRow>().Where(a => a.ProjectId == unrelated.ProjectId)
                .ToList().Single(a => a.AttachmentId.SequenceEqual(unrelated.PlanFile));
            var path = Path.Combine(settings.ProjectDataRoot, unrelatedFile.StorageKey);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var single = await reopened.ReadPlanningAsync(default, "first");
                Check(single.Plans.Single().Id == "first", "单计划读取访问了其他计划的附件");
            }
            await reopened.WriteAsync(s => { s.Workspace.Plans.RemoveAt(0); return true; });
            Check(db.Queryable<AttachmentRow>().Count(x => x.Kind == "upload") == 2, "删除了其他计划共享的文件");
            var before = db.Queryable<AttachmentRow>().Count();
            int FileCount() => Directory.EnumerateFiles(settings.ProjectDataRoot, "*.bin", SearchOption.AllDirectories).Count();
            Check(FileCount() == before, "附件目录与元数据不一致");
            try
            {
                await reopened.WriteAsync(s => { s.Workspace.Plans = [Plan("same"),Plan("same")]; return true; });
                throw new Exception("重复计划未回滚");
            }
            catch (InvalidDataException) { }
            Check(FileCount() == before && db.Queryable<AttachmentRow>().Count() == before && (await reopened.ReadPlanningAsync(default)).Plans.Single().Id == "second", "事务回滚失败");
            await reopened.WriteAsync(s => { s.Workspace.Plans.Clear(); return true; });
            Check(db.Queryable<AttachmentRow>().Count(x => x.Kind == "upload") == 1, "共享附件未回收");
            Check((await store.ReadPlanningAsync(default,projectId:"another")).Plans.Single().Name == "first", "跨项目写入");
            Console.WriteLine("PASS: SqlSugar schema, project isolation, snapshot/upload deduplication, reopen, rollback and garbage collection.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous);
            if (Directory.Exists(root)) Directory.Delete(root,true);
        }
    }
}
