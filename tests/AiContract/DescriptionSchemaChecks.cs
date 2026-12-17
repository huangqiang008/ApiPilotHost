using System.Text.Json;
using System.Text.Json.Nodes;
using FarmPaperlessService.ApiVerify;
using Microsoft.AspNetCore.DataProtection;

internal static class DescriptionSchemaChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value, Json);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    internal static async Task RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "apiverify-description-schema-" + Guid.NewGuid().ToString("N"));
        var web = Path.Combine(root, "Web"); var shared = Path.Combine(root, "Shared");
        Directory.CreateDirectory(web); Directory.CreateDirectory(shared);
        var projectFile = Path.Combine(web, "Fixture.csproj");
        await File.WriteAllTextAsync(projectFile, """<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><ProjectReference Include="../Shared/Shared.csproj" /></ItemGroup></Project>""");
        await File.WriteAllTextAsync(Path.Combine(shared, "Shared.csproj"), """<Project Sdk="Microsoft.NET.Sdk" />""");
        var sharedSource = Path.Combine(shared, "Dto.cs");
        const string evidence = "name stores the display name";
        await File.WriteAllTextAsync(sharedSource, "public class Dto { public string name {get;set;} } // " + evidence);
        await File.WriteAllTextAsync(Path.Combine(web, "FixtureController.cs"), "public class FixtureController { public object Direct() => new { total = 1 }; }");
        var previous = Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR");
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", Path.Combine(root, "state"));
        try
        {
            var protection = new EphemeralDataProtectionProvider();
            var store = new ApiVerifyStore(protection);
            using var oldDocument = JsonDocument.Parse("""
                {"openapi":"3.0.1","paths":{
                  "/Direct":{"get":{"responses":{"200":{"description":"保存的响应说明","content":{"application/json":{"schema":{"$ref":"#/components/schemas/Result"}},"text/json":{"schema":{"$ref":"#/components/schemas/Result"}}}}}}},
                  "/Other":{"get":{"responses":{"200":{"content":{"application/json":{"schema":{"$ref":"#/components/schemas/Result"}}}}}}},
                  "/Unknown":{"get":{"responses":{"200":{"content":{"application/json":{"schema":{"$ref":"#/components/schemas/Result"}}}}}}}},
                 "components":{"schemas":{"Result":{"type":"object","properties":{"status":{"type":"integer","description":"[AI 推断] 保存的业务状态"},"data":{"type":"object","nullable":true,"description":"[AI 推断] 接口返回的业务数据"},"description":{"type":"string"}}},"Dto":{"type":"object","properties":{"name":{"type":"string","description":"[AI 推断] 保存的显示名称"},"description":{"type":"string","description":"[AI 推断] 保存的业务备注"}}}}}}
                """);
            var workspace = new ApiVerifyWorkspace();
            ApiVerifyOpenApiImporter.Import(workspace, oldDocument.RootElement);
            var direct = workspace.Apis.First(a => a.Path == "/Direct");
            direct.Description = "已有接口说明"; direct.Notes = "用户备注"; direct.Tags.Add("用户标签");
            direct.RequestSchema = Element(new { type = "string", description = "已有请求定义" });
            workspace.Plans.Add(new() { Id = "saved", ReviewReasons = new() { "已有审核原因" }, Steps = new() { new() { Id = "read", ApiId = direct.Id } } });
            await store.WriteAsync(s => { s.Projects[0].SourcePath = projectFile; s.Workspace = workspace; return true; });
            var scans = 0; var field = "total"; var fail = false;
            var schemas = new ApiVerifyDescriptionSchemas(store) { Scan = (_, _, _) =>
            {
                scans++;
                if (fail) throw new InvalidOperationException("fixture scan failed");
                var paths = new JsonObject();
                foreach (var route in new[] { "Direct", "Other", "Unknown", "NewEndpoint" })
                {
                    var data = route switch {
                        "Direct" => JsonNode.Parse("""{"type":"object","nullable":true,"properties":{"rows":{"type":"array","items":{"$ref":"#/components/schemas/Dto"}}}}"""),
                        "Other" => JsonNode.Parse("""{"type":"object","properties":{"url":{"type":"string"}}}"""),
                        _ => JsonNode.Parse("""{"type":"object"}""")
                    };
                    if (route == "Direct") data!["properties"]![field] = new JsonObject {
                        ["type"] = "integer", ["description"] = "[代码推断] 取值自代码表达式 1。", ["x-apiverify-description-origin"] = "code-assignment"
                    };
                    var schema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject {
                        ["status"] = new JsonObject { ["type"] = "integer" }, ["data"] = data
                    } };
                    paths["/" + route] = new JsonObject { ["get"] = new JsonObject { ["responses"] = new JsonObject { ["200"] = new JsonObject {
                        ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = schema }, ["text/json"] = new JsonObject { ["schema"] = schema.DeepClone() } }
                    } } } };
                }
                return Task.FromResult(JsonDocument.Parse(new JsonObject { ["openapi"] = "3.0.1", ["paths"] = paths,
                    ["components"] = JsonNode.Parse("""{"schemas":{"Dto":{"type":"object","properties":{"name":{"type":"string"},"description":{"type":"string"}}}}}""") }.ToJsonString()));
            } };
            var service = new ApiVerifyDescriptionService(store, schemas);
            try { await service.GetContextAsync("GET:/Missing", default); throw new Exception("不存在的接口取得了上下文"); }
            catch (KeyNotFoundException) { }
            Check(scans == 0, "无效接口触发了源码扫描");
            var manifest = Element(await service.PrepareAsync(null, default));
            Check(manifest.GetProperty("sourceSchema").GetProperty("expandedApis").GetInt32() == 2 && scans == 1, "全项目 context 未自动展开 data");
            Check(manifest.GetProperty("sourceSchema").GetProperty("status").GetString() == "partial" &&
                manifest.GetProperty("sourceSchema").GetProperty("unresolvedApis").EnumerateArray().Single().GetString() == "GET:/Unknown", "未报告无法推断的 data");
            var refreshedAt = await store.ReadAsync(s => s.Workspace.UpdatedAt);
            var context = Element(await service.GetContextAsync(direct.Id, default));
            Check(await store.ReadAsync(s => s.Workspace.UpdatedAt) == refreshedAt, "重复读取未变更的模型重新写入了工作区");
            Check(scans == 1, "逐接口补说明重复构建未变更的源码");
            var target = context.GetProperty("input").GetProperty("targets").EnumerateArray().First(t => t.GetProperty("name").GetString()!.EndsWith(".total"));
            var items = new JsonArray(new JsonObject { ["id"] = target.GetProperty("id").GetString(), ["description"] = "返回记录总数", ["evidence"] = "public object Direct()" });
            var result = Element(await service.SaveAsync(context.GetProperty("projectId").GetString()!, direct.Id, context.GetProperty("revision").GetString()!, items, default));
            Check(result.GetProperty("added").GetInt32() == 1, "未保存新展开的返回字段说明");
            await service.GetContextAsync(direct.Id, default);
            var saved = await store.ReadAsync(s => s.Workspace);
            JsonElement Data(ApiVerifyWorkspace w, string route) => w.Apis.First(a => a.Path == route).Responses.GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("properties").GetProperty("data");
            Check(Data(saved, "/Direct").GetProperty("properties").GetProperty("total").GetProperty("description").GetString() == "[AI 推断] 返回记录总数", "重新读取上下文丢失已保存说明");
            Check(Data(saved, "/Other").GetProperty("properties").EnumerateObject().Select(p => p.Name).SequenceEqual(new[] { "url" }), "不同接口的 data 结构混在一起");
            var refreshed = saved.Apis.First(a => a.Id == direct.Id);
            Check(refreshed.Description == direct.Description && refreshed.Notes == direct.Notes && refreshed.Tags.SequenceEqual(direct.Tags) && refreshed.RequestSchema!.Value.GetRawText() == direct.RequestSchema!.Value.GetRawText(), "刷新返回结构改动了接口或请求信息");
            Check(refreshed.Responses.GetProperty("200").GetProperty("description").GetString() == "保存的响应说明" &&
                refreshed.Responses.GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("properties").GetProperty("status").GetProperty("description").GetString() == "[AI 推断] 保存的业务状态", "引用模型展开后丢失原响应说明");
            Check(!refreshed.Responses.GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("properties").TryGetProperty("description", out _), "把已删除的 description 业务字段误当说明合并回来");
            Check(saved.Schemas.GetProperty("Dto").GetProperty("properties").GetProperty("name").GetProperty("description").GetString() == "[AI 推断] 保存的显示名称", "丢失引用的返回模型说明");
            Check(saved.Schemas.GetProperty("Dto").GetProperty("properties").GetProperty("description").GetProperty("description").GetString() == "[AI 推断] 保存的业务备注", "名为 description 的业务字段丢失已保存说明");
            Check(saved.Apis.Count == 3 && !saved.Apis.Any(a => a.Path == "/NewEndpoint"), "补说明增删了接口目录");
            var plan = saved.Plans.Single();
            Check(plan.NeedsReview && plan.ReviewReasons.Contains("已有审核原因") && plan.ReviewReasons.Contains(direct.Id) && plan.Steps[0].ApiSnapshot!.Responses.GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").TryGetProperty("$ref", out _), "响应结构变化未保留计划快照及审核原因");
            var stale = Element(await service.GetContextAsync(direct.Id, default));
            Check(stale.GetProperty("sourceSchema").GetProperty("updatedApis").GetInt32() == 0, "连续读取上下文反复更新同一目录");
            var timestamp = File.GetLastWriteTimeUtc(sharedSource);
            await File.AppendAllTextAsync(sharedSource, "\n// changed shared source");
            File.SetLastWriteTimeUtc(sharedSource, timestamp);
            field = "updatedTotal";
            try { await service.SaveAsync(stale.GetProperty("projectId").GetString()!, direct.Id, stale.GetProperty("revision").GetString()!, new JsonArray(), default); throw new Exception("接受了源码变化后的旧上下文"); }
            catch (InvalidOperationException e) when (e.Message.Contains("已变更")) { }
            var updated = Element(await service.GetContextAsync(direct.Id, default));
            Check(scans == 2 && updated.GetProperty("input").GetProperty("targets").EnumerateArray().Any(t => t.GetProperty("name").GetString()!.EndsWith(".updatedTotal")), "引用项目源码变化后未重新推断");
            var afterChange = await store.ReadAsync(s => s.Workspace);
            Check(!Data(afterChange, "/Direct").GetProperty("properties").TryGetProperty("total", out _), "结构刷新保留了过期返回字段");
            await File.AppendAllTextAsync(sharedSource, "\n// scan fails next"); fail = true;
            var beforeFailure = Element(afterChange.Apis).GetRawText();
            var failed = Element(await service.GetContextAsync(direct.Id, default));
            Check(failed.GetProperty("sourceSchema").GetProperty("status").GetString() == "failed" && failed.GetProperty("sourceSchema").GetProperty("error").GetString() == "fixture scan failed", "扫描失败未报告具体原因");
            Check(Element(await store.ReadAsync(s => s.Workspace.Apis)).GetRawText() == beforeFailure, "扫描失败覆盖了接口目录");
            fail = false;
            Check((await schemas.RefreshAsync("local", default)).Status == "partial" && scans == 4, "失败结果被缓存，不能重试");
            var reopened = await new ApiVerifyStore(protection).ReadAsync(s => s.Workspace);
            Check(Data(reopened, "/Direct").GetProperty("properties").TryGetProperty("updatedTotal", out _), "展开结构未持久保存");
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            try { await schemas.RefreshAsync("local", cancelled.Token); throw new Exception("吞掉了取消信号"); } catch (OperationCanceledException) { }
            Console.WriteLine("PASS: description context expands/persists response data before collecting targets; cached scans, shared-source invalidation, saved descriptions, per-API isolation, plan snapshots, stale revisions and scan failure/retry work without external AI or business requests.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", previous);
            Directory.Delete(root, true);
        }
    }

}
