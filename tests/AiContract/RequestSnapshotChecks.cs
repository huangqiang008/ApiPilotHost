using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class RequestSnapshotChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private sealed class Fixture : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var text = await request.Content!.ReadAsStringAsync(ct);
            if (request.RequestUri!.AbsolutePath == "/items/42")
            {
                Check(request.Headers.GetValues("X-Scope").Single() == "step" &&
                    request.Headers.GetValues("Cookie").Single() == "sid=private-cookie" &&
                    text.Contains("private-password"), "记录请求改变了实际发送内容");
            }
            if (request.RequestUri.AbsolutePath == "/upload")
                Check(text.Contains("fixture-file") && text.Contains("a.txt"), "上传内容不正确");
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"id":42}""") };
        }
    }

    internal static async Task RunAsync()
    {
        var previous = Environment.GetEnvironmentVariable("TESTPILOT_DATA_DIR");
        var root = Path.Combine(Path.GetTempPath(), "testpilot-snapshot-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", root);
        try
        {
            var store = new TestPilotStore();
            TestPilotStep Step(string path, string type, string input) => new()
            {
                Id = path.Split('/')[1], ApiId = "POST:" + path, Input = JsonNode.Parse(input)!.AsObject(),
                ApiSnapshot = new() { Id = "POST:" + path, Path = path, Method = "POST", RequestContentType = type },
                Assertions = [new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) }]
            };
            var form = Step("/form", "application/x-www-form-urlencoded",
                """{"body":{"name":"{{label}}","omit":null,"password":"private-form","count":3}}""");
            form.Extract = [new() { Name = "id", JsonPath = "$.id" }];
            var json = Step("/items/{id}", "application/json", """
                {"path":{"id":"{{id}}"},"query":{"q":"a+b /中文","accessToken":"private-query"},
                 "headers":{"X-Scope":"step"},"cookies":{"sid":"private-cookie"},
                 "body":{"id":"{{id}}","flags":[true,null],"nested":[{"password":"private-password"}],"title":"</pre><script>"}}
                """);
            json.ApiSnapshot!.Parameters = [new() { In = "path", Name = "id", Required = true }];
            var upload = Step("/upload", "multipart/form-data", """
                {"body":{"tag":"{{label}}","file":{"fileName":"a.txt","contentType":"text/plain","base64":"Zml4dHVyZS1maWxl"}}}
                """);
            var plan = new TestPilotPlan { Id = "snap", Name = "请求记录", EnvironmentId = "local", Steps = [form, json, upload] };
            await store.WriteAsync(s =>
            {
                s.Workspace.Environments.Add(new() { Id = "local", BaseUrl = "http://fixture.invalid",
                    Headers = new() { ["token"] = "private-token", ["X-Scope"] = "env", ["X-Context"] = "{{label}}" },
                    Variables = new() { ["label"] = "业务值" } });
                s.Workspace.Plans.Add(plan);
                return true;
            });
            using var client = new HttpClient(new Fixture());
            var progress = new List<string>();
            var run = await new TestPilotRunner(client, store).RunAsync(plan.Id, progress: r => progress.Add(JsonSerializer.Serialize(r)));
            Check(run.Passed, "模拟请求失败 " + string.Join(",", run.Steps.Select(s => s.Error)));
            var reopened = (await new TestPilotStore().ReadRunAsync(run.Id, default, "local"))!;
            var request = reopened.Steps[1].Request!;
            Check(request["path"]!["id"]!.ToString() == "42" && request["query"]!["q"]!.ToString() == "a+b /中文" &&
                request["headers"]!["X-Scope"]!.ToString() == "step" && request["headers"]!["X-Context"]!.ToString() == "业务值" &&
                request["headers"]!["Content-Type"]!.ToString().StartsWith("application/json") &&
                request["cookies"]!["sid"]!.ToString() == "***" && request["headers"]!["token"]!.ToString() == "***" &&
                request["body"]!["id"]!.GetValue<int>() == 42 && request["body"]!["flags"]![0]!.GetValue<bool>(), "重开报告后请求参数不正确");
            var fields = reopened.Steps[0].Request!["body"]!.AsObject();
            Check(fields["name"]!.ToString() == "业务值" && fields["count"]!.GetValue<string>() == "3" && !fields.ContainsKey("omit"), "表单参数错误");
            var multipart = reopened.Steps[2].Request!["body"]!;
            Check(multipart["tag"]!.ToString() == "业务值" && multipart["file"]!["sizeBytes"]!.GetValue<int>() == 12 &&
                multipart["file"]!["contentType"]!.ToString() == "text/plain" && multipart["file"]!["fileName"]!.ToString() == "a.txt", "文件元信息错误");
            var html = TestPilotReports.Html(reopened);
            Check(html.Contains("请求详情") && html.Contains("&lt;/pre&gt;&lt;script&gt;") && !html.Contains("<script>"), "导出报告未转义请求");
            var disk = File.ReadAllText(Directory.GetFiles(Path.Combine(root, "data", "objects"), "*.json", SearchOption.AllDirectories)
                .Single(f => Path.GetFileName(Path.GetDirectoryName(f)) == "report"));
            Check(progress.Any(p => p.Contains("X-Scope")) && progress.Append(html).Append(disk).All(p =>
                !p.Contains("private-") && !p.Contains("Zml4dHVyZS1maWxl") && !p.Contains("fixture-file")), "请求报告泄露敏感值或上传内容");
            Console.WriteLine("PASS: HTTP request snapshots, typed extraction, forms, uploads, progress, redaction, report reload and HTML.");
        }
        finally { Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", previous); }
    }
}
