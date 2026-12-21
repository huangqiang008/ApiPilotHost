using System.Text.Json;
using System.Text.Json.Nodes;
using TestPilot.Api;

internal static class DescriptionReferenceChecks
{
    internal static async Task RunAsync()
    {
        void Check(bool value, string message) { if (!value) throw new Exception(message); }
        foreach (var text in new[] { "Data.Entities.lib_categoryrelate.category_code", "!:lib_categoryrelate.name", "P:Data.Entities.lib_category.lib_type", "[AI 推断] Data.Entities.Dto.name" })
            Check(TestPilotDescriptionText.IsReference(text), "未识别代码引用：" + text);
        foreach (var text in new[] { "父类目code, 根节点为 0", "1.材料基本性能库", "https://example.com/path", "Node.js", "1.2.3", "参考 Data.Entities.Dto.name，填写实际名称" })
            Check(!TestPilotDescriptionText.IsReference(text), "错误过滤实际说明：" + text);
        Check(TestPilotDescriptionText.IsReference("Dto.name", "name"), "未识别短字段引用");
        var legacy = JsonNode.Parse("""
            {"properties":{
              "product_name":{"description":"[代码推断] 取值自代码表达式 product.name。","x-apiverify-description-origin":"code-assignment"},
              "opaque":{"description":"[代码推断] 取值自代码表达式 x.Value。","example":{"description":"[代码推断] 取值自原文"}},
              "data":{"description":"查询结果\n[代码推断] 根据返回值及 data 赋值展开；可能因业务分支返回空值。","properties":{
                "data":{"type":"array","description":"[代码推断] 取值自代码表达式 dataGroups；变量初始化为 allData\n.Select(g => g.Key)"},
                "params_data":{"additionalProperties":{"type":"array"},"description":"{\"{params_code}\": [{params_data.data_json}]}"}
              }}
            }}
            """)!;
        TestPilotDescriptionText.Clean(legacy);
        var fields = legacy["properties"]!;
        Check(fields["product_name"]!["description"]!.ToString() == "产品名称" &&
            fields["product_name"]!["x-apiverify-description-origin"]!.ToString() == "code-assignment", "旧字段说明或来源错误");
        Check(fields["opaque"]!["description"] == null && fields["opaque"]!["example"]!["description"]!.ToString().Contains("原文"), "未知字段泄漏代码或示例被改写");
        Check(fields["data"]!["description"]!.ToString() == "查询结果" &&
            fields["data"]!["properties"]!["data"]!["description"]!.ToString() == "数据列表" &&
            fields["data"]!["properties"]!["params_data"]!["description"]!.ToString().StartsWith("以参数编码为键"), "嵌套说明仍包含代码");
        var root = Path.Combine(Path.GetTempPath(), "testpilot-description-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "Fixture.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        await File.WriteAllTextAsync(Path.Combine(root, "Dto.cs"), "public class Dto { public string name {get;set;} } // name stores the category display name");
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", Path.Combine(root, "state"));
        var store = new TestPilotStore();
        var schema = JsonNode.Parse("""{"Dto":{"type":"object","properties":{"name":{"type":"string","description":"!:lib_categoryrelate.name"},"code":{"type":"string","description":"父类目code, 根节点为 0"}},"example":{"description":"Data.Entities.Dto.name"}}}""")!;
        var workspace = new TestPilotWorkspace { Schemas = JsonSerializer.SerializeToElement(schema), Apis = new() { new() { Id = "POST:/Create", Path = "/Create", Method = "POST", Description = "创建类目", RequestSchema = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["$ref"] = "#/components/schemas/Dto" }) } } };
        var other = TestPilotPlanSnapshot.Clone(workspace.Apis[0]);
        other.Id = "POST:/Edit"; other.Path = "/Edit";
        workspace.Apis.Add(other);
        await store.WriteAsync(s => { s.Projects[0].SourcePath = root; s.Workspace = workspace; return true; });
        var reloaded = new TestPilotStore();
        var cleaned = await reloaded.ReadAsync(s => s.Workspace);
        var props = cleaned.Schemas.GetProperty("Dto").GetProperty("properties");
        Check(!props.GetProperty("name").TryGetProperty("description", out _) && props.GetProperty("code").GetProperty("description").GetString()!.StartsWith("父类目"), "旧数据清理破坏实际说明");
        Check(cleaned.Schemas.GetProperty("Dto").GetProperty("example").GetProperty("description").GetString() == "Data.Entities.Dto.name", "清理修改了样例业务值");
        var descriptions = new TestPilotDescriptionService(reloaded);
        var context = JsonSerializer.SerializeToElement(await descriptions.GetContextAsync("POST:/Create", default, "local"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var shared = JsonSerializer.SerializeToElement(await descriptions.GetContextAsync(other.Id, default, "local"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var projectId = context.GetProperty("projectId").GetString()!;
        var revision = context.GetProperty("revision").GetString()!;
        var scope = context.GetProperty("input").GetProperty("scope").GetString()!;
        var instruction = context.GetProperty("instruction").GetString()!;
        Check(scope.Contains("code-assignment") && !instruction.Contains(scope) && instruction.Contains("evidence"), "单接口范围重复或缺少证据指引");
        var target = context.GetProperty("input").GetProperty("targets").EnumerateArray().First(t => t.GetProperty("name").GetString()!.EndsWith(".name"));
        var args = new JsonArray(new JsonObject { ["id"] = target.GetProperty("id").GetString(), ["description"] = "Data.Entities.Dto.name", ["evidence"] = "name stores the category display name" });
        var statePath = Path.Combine(root, "state", "data", "apiverify.db");
        var original = await File.ReadAllBytesAsync(statePath);
        var result = JsonSerializer.SerializeToElement(await descriptions.SaveAsync(projectId, "POST:/Create", revision, args, default), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Check(result.GetProperty("added").GetInt32() == 0, "AI又保存了代码引用作为说明");
        args[0]!["description"] = "取值为 rows.Select(x => x.name)";
        var code = await descriptions.SaveAsync(projectId, "POST:/Create", revision, args, default);
        Check(JsonSerializer.SerializeToElement(code).GetProperty("Added").GetInt32() == 0, "AI 保存了代码作为说明");
        args[0]!["description"] = "类目显示名称";
        args[0]!["evidence"] = "name stores the display name";
        await descriptions.SaveAsync(projectId, "POST:/Create", revision, args, default);
        var afterInvalid = await File.ReadAllBytesAsync(statePath);
        Check(await reloaded.ReadAsync(s => s.Workspace.UpdatedAt) == cleaned.UpdatedAt &&
            original.SequenceEqual(afterInvalid), "无有效说明时改写了工作区或更新时间");
        args[0]!["evidence"] = "name stores the category display name";
        await descriptions.SaveAsync(projectId, "POST:/Create", revision, args, default);
        try
        {
            await descriptions.SaveAsync(projectId, other.Id, shared.GetProperty("revision").GetString()!, args, default);
            throw new Exception("共享模型已更新，仍接受另一个接口的旧版本");
        }
        catch (InvalidOperationException e) when (e.Message.Contains("已变更")) { }
        var saved = await reloaded.ReadAsync(s => s.Workspace);
        using var doc = JsonDocument.Parse("""{"openapi":"3.0.1","paths":{"/Create":{"post":{"responses":{"200":{"description":"ok"}}}}},"components":{"schemas":{"Dto":{"type":"object","properties":{"name":{"type":"string","description":"Data.Entities.Dto.name"},"code":{"type":"string","description":"父类目code, 根节点为 0"}}}}}}""");
        TestPilotOpenApiImporter.Import(saved, doc.RootElement);
        Check(saved.Schemas.GetProperty("Dto").GetProperty("properties").GetProperty("name").GetProperty("description").GetString() == "[AI 推断] 类目显示名称", "重新扫描的占位引用覆盖了已补说明");
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous);
        Console.WriteLine("PASS: reference-only descriptions cleared; normal prose/examples preserved; old catalog normalized; AI can replace placeholders but cannot save references; rescan preserves real AI descriptions.");
    }

}
