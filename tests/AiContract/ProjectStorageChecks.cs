using TestPilot.Database;
using TestPilot.Api;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class ProjectStorageChecks
{
    internal static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        var root = Path.Combine(Path.GetTempPath(), "av-db-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
        static void Check(bool valid, string message) { if (!valid) throw new Exception(message); }
        try
        {
            var store = new TestPilotStore();
            var settings = store.Settings;
            using var db = settings.Database.Open();
            Check(db.DbMaintenance.GetTableInfoList(false).Count(t => t.Name.StartsWith("av_")) == TestPilotDatabase.Tables.Count && db.DbMaintenance.IsAnyTable("av_execution_scope", false), "表结构不完整");
            TestPilotPlan Plan(string id) => new()
            {
                Id = id, Name = id, EnvironmentId = "local",
                SchemasSnapshot = JsonSerializer.SerializeToElement(new { Model = new { type = "object" } }),
                Parameters = [new() { Name = "f", Type = "file", Value = new JsonObject { ["fileName"] = id + ".xlsx", ["base64"] = "AQID" } }],
                Steps = new[] { "a","b" }.Select(x => new TestPilotStep { Id = x, ApiId = "POST:/upload",
                    ApiSnapshot = new() { Id = "POST:/upload", Name = "冻结定义" } }).ToList()
            };
            await store.WriteAsync(s =>
            {
                s.Workspace.Apis = [new() { Id = "POST:/upload", Path = "/upload" }];
                s.Workspace.Plans = [Plan("first"),Plan("second")];
                s.Workspace.Environments.Add(new() { Id = "local", Headers = new() { ["test"] = "secret" },
                    Variables = new() { ["name"] = "中文" }, RoleCredentials = [new() { Role = "user", Token = "fixture-token" }] });
                s.Projects.Add(new() { Id = "another", Workspace = new() { Apis = [new() { Id = "POST:/upload", Path = "/upload" }], Plans = [Plan("first")] } });
                return true;
            });
            Check(db.Queryable<PlanApiRow>().Count() == 3 && db.Queryable<AttachmentDepRow>().Count() == 9,
                "项目内接口未去重，或依赖登记不全");
            var ids = db.Queryable<ApiRow>().ToList().ToDictionary(a => a.ProjectId, a => a.Id);
            Check(ids.Count == 2 && ids.Values.Distinct().Count() == 2 && ids.Values.All(x => x > 0) &&
                db.Queryable<PlanApiRow>().ToList().All(x => x.ApiRowId == ids[x.ProjectId]), "自增接口 ID 或项目内关联错误");
            await store.WriteAsync(s => { s.Workspace.Apis.Single().Name = "更新接口"; return true; });
            Check(db.Queryable<ApiRow>().ToList().All(a => a.Id == ids[a.ProjectId]) &&
                db.Queryable<ApiRow>().Count(a => a.Name == "更新接口") == 1, "更新接口时改变了 ID 或影响其他项目");
            Check(db.Queryable<AttachmentRow>().Count(x => x.Kind == "upload") == 2, "上传内容未按项目去重");
            var env = db.Queryable<EnvironmentRow>().Single();
            Check(env.HeadersJson.Contains("secret") && env.VariablesJson.Contains("中文") &&
                db.Queryable<RoleCredentialRow>().Single().Token == "fixture-token", "环境配置或角色令牌未保存原文");
            var attachments = db.Queryable<AttachmentRow>().ToList();
            Check(attachments.All(a => a.AttachmentId > 0) && attachments.Select(a => a.AttachmentId).Distinct().Count() == attachments.Count,
                "附件未使用唯一自增 ID");
            foreach (var row in attachments)
            {
                var bytes = File.ReadAllBytes(Path.Combine(settings.ProjectDataRoot, row.StorageKey));
                Check(row.RawBytes == bytes.Length && Convert.ToHexString(SHA256.HashData(bytes)) == row.ContentHash,
                    "附件路径或明文元数据不匹配");
                if (row.Kind == "upload")
                {
                    Check(row.DedupHash == Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(".xlsx" + row.ContentHash))),
                        "上传附件去重摘要未按十六进制文本保存");
                    Check(row.StorageKey.EndsWith(".xlsx") && bytes.SequenceEqual(new byte[] { 1, 2, 3 }), "上传文件未按原始字节保存");
                    continue;
                }
                Check(row.DedupHash == (row.Kind is "snapshot" or "models" ? row.ContentHash : null), "共享附件摘要或独占附件空值错误");
                using var json = JsonDocument.Parse(bytes);
                Check(row.StorageKey.EndsWith(".json") && json.RootElement.ValueKind == JsonValueKind.Object,
                    "结构化附件不能直接作为 JSON 打开");
                if (row.Kind == "snapshot") Check(Encoding.UTF8.GetString(bytes).Contains("冻结定义"), "快照中文不可直接阅读");
            }
            var reopened = new TestPilotStore();
            var view = await reopened.ReadPlanningAsync(default);
            Check(view.Plans[0].Parameters[0].Value!["base64"]!.GetValue<string>() == "AQID" &&
                view.Plans[1].Steps[1].ApiSnapshot!.Name == "冻结定义" && view.Environments.Single().Headers["test"] == "secret", "附件重开失败");
            var unrelated = db.Queryable<PlanRow>().Where(p => p.PlanId == "second").Single();
            var path = Path.Combine(settings.ProjectDataRoot, unrelated.PlanFile);
            var dependencies = db.Queryable<AttachmentDepRow>().Where(x => x.OwnerFile == unrelated.PlanFile).ToList();
            Check(dependencies.Count == 3 && dependencies.All(x => File.Exists(Path.Combine(settings.ProjectDataRoot, x.ChildFile))),
                "计划依赖未直接保存可用路径");
            var original = File.ReadAllBytes(path);
            File.WriteAllBytes(path, new byte[original.Length]);
            try
            {
                await reopened.ReadPlanningAsync(default, "second");
                throw new Exception("未检测到同长度的附件损坏");
            }
            catch (InvalidDataException) { }
            finally { File.WriteAllBytes(path, original); }
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var single = await reopened.ReadPlanningAsync(default, "first");
                Check(single.Plans.Single().Id == "first", "单计划读取访问了其他计划的附件");
            }
            await reopened.WriteAsync(s => { s.Workspace.Plans.RemoveAt(0); return true; });
            Check(db.Queryable<AttachmentRow>().Count(x => x.Kind == "upload") == 2, "删除了其他计划共享的文件");
            var before = db.Queryable<AttachmentRow>().Count();
            int FileCount() => Directory.EnumerateFiles(Path.Combine(settings.ProjectDataRoot, "objects"), "*", SearchOption.AllDirectories).Count();
            Check(FileCount() == before, "附件目录与元数据不一致");
            try
            {
                await reopened.WriteAsync(s => { s.Workspace.Plans = [Plan("same"),Plan("same")]; return true; });
                throw new Exception("重复计划未回滚");
            }
            catch (InvalidDataException) { }
            Check(FileCount() == before && db.Queryable<AttachmentRow>().Count() == before && (await reopened.ReadPlanningAsync(default)).Plans.Single().Id == "second", "事务回滚失败");
            await reopened.WriteAsync(s =>
            {
                var pdf = Plan("pdf");
                pdf.Parameters[0].Value!["fileName"] = "报告.PDF";
                s.Workspace.Plans.Add(pdf);
                return true;
            });
            var uploadPaths = db.Queryable<AttachmentRow>().Where(a => a.ProjectId == unrelated.ProjectId && a.Kind == "upload")
                .ToList().Select(a => a.StorageKey).ToList();
            Check(uploadPaths.Count == 2 && uploadPaths.Any(x => x.EndsWith(".pdf")) && uploadPaths.Any(x => x.EndsWith(".xlsx")),
                "同内容不同格式的上传文件错误复用了扩展名");
            await reopened.WriteAsync(s => { s.Workspace.Plans.Clear(); return true; });
            Check(db.Queryable<AttachmentRow>().Count(x => x.Kind == "upload") == 1, "共享附件未回收");
            Check((await store.ReadPlanningAsync(default,projectId:"another")).Plans.Single().Name == "first", "跨项目写入");
            db.Ado.ExecuteCommand("UPDATE av_workspace SET schema_version=2");
            try { _ = new TestPilotStore(); throw new Exception("旧库未被拒绝"); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("数据库版本不匹配")) { }
            Check(db.Queryable<WorkspaceRow>().Single().SchemaVersion == 2, "旧库被自动改写");
            Console.WriteLine("PASS: plaintext JSON and raw uploads, integrity, SqlSugar schema, project isolation, deduplication, reopen, rollback and garbage collection.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous);
            if (Directory.Exists(root)) Directory.Delete(root,true);
        }
    }
}
