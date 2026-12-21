using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class WorkflowChecks
{
    private sealed class Service : HttpMessageHandler
    {
        internal List<string> Calls = [];
        internal string Results = "[]";
        internal string Initial = "draft";
        internal bool Reject, Corrupt;
        internal byte[] File = Encoding.UTF8.GetBytes("code,name\r\n1,\"one,two\"\r\n2,private-info");
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Calls.Add(request.RequestUri.PathAndQuery);
            if (path == "/file") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File) });
            var json = path switch
            {
                "/list" => "{\"data\":" + Results + "}",
                "/create" => "{\"id\":17}",
                "/read" => JsonSerializer.Serialize(new { state = Initial }),
                _ => "{}"
            };
            if (path == "/publish" && (!Reject || Corrupt)) Initial = "live";
            return Task.FromResult(new HttpResponseMessage(path == "/publish" && Reject ? HttpStatusCode.Conflict : HttpStatusCode.OK)
            { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private static byte[] Zip(params (string Name, string Text)[] parts)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            foreach (var part in parts)
            {
                using var file = zip.CreateEntry(part.Name).Open();
                file.Write(Encoding.UTF8.GetBytes(part.Text));
            }
        return output.ToArray();
    }

    internal static async Task RunAsync(TestPilotStore store)
    {
        void Check(bool success, string title) { if (!success) throw new Exception(title); }
        var service = new Service();
        using var http = new HttpClient(service);
        var runner = new TestPilotRunner(http, store);
        var w = new TestPilotWorkspace { ProjectId = "local", Environments = [new() { Id = "test", BaseUrl = "http://fixture.invalid" }] };
        var plan = new TestPilotPlan { Id = "flow", Name = "自动准备", EnvironmentId = "test" };
        TestPilotAssertion Status(int code) => new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(code) };
        TestPilotStep Step(string id, string path, string method = "GET", bool sendId = false)
        {
            var api = new TestPilotOperation { Id = method + ":" + path, Path = path, Method = method };
            return new() { Id = id, Name = id, ApiId = api.Id, ApiSnapshot = api, Assertions = [Status(200)],
                Input = sendId ? JsonNode.Parse("""{"query":{"id":"{{key}}"}}""")!.AsObject() : new() };
        }
        async Task<TestPilotRun> Run()
        {
            service.Calls.Clear();
            return await runner.RunPreparedAsync(new(plan, w), default, deferSave: true);
        }
        var lookup = Step("find", "/list");
        lookup.Lookup = new("$.data", "$.id", "create");
        var create = Step("create", "/create", "POST");
        create.Resource = new("测试记录", "key", "always", "del");
        create.Extract = [new() { JsonPath = "$.id", Name = "key" }];
        var configure = Step("configure", "/configure", "POST", true);
        configure.OnlyWhenCreated = "create";
        var read = Step("read", "/read", sendId: true);
        var cleanup = Step("del", "/delete", "DELETE", true);
        cleanup.AlwaysRun = true;
        plan.Steps = [lookup, create, configure, read, cleanup];
        var created = await Run();
        Check(created.Passed && created.Resources.Single().Status == "cleaned" &&
            service.Calls.SequenceEqual(["/list", "/create", "/configure?id=17", "/read?id=17", "/delete?id=17"]), "空结果应创建、配置和清理");
        service.Results = """[{"id":19}]""";
        var borrowed = await Run();
        Check(borrowed.Passed && borrowed.Resources.Count == 0 && service.Calls.SequenceEqual(["/list", "/read?id=19"]), "复用时不允许创建、配置或清理");
        foreach (var invalid in new[] { "null", "{}", "[{}]", "[{},{}]", "[{\"id\":0}]" })
        {
            service.Results = invalid;
            Check(!(await Run()).Passed && service.Calls.Count == 1, "异常查询不得回退创建");
        }

        lookup.Lookup = new("$.data[?label={{label}}]", "$.id", "create");
        plan.Parameters = [new() { Name = "label", Type = "string", Description = "准备数据标识", Value = "A" }];
        service.Results = """[{"id":18}]""";
        Check(!(await Run()).Passed && service.Calls.Count == 1, "筛选字段丢失不能视作零条匹配");
        service.Results = """[{"id":18,"label":"B"},{"id":19,"label":"A"}]""";
        Check((await Run()).Passed && service.Calls.SequenceEqual(["/list", "/read?id=19"]), "按参数复用匹配记录");
        plan.SetupTemplate = new("准备资源", "configure");
        w.Plans.Add(plan);
        var copy = new TestPilotPlan { Name = "独立业务", EnvironmentId = "test", Steps = [read] };
        SetupTemplates.Apply(w, copy, plan.Id);
        Check(copy.Parameters.Single().Value == null && copy.Steps.Select(s => s.Id).SequenceEqual(["find","create","configure","read","del"]),
            "模板展开顺序或参数隔离错误");
        copy.Steps[0].Name = "副本";
        Check(lookup.Name == "find", "模板副本改变了原计划");
        plan.SetupTemplate = null;
        plan.Parameters.Clear();
        var before = Step("before", "/read");
        var publish = Step("publish", "/publish", "POST");
        var after = Step("after", "/read");
        plan.Steps = [before, publish, after];
        publish.Transition = new("before", "after", "$.state", "draft", "live");
        before.ValidateResponse = true;
        before.ApiSnapshot!.Responses = JsonSerializer.Deserialize<JsonElement>("""
            {"200":{"content":{"application/json":{"schema":{"$ref":"#/components/schemas/Result"}}}}}
            """);
        plan.SchemasSnapshot = JsonSerializer.Deserialize<JsonElement>("""
            {"Result":{"type":"object","required":["state"],"properties":{"state":{"type":"string"}}}}
            """);
        var success = await Run();
        Check(success.Passed && success.Steps[0].Assertions.Last().Kind == "responseSchema" &&
            before.Assertions.Count == 1 && success.Steps[2].Assertions.Count == 2, "状态断言或响应结构缺失，或污染了保存的步骤");
        Check(!(await Run()).Passed && service.Calls.Count == 1, "状态前提不符仍执行了写入");
        service.Reject = true;
        service.Initial = "draft";
        publish.Transition = publish.Transition with { Rejected = true, To = "draft" };
        publish.Assertions = [Status(409)];
        Check((await Run()).Passed, "合法拒绝且未改变状态");
        after.Input["query"] = new JsonObject { ["id"] = 2 };
        Check(TestPilotRunner.ValidateForStorage(plan, w).Count > 0, "不同对象的状态前后检查被放行");
        after.Input.Clear();
        service.Corrupt = true;
        Check(!(await Run()).Passed && service.Calls.Count == 3, "拒绝后状态已变更但未检测");
        service.Initial = "draft";
        plan.SchemasSnapshot = JsonSerializer.Deserialize<JsonElement>("""{"Result":{"required":["missing"]}}""");
        var missing = await Run();
        Check(!missing.Passed && missing.Steps[0].Assertions.Last().Error!.Contains("$.missing") && service.Calls.Count == 1, "未检查缺失字段");
        var schema = JsonSerializer.Deserialize<JsonElement>("""{"default":{"content":{"application/json":{"schema":{"type":"array","items":{"type":"integer"}}}}}}""");
        Check(!ResponseContract.Check(schema, default, 201, "application/json", "[1,\"2\"]").Passed &&
            ResponseContract.Check(schema, default, 201, "application/json", "[1,2]").Passed, "数组或默认响应模型校验错误");

        var download = Step("file", "/file");
        plan.Steps = [download];
        download.Kind = "download";
        download.Attachment = new("csv");
        download.Assertions.Add(new() { Path = "$.content.rows[0].B", Expected = JsonSerializer.SerializeToElement("one,two") });
        var csv = await Run();
        Check(csv.Passed && !JsonSerializer.Serialize(csv).Contains("private-info") && !csv.Steps[0].ResponseBody!.Value.TryGetProperty("content", out _), "CSV 引号或敏感内容处理错误");
        service.File = Zip(("details.csv", "a,b"));
        download.Attachment = new("zip");
        download.Assertions[1] = new() {Path = "$.content.entries[0].name", Expected = JsonSerializer.SerializeToElement("details.csv")};
        Check((await Run()).Passed, "ZIP 清单错误");
        service.File = Zip(("other.csv", "a,b"));
        Check(!(await Run()).Passed, "ZIP 条目不匹配未失败");
        service.File = [1,2,3];
        Check(!(await Run()).Passed, "损坏 ZIP 未失败");
        service.File = Zip(("xl/workbook.xml", """<workbook xmlns:r="rel"><sheets><sheet name="单据" r:id="s1"/></sheets></workbook>"""),
            ("xl/_rels/workbook.xml.rels", """<Relationships><Relationship Id="s1" Target="worksheets/sheet1.xml"/></Relationships>"""),
            ("xl/sharedStrings.xml", """<sst><si><t>编号</t></si></sst>"""),
            ("xl/worksheets/sheet1.xml", """<worksheet><sheetData><row><c r="A1" t="s"><v>0</v></c></row><row><c r="C2"><v>42</v></c></row></sheetData></worksheet>"""));
        download.Attachment = new("xlsx", "单据");
        download.Assertions[1] = new() {Path = "$.content.headers.A", Expected = JsonSerializer.SerializeToElement("编号")};
        download.Assertions.Add(new() {Path = "$.content.rows[0].C", Expected = JsonSerializer.SerializeToElement("42")});
        Check((await Run()).Passed, "XLSX 未按关系表和实际列号定位");
        download.Attachment = new("xlsx", "错误名称");
        Check(!(await Run()).Passed, "不存在的工作表未报错");
        Console.WriteLine("PASS: preparation, transitions, response contracts, CSV, ZIP and XLSX");
    }
}
