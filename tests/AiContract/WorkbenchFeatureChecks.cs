using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FarmPaperlessService.ApiVerify;
using Microsoft.AspNetCore.DataProtection;

internal static class WorkbenchFeatureChecks
{
    internal static async Task RunAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var oldData = Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR");
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", Path.Combine(Path.GetTempPath(), "apiverify-features-" + suffix));
        var store = new ApiVerifyStore(new EphemeralDataProtectionProvider());
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", oldData);
        var source = Path.Combine(Path.GetTempPath(), "apiverify-scan-" + suffix);
        Directory.CreateDirectory(source);
        var first = Path.Combine(source, "First.csproj");
        await File.WriteAllTextAsync(first, "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        var schema = "string";
        Task<JsonDocument> Scan(string root, string project, CancellationToken ct) => Task.FromResult(JsonDocument.Parse("""
            {"openapi":"3.0.1","paths":{"/test":{"get":{"responses":{"200":{"content":{"application/json":{"schema":{"$ref":"#/components/schemas/Dto"}}}}}}}},"components":{"schemas":{"Dto":{"type":"object","properties":{"value":{"type":"TYPE"}}}}}}
            """.Replace("TYPE", schema)));
        string Id(object preview) => JsonSerializer.SerializeToElement(preview, new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("previewId").GetString()!;
        void Check(bool value, string message) { if (!value) throw new Exception(message); }
        await store.WriteAsync(s => { s.Projects.Clear(); s.ActiveProjectId = suffix; s.Projects.Add(new() { Id = suffix, SourcePath = source, Workspace = new() { ProjectId = suffix, Environments = new() { new() { Id = "local", BaseUrl = "http://fixture.test" } } } }); return true; });
        var scans = new ApiVerifyScans(store);
        await scans.ApplyAsync(Id(await scans.PrepareAsync(source + Path.DirectorySeparatorChar, default, Scan)), default);
        Check(await store.ReadAsync(s => s.Projects.Count == 1 && s.Workspace.Apis.Count == 1), "目录扫描没有复用已有项目");
        await File.WriteAllTextAsync(Path.Combine(source, "Second.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        await scans.ApplyAsync(Id(await scans.PrepareAsync(source, default, Scan)), default);
        Check(await store.ReadAsync(s => s.Projects.Count == 2), "多项目扫描重复创建首个项目");
        await scans.ApplyAsync(Id(await scans.PrepareAsync(first, default, Scan)), default);
        Check(await store.ReadAsync(s => s.Projects.Count == 2), "单项目扫描没有复用多项目扫描结果");
        await store.WriteAsync(s => { s.ActiveProjectId = suffix; s.Workspace.Plans.Add(new() { Id = "test", Name = "扫描关联", EnvironmentId = "local", Steps = new() { new() { Id = "s", ApiId = "GET:/test" } } }); return true; });
        schema = "integer";
        var preview = await scans.PrepareAsync(first, default, Scan);
        var serialized = JsonSerializer.SerializeToElement(preview, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Check(serialized.GetProperty("projects")[0].GetProperty("changes").GetProperty("changed").GetArrayLength() == 1, "引用模型变更未被发现");
        await scans.ApplyAsync(Id(preview), default);
        Check(await store.ReadAsync(s => s.Projects.First(p => p.Id == suffix).Workspace.Plans[0].NeedsReview), "受影响计划未标记待复查");
        preview = await scans.PrepareAsync(first, default, Scan);
        await store.WriteAsync(s => { s.Workspace.Plans[0].Description = "changed"; return true; });
        try { await scans.ApplyAsync(Id(preview), default); throw new Exception("过期预览覆盖了计划修改"); }
        catch (InvalidOperationException) { }
        Console.WriteLine("PASS: canonical scan identity across root/directory/csproj, preview, referenced-schema changes, plan review and revision conflicts.");
    }
}
