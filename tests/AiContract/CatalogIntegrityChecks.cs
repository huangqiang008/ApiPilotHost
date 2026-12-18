using System.Text.Json;
using System.Text.Json.Nodes;
using TestPilot.Api;

internal static class CatalogIntegrityChecks
{
    internal static async Task RunAsync(TestPilotStore store)
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        var source = JsonNode.Parse("""
        {
          "openapi":"3.0.1",
          "paths":{"/item":{"parameters":[{"$ref":"#/components/parameters/x~1id"}],"post":{
            "requestBody":{"$ref":"#/components/requestBodies/b~0ody"},
            "responses":{"200":{"description":"first","content":{"application/json":{"schema":{"$ref":"#/components/schemas/Result"}}}}}
          }}},
          "components":{
            "parameters":{"x/id":{"name":"id","in":"query","required":true,"schema":{"$ref":"#/components/schemas/Id"}}},
            "requestBodies":{"b~ody":{"required":true,"content":{"application/json":{"schema":{"$ref":"#/components/schemas/Input~1Model"}}}}},
            "schemas":{
              "Input/Model":{"type":"object","properties":{"description":{"type":"string"},"example":{"$ref":"#/components/schemas/Child"}}},
              "Child":{"properties":{"parent":{"$ref":"#/components/schemas/Input~1Model"}}},
              "Id":{"type":"integer"},"Result":{"type":"string"},"Unused":{}
            }
          }
        }
        """)!;
        var models = source["components"]!["schemas"]!;
        models["Unused"]!["description"] = new string('x', 150_000);
        TestPilotWorkspace Import()
        {
            var w = new TestPilotWorkspace { Environments = [new() { Id = "local", BaseUrl = "http://fixture.invalid" }] };
            TestPilotOpenApiImporter.Import(w, JsonSerializer.SerializeToElement(source), replaceCatalog: true);
            return w;
        }
        var catalog = Import();
        var api = catalog.Apis.Single();
        Check(api.RequestBodyRequired && api.Parameters.Single().Required, "组件必填信息丢失");
        var step = new TestPilotStep { Id = "s", ApiId = api.Id, Input = JsonNode.Parse("""{"query":{"id":1}}""")!.AsObject(),
            Assertions = [new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) }] };
        var plan = new TestPilotPlan { Id = "plan", Name = "test", EnvironmentId = "local", Steps = [step] };
        catalog.Plans.Add(plan);
        List<string> Errors() => TestPilotRunner.ValidateForExecution(plan, catalog);
        Check(Errors().Any(e => e.Contains("body")), "必填请求体缺失仍可执行");
        step.Input["body"] = null;
        Check(Errors().Any(e => e.Contains("body")), "必填请求体为 null 仍可执行");
        step.AllowInvalidInput = true;
        Check(Errors().Count > 0, "没有失败断言的负例允许放行");
        step.Assertions[0].Expected = JsonSerializer.SerializeToElement(400);
        Check(Errors().Count == 0, "明确失败断言的负例被拒绝");
        step.AllowInvalidInput = false;
        step.Input["body"] = new JsonObject();
        step.Assertions[0].Expected = JsonSerializer.SerializeToElement(200);
        TestPilotPlanSnapshot.Ensure(plan, catalog);
        Check(Errors().Count == 0 && step.ApiSnapshot!.RequestBodyRequired, "快照缺少请求契约");
        var refs = TestPilotSchemaReferences.Collect([api], catalog.Schemas);
        Check(refs.EnumerateObject().Count() == 4 && !refs.TryGetProperty("Unused", out _) &&
            refs.GetRawText().Length < 1000 && JsonElement.DeepEquals(refs, plan.SchemasSnapshot), "快照引入无关模型或遗漏循环依赖");
        // 目录总量超过限制时，只计算实际选中的接口和引用模型。
        await store.WriteAsync(s =>
        {
            s.McpEnabled = true;
            s.Projects.Add(new() { Id = "catalog", Workspace = new() { ProjectId = "catalog",
                Apis = catalog.Apis, Environments = catalog.Environments, Schemas = catalog.Schemas } });
            s.ActiveProjectId = "catalog";
            return true;
        });
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        using var hostFixture = ControllerFixture.Create(store);
        using var requestScope = hostFixture.Services.CreateScope();
        var servicesForTest = requestScope.ServiceProvider;
        var controller = ActivatorUtilities.CreateInstance<McpController>(servicesForTest);
        controller.ControllerContext = new() { HttpContext = http };
        var rpc = JsonSerializer.SerializeToElement(new { id = 1, method = "tools/call",
            @params = new { name = "testpilot_get_plan_context", arguments = new { project_id = "catalog", api_ids = new[] { api.Id },
                environment_id = "local", test_cases = "TC-001 必填请求体" } } });
        var response = (Microsoft.AspNetCore.Mvc.JsonResult)await controller.Mcp(rpc, default);
        var result = JsonSerializer.SerializeToElement(response.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("result");
        Check(!result.GetProperty("isError").GetBoolean() &&
            JsonElement.DeepEquals(result.GetProperty("structuredContent").GetProperty("definitions").GetProperty("schemas"), refs),
            "无关模型仍占用 MCP 源码上下文额度");
        await store.WriteAsync(s => { s.ActiveProjectId = "local"; s.Projects.RemoveAll(p => p.Id == "catalog"); s.McpEnabled = false; return true; });
        api.Parameters[0].Description = "[AI 推断] 编号";
        var post = source["paths"]!["/item"]!["post"]!;
        post["responses"]!["200"]!["description"] = "new";
        models["Input/Model"] = JsonNode.Parse("""{"properties":{"example":{"$ref":"#/components/schemas/Child"},"description":{"type":"string","description":"updated"}},"type":"object","x-apiverify-source":"new"}""");
        TestPilotScanChanges Diff() => TestPilotScans.Compare(catalog, Import());
        Check(Diff().AffectedPlans.Count == 0, "说明、顺序或推断来源导致误复查");
        models["Input/Model"]!["properties"]!["description"]!["type"] = "integer";
        Check(Diff().AffectedPlans.Single() == plan.Id, "名为 description 的真实字段变化未复查");
        models["Input/Model"]!["properties"]!["description"]!["type"] = "string";
        source["components"]!["requestBodies"]!["b~ody"]!["required"] = false;
        Check(Diff().AffectedPlans.Single() == plan.Id, "请求体是否必填发生变化未复查");
        models["Id"]!["type"] = "string";
        models["New"] = JsonNode.Parse("""{"type":"integer"}""");
        var next = Import();
        next.Apis.Add(new() { Id = "GET:/new", RequestSchema = JsonSerializer.SerializeToElement(JsonNode.Parse("""{"$ref":"#/components/schemas/New"}""")) });
        plan.Steps.Add(new() { Id = "new", ApiId = "GET:/new" });
        TestPilotPlanSnapshot.Ensure(plan, next);
        Check(plan.SchemasSnapshot.TryGetProperty("New", out _) && plan.SchemasSnapshot.GetProperty("Id").GetProperty("type").GetString() == "integer",
            "添加步骤后旧模型被替换或新引用丢失");
        source["components"]!["parameters"]!["x/id"] = JsonNode.Parse("""{"$ref":"#/components/parameters/x~1id"}""");
        try { Import(); throw new Exception("循环参数引用被静默忽略"); }
        catch (ArgumentException e) when (e.Message.Contains("parameters")) { }
        Console.WriteLine("PASS: required body, negative cases, component references, escaped cycles, compact snapshot, documentation-only changes and structural review.");
    }
}
