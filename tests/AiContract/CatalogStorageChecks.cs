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
            Check(!db.Queryable<ApiRow>().Any() && db.Queryable<ProjectRow>().Single().SchemasFile != null &&
                db.Queryable<EnvironmentRow>().Count() == 1, "首次启动或重启写入了示例接口、模型或重复的环境");
            const string id = "POST:/items";
            await store.WriteAsync(s =>
            {
                var w = s.Workspace;
                w.Apis = [new() { Id = id, Path = "/items", Method = "POST", Notes = "保留备注", Description = "索引样本",
                    RequestSchema = JsonSerializer.SerializeToElement(new { type = "object" }),
                    Responses = JsonSerializer.SerializeToElement(new { ok = new { description = "成功" } }) }];
                w.Schemas = JsonSerializer.SerializeToElement(new { Item = new { type = "object", description = new string('a', 70000) } });
                w.LastScan = new() { Added = [id] };
                return true;
            });
            var project = db.Queryable<ProjectRow>().Single();
            var api = db.Queryable<ApiRow>().Single();
            string Content(string key) => File.ReadAllText(Path.Combine(store.Settings.ProjectDataRoot, key));
            Check(Content(project.SchemasFile!).Length > 70000 && project.ScanFile != null && Content(api.SpecFile).Contains("/items") &&
                db.Queryable<AttachmentRow>().Count() == 3, "目录附件写入失败");
            async Task FindDescription()
            {
                var page = await store.ReadDirectoryAsync(new() { ProjectId = "local", Kind = "apis", Search = "索引样本" }, default);
                Check(page.Total == 1, "说明索引重建失败");
            }
            await FindDescription();
            var cache = Directory.GetFiles(store.Settings.ProjectDataRoot, "descriptions-*.idx").Single();
            File.WriteAllBytes(cache, [255, 255, 255, 255, 255]);
            await FindDescription();
            File.Delete(cache);
            await FindDescription();
            var summary = (await store.ProjectSummariesAsync(default)).Single();
            Check(summary.ApiCount == 1 && summary.PlanCount == 0 && summary.Active, "接口项目汇总错误");

            Check(db.Queryable<WorkspaceRow>().Single().SchemaVersion == TestPilotDatabase.SchemaVersion, "新库表结构版本错误");
            var reopened = new TestPilotStore();
            var entry = await reopened.ReadApiAsync(id, default, "local");
            var dashboard = await reopened.ReadDashboardAsync(default);
            Check(entry?.Notes == "保留备注" && entry.Responses.GetProperty("ok").GetProperty("description").GetString() == "成功" &&
                dashboard.LastScan?.Added.Single() == id && dashboard.Schemas.GetProperty("Item").GetProperty("description").GetString()!.Length == 70000,
                "重开目录失败");
            await reopened.WriteAsync(s => { s.Workspace.Apis.Add(new() { Id = "GET:/new", Path = "/new" }); s.Workspace.LastScan = null; return true; });
            Check((await reopened.ReadApisAsync(default, "local")).Count == 2 && db.Queryable<ProjectRow>().Single().ScanFile == null &&
                db.Queryable<ApiRow>().First(a => a.ApiId == id).SpecFile == api.SpecFile &&
                db.Queryable<ProjectRow>().Single().SchemasFile == project.SchemasFile,
                "未复用附件或未清除扫描结果");
            Console.WriteLine("PASS: file-backed API catalog, large schemas, scan changes and reopen.");

            await reopened.WriteAsync(s =>
            {
                var w = s.Workspace;
                w.Plans.Add(new() { Id = "p1", Name = "原计划", EnvironmentId = "local", Steps = [new() { ApiId = id, ApiSnapshot = w.Apis[0] }] });
                w.Generations.Add(new() { Id = "generation1", Goal = "原生成记录", CreatedAt = DateTimeOffset.UtcNow });
                var batch = new TestPilotSuiteRun { Items = [new() { PlanId = "p1", Errors = ["原错误"] }] };
                w.SuiteRuns.Add(batch);
                w.Executions.Add(new() { Kind = "suite", SuiteRun = batch });
                return true;
            });
            var designRevision = db.Queryable<ProjectRow>().Single().DesignRevision;
            var keys = db.Queryable<AttachmentRow>().ToList().Select(a => a.StorageKey).Order().ToArray();
            var objects = Path.Combine(store.Settings.ProjectDataRoot, "objects");
            Directory.Move(objects, objects + ".backup");
            var recovery = new TestPilotStore();
            var catalog = new TestPilotOpenApiFileSource("should-not-load.json", root);
            await new WorkspaceInitializer(recovery, recovery.Settings, catalog).InitializeAsync(default);
            Check(db.Queryable<ExecutionRow>().Single().Status == "interrupted" &&
                db.Queryable<BatchRunRow>().Single().Status == "interrupted" &&
                db.Queryable<BatchItemRow>().Single().Status == "cancelled", "缺少附件时未恢复中断任务");
            Check(db.Queryable<ProjectRow>().Single().DesignRevision == designRevision &&
                db.Queryable<AttachmentRow>().ToList().Select(a => a.StorageKey).Order().SequenceEqual(keys) &&
                db.Queryable<EnvironmentRow>().Count() == 1 && !Directory.Exists(objects), "启动恢复改写了工作区设计或附件");
            try
            {
                await recovery.WriteAsync(s => { s.Workspace.Plans.Clear(); return true; });
                throw new Exception("缺失计划时允许覆盖设计");
            }
            catch (MissingAttachmentException ex) when (ex.Message.Contains("objects/") && !ex.Message.Contains(root)) { }
            Directory.Move(objects + ".backup", objects);
            var planPath = Path.Combine(store.Settings.ProjectDataRoot, db.Queryable<PlanRow>().Single().PlanFile);
            File.Move(planPath, planPath + ".backup");
            await new WorkspaceInitializer(recovery, recovery.Settings).InitializeAsync(default);
            var context = new DefaultHttpContext();
            context.Response.Body = new MemoryStream();
            await new ExceptionMiddleware(async _ => { await recovery.ReadPlanningAsync(default, "p1"); },
                Microsoft.Extensions.Logging.Abstractions.NullLogger<ExceptionMiddleware>.Instance).InvokeAsync(context);
            context.Response.Body.Position = 0;
            using var response = await JsonDocument.ParseAsync(context.Response.Body);
            var message = response.RootElement.GetProperty("error").GetString()!;
            Check(context.Response.StatusCode == 503 && message.Contains("data/objects/") && !message.Contains(root),
                "读取缺失的计划时未提示恢复附件或泄漏了服务端绝对路径");
            File.Move(planPath + ".backup", planPath);
            var restored = await recovery.ReadAsync(s => s.Workspace);
            Check(restored.Plans.Single().Steps.Single().ApiSnapshot?.Id == id &&
                restored.Generations.Single().Goal == "原生成记录" &&
                restored.SuiteRuns.Single().Items.Single().Errors.Single() == "原错误", "补回附件后原内容无法恢复");
            Console.WriteLine("PASS: restart without objects, interrupted batch, protected design and recovery after restoring files.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous);
            Directory.Delete(root, true);
        }
    }
}
