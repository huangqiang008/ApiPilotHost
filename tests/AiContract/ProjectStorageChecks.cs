using System.Text.Json;
using FarmPaperlessService.ApiVerify;
using Microsoft.AspNetCore.DataProtection;

internal static class ProjectStorageChecks
{
    internal static async Task RunAsync()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }
        var root = Directory.CreateTempSubdirectory("apiverify-split-").FullName;
        var previous = Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR");
        var registry = Directory.CreateDirectory(Path.Combine(root, "registry")).FullName;
        var admin = Directory.CreateDirectory(Path.Combine(root, "Admin")).FullName;
        var api = Directory.CreateDirectory(Path.Combine(root, "Api")).FullName;
        var projectFile = Path.Combine(admin, "Admin.csproj");
        var legacyPath = Path.Combine(registry, "workspace.v1.protected");
        var provider = new EphemeralDataProtectionProvider();
        var protector = provider.CreateProtector("ApiVerify.State.v1");
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var data = Path.Combine(registry, "data");
        var index = Path.Combine(data, "workspace.json");
        string FileIn(string project, string name) => Path.Combine(data, project, name);
        ApiVerifyStore Open() => new(provider);
        try
        {
            Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", registry);
            await File.WriteAllTextAsync(projectFile, "<Project />");
            var old = new ApiVerifyState { ActiveProjectId = "admin", McpEnabled = true };
            old.Ai.ApiKey = "fixture-only";
            old.Projects.Add(new() { Id = "local", Name = "local" });
            old.Projects.Add(new() { Id = "admin", Name = "Admin", SourcePath = projectFile, Workspace = new()
            {
                ProjectId = "admin", Plans = new() { new() { Id = "old", Name = "original-plan" } },
                Environments = new() { new() { Headers = new() { ["token"] = "private-fixture" } } },
                Runs = new() { new() { PlanId = "old" } }
            } });
            old.Projects.Add(new() { Id = "api", Name = "Api", SourcePath = api, Workspace = new()
            {
                ProjectId = "api", Plans = new() { new() { Id = "other", Name = "other-plan" } }
            } });
            for (var i = 0; i < 2; i++)
                old.Workspace.Plans[0].Parameters.Add(new() { Name = "file" + i, Type = "file",
                    Value = System.Text.Json.Nodes.JsonNode.Parse("""{"fileName":"校验.txt","base64":"YWJj"}""") });
            var original = protector.Protect(JsonSerializer.Serialize(old, json));
            await File.WriteAllTextAsync(legacyPath, original);
            var store = Open();
            var projects = await store.ProjectSummariesAsync(default);
            Check(projects.Single(x => x.Active).DataDirectory == Path.Combine(data, "Admin") &&
                projects.Single(x => x.Id == "local").DataDirectory == Path.Combine(data, "local") &&
                File.Exists(FileIn("local","project.json")) && !Directory.Exists(Path.Combine(admin, ".apiverify")) &&
                !Directory.Exists(Path.Combine(api, ".apiverify")), "项目目录显示错误或写入了业务源码");
            Check(await File.ReadAllTextAsync(Directory.GetFiles(registry, "before-json-*.protected").Single()) == original,
                "未保留拆分前的完整密文");
            var fileA = FileIn("Admin", "plans.json");
            var fileB = FileIn("Api", "plans.json");
            var otherTime = File.GetLastWriteTimeUtc(fileB);
            var clearIndex = await File.ReadAllTextAsync(index);
            Check(!clearIndex.Contains("original-plan") && !clearIndex.Contains("private-fixture") &&
                !clearIndex.Contains("other-plan"), "项目内容仍保存在全局索引");
            Check(clearIndex.Contains("fixture-only") &&
                (await File.ReadAllTextAsync(FileIn("Admin", "environments.json"))).Contains("private-fixture") &&
                (await File.ReadAllTextAsync(fileA)).Contains("校验.txt") &&
                await File.ReadAllTextAsync(Directory.GetFiles(FileIn("Admin", "attachments")).Single()) == "abc",
                "明文配置、中文计划或独立附件错误");
            var stale = new ApiVerifyStore(new EphemeralDataProtectionProvider());
            Check(await stale.ReadAsync(s => s.McpEnabled && s.Workspace.Runs.Count == 1 &&
                s.Workspace.Plans.Single().Parameters.All(p => p.Value!["base64"]!.ToString() == "YWJj") &&
                s.Workspace.Environments.Single().Headers["token"] == "private-fixture"), "重开丢失项目数据");
            await store.WriteAsync(s => { s.Workspace.Plans[0].Name = "changed"; return true; });
            Check(File.GetLastWriteTimeUtc(fileB) == otherTime && (await File.ReadAllTextAsync(fileA)).Contains("changed"),
                "写入一个项目影响另一个项目或未保存");
            try
            {
                await stale.WriteAsync(s => { s.Workspace.Plans.Clear(); return true; });
                throw new Exception("旧实例覆盖了已提交工作区");
            }
            catch (IOException) { }
            var saved = await File.ReadAllBytesAsync(index);
            await File.WriteAllTextAsync(Path.Combine(data, "blocked"), "fixture");
            try
            {
                await store.WriteAsync(s =>
                {
                    s.Workspace.Plans.Clear();
                    s.Projects[2].Name = "blocked";
                    return true;
                });
                throw new Exception("第二个项目目录不可写时仍提交");
            }
            catch (IOException) { }
            Check(Enumerable.SequenceEqual(saved, await File.ReadAllBytesAsync(index)) && File.Exists(fileA) &&
                await Open().ReadAsync(s => s.Workspace.Plans.Single().Name == "changed"), "跨项目失败未回滚");
            var a = FileIn("Admin", "project.json");
            var bytes = await File.ReadAllBytesAsync(a);
            await File.WriteAllBytesAsync(a, await File.ReadAllBytesAsync(FileIn("Api", "project.json")));
            try { await Open().ReadAsync(s => s.ActiveProjectId); throw new Exception("串用其他项目文件"); }
            catch (InvalidDataException) { }
            Check(Enumerable.SequenceEqual(saved, await File.ReadAllBytesAsync(index)), "损坏文件触发重写");
            await File.WriteAllBytesAsync(a, bytes);
            var interrupted = Guid.NewGuid();
            File.Move(fileA, fileA + "." + interrupted.ToString("N") + ".old");
            await File.WriteAllTextAsync(fileA, "[]");
            await File.WriteAllTextAsync(Path.Combine(data, ".pending.json"), JsonSerializer.Serialize(new
            {
                Id = interrupted, IndexHash = "uncommitted",
                Edits = new[] { new { Key = "Admin/plans.json", Existed = true, NewHash = "new" } }
            }));
            Check(await Open().ReadAsync(s => s.Workspace.Plans.Single().Name == "changed"), "未恢复中断的保存");
            await store.WriteAsync(s =>
            {
                s.Projects[1].SourcePath = null;
                s.Projects[2].SourcePath = Path.Combine(root, "absent", "Missing.csproj");
                s.Projects.Add(new() { Id = "other", Name = "admin" });
                s.Projects.Add(new() { Id = "reserved", Name = "NUL.txt" });
                s.Projects.Add(new() { Id = "traversal", Name = @"..\../test" });
                return true;
            });
            projects = await Open().ProjectSummariesAsync(default);
            Check(projects.All(p => Path.GetDirectoryName(p.DataDirectory) == data) &&
                projects.Select(p => p.DataDirectory).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 6 &&
                File.Exists(fileA) && !Directory.Exists(Path.Combine(root, "absent")) &&
                await Open().ReadAsync(s => s.Workspace.Plans.Single().Name == "changed"), "目录冲突或错误依赖源码路径");
            await store.WriteAsync(s => { s.Projects[1].Name = "新版.Admin"; return true; });
            Check(File.Exists(FileIn("新版.Admin", "plans.json")) && await Open().ReadAsync(s =>
                s.Workspace.Plans.Single().Name == "changed"), "改名丢失工作区");

            // 构造第二版索引，包含一个内嵌项目与两个源码目录下的项目。
            var files = new Dictionary<string, Guid>();
            old.Projects[0].Workspace.Plans.Add(new() { Name = "inline" });
            foreach (var p in old.Projects.Skip(1))
            {
                var version = files[p.Id] = Guid.NewGuid();
                var folder = Directory.CreateDirectory(Path.Combine(p.Id == "admin" ? admin : api, ".apiverify"));
                var cipher = protector.CreateProtector("Project").CreateProtector(p.Id).CreateProtector(version.ToString("N"))
                    .Protect(JsonSerializer.SerializeToUtf8Bytes(p.Workspace, json));
                await File.WriteAllBytesAsync(Path.Combine(folder.FullName, $"workspace.{version:N}.protected"), cipher);
                p.Workspace = new() { ProjectId = p.Id };
            }
            var v2 = "ApiVerify.Index.2\n" + protector.Protect(JsonSerializer.Serialize(new { state = old, files }, json));
            Directory.Move(data, data + "-first");
            await File.WriteAllTextAsync(legacyPath, v2);
            Check(await Open().ReadAsync(s => s.Workspace.Plans.Single().Name == "original-plan" &&
                s.Projects[0].Workspace.Plans.Single().Name == "inline"), "第二版迁移丢失项目");
            Check(Directory.GetFiles(Path.Combine(admin, ".apiverify")).Length == 1, "迁移删除了原始文件");
            Directory.Move(admin, admin + "-offline");
            Directory.Move(api, api + "-offline");
            Check(await Open().ReadAsync(s => s.Workspace.Runs.Count == 1 &&
                s.Projects[2].Workspace.Plans.Single().Name == "other-plan"), "重启依赖旧业务目录");
            Directory.Move(data, data + "-second");
            var names = old.Projects.ToDictionary(p => p.Id, p => p.Name);
            foreach (var p in old.Projects)
            {
                var folder = Directory.CreateDirectory(Path.Combine(data, p.Name)).FullName;
                var version = files[p.Id] = Guid.NewGuid();
                p.Workspace.Plans.Add(new() { Name = "v3-" + p.Id });
                var cipher = protector.CreateProtector("Project").CreateProtector(p.Id).CreateProtector(version.ToString("N"))
                    .Protect(JsonSerializer.SerializeToUtf8Bytes(p.Workspace, json));
                await File.WriteAllBytesAsync(Path.Combine(folder, $"workspace.{version:N}.protected"), cipher);
                p.Workspace = new() { ProjectId = p.Id };
            }
            var v3 = "ApiVerify.Index.3\n" + protector.Protect(JsonSerializer.Serialize(new { state = old, files, folders = names }, json));
            await File.WriteAllTextAsync(legacyPath, v3);
            Check(await Open().ReadAsync(s => s.Workspace.Plans.Single().Name == "v3-admin"), "第三版迁移丢失项目");
            Check(await new ApiVerifyStore(new EphemeralDataProtectionProvider()).ReadAsync(s =>
                s.Projects.All(p => p.Workspace.Plans.Last().Name == "v3-" + p.Id)), "新格式依赖旧密钥");
            Console.WriteLine("PASS: readable JSON, v1/v2/v3 migration, attachments, key-free restart, isolation, rollback, offline sources and renaming.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", previous);
            Directory.Delete(root, recursive: true);
        }
    }
}
