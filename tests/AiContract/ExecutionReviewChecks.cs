using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FarmPaperlessService.ApiVerify;
using Microsoft.AspNetCore.DataProtection;

internal static class ExecutionReviewChecks
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json), Json)!;
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static ApiVerifyAssertion Status() => new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) };

    internal static async Task RunAsync()
    {
        var oldData = Environment.GetEnvironmentVariable("APIVERIFY_DATA_DIR");
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", Path.Combine(Path.GetTempPath(), "apiverify-review-" + Guid.NewGuid().ToString("N")));
        var store = new ApiVerifyStore(new EphemeralDataProtectionProvider());
        Environment.SetEnvironmentVariable("APIVERIFY_DATA_DIR", oldData);
        var workspace = new ApiVerifyWorkspace { ProjectId = "review", Environments = new() { new() { Id = "local", BaseUrl = "http://fixture.invalid" } }, Apis = new() {
            new() { Id = "GET:/request", Path = "/request" }, new() { Id = "GET:/cleanup", Path = "/cleanup" },
            new() { Id = "POST:/upload", Path = "/upload", Method = "POST", RequestContentType = "multipart/form-data", RequestSchema = JsonSerializer.SerializeToElement(new {
                type = "object", required = new[] { "file" }, properties = new { file = new { type = "string", format = "binary" } }
            }) },
            new() { Id = "POST:/json", Path = "/json", Method = "POST", RequestContentType = "application/json", RequestSchema = JsonSerializer.SerializeToElement(new { type = "object" }) }
        } };
        var plan = new ApiVerifyPlan { Id = "timeouts", Name = "超时后的清理与下一行", EnvironmentId = "local", Steps = new() {
            new() { Id = "request", ApiId = "GET:/request", Assertions = new() { Status() } },
            new() { Id = "cleanup", ApiId = "GET:/cleanup", AlwaysRun = true, Assertions = new() { Status() } }
        }, DataRows = new() {
            new() { Id = "timeout", Name = "超时", Evidence = "Fixture timeout branch" },
            new() { Id = "pass", Name = "继续下一行", Evidence = "Fixture success branch" }
        } };
        workspace.Plans.Add(plan);
        await store.WriteAsync(s => { s.Projects.Add(new() { Id = "review", Workspace = workspace }); s.ActiveProjectId = "review"; return true; });
        var handler = new Handler(); var runner = new ApiVerifyRunner(new HttpClient(handler), store);
        var run = await runner.RunAsync(plan.Id);
        Check(!run.Passed && run.DataRows.Select(r => r.Status).SequenceEqual(new[] { "failed", "passed" }), "超时行误报成功或阻止下一行");
        Check(handler.Requests == 2 && handler.Cleanups == 2 && run.Steps[0].Error?.Contains("超时") == true, "超时后未清理或未记录失败步骤");
        var stalledRunner = new ApiVerifyRunner(new HttpClient(new StalledResponse()) { Timeout = TimeSpan.FromMilliseconds(40) }, store);
        var stalled = await stalledRunner.RunAsync(plan.Id);
        Check(stalled.DataRows.All(r => r.Status == "failed") && stalled.Steps.Count == 4 && stalled.Steps.All(s => s.Error?.Contains("超时") == true), "响应头后正文不返回时超时失效");

        var upload = new ApiVerifyPlan { Id = "upload", Name = "上传执行前校验", EnvironmentId = "local", Steps = new() {
            new() { Id = "prepare", ApiId = "GET:/request", Assertions = new() { Status() } },
            new() { Id = "file", ApiId = "POST:/upload", Input = JsonNode.Parse("""{"body":{"file":"{{modelFile}}"}}""")!.AsObject(), Assertions = new() { Status() } }
        }, Parameters = new() { new() { Name = "modelFile", Description = "上传的真实文件", Type = "file" } } };
        Check(ApiVerifyRunner.ValidateForStorage(upload, workspace).Count == 0, "待补文件无法保存");
        await store.WriteAsync(s => { s.Workspace.Plans.Add(upload); return true; });
        var before = handler.Requests;
        try { await runner.RunAsync(upload.Id); throw new Exception("未选文件仍执行准备请求"); } catch (InvalidOperationException) { }
        Check(handler.Requests == before, "未选文件前已发送请求");
        var pathInput = Copy(upload); pathInput.Parameters.Clear(); pathInput.Steps[1].Input["body"]!["file"] = "./models/input.step";
        Check(ApiVerifyRunner.ValidateForStorage(pathInput, workspace).Any(e => e.Contains("不能填写本机路径")), "把路径当文件发送");
        var missing = Copy(pathInput); missing.Steps[1].Input.Clear();
        Check(ApiVerifyRunner.ValidateForStorage(missing, workspace).Any(e => e.Contains("必填字段")), "缺少上传字段被放行");
        var file = JsonNode.Parse("""{"fileName":"测试.txt","contentType":"text/plain; charset=utf-8","base64":"aGVsbG8="}""")!;
        upload.Parameters[0].Value = file;
        Check((await runner.ValidateAsync(upload)).Count == 0, "合法文件及带参数MIME类型被拒绝");
        await store.WriteAsync(s => { s.Workspace.Plans[^1] = upload; return true; });
        Check((await runner.RunAsync(upload.Id)).Passed && handler.Uploads == 1, "合法MIME参数文件未上传");
        upload.Parameters[0].Value!["base64"] = "!not-base64";
        await store.WriteAsync(s => { s.Workspace.Plans[^1] = upload; return true; });
        before = handler.Requests;
        try { await runner.RunAsync(upload.Id); throw new Exception("非法文件仍执行准备请求"); } catch (InvalidOperationException) { }
        Check(handler.Requests == before && handler.Uploads == 1, "非法文件没有在首个请求前阻止执行");
        upload.Parameters[0].Value!["base64"] = Convert.ToBase64String(new byte[1_000_001]);
        Check((await runner.ValidateAsync(upload)).Any(e => e.Contains("1MB")), "文件大小限制失效");

        // 普通业务JSON也可能含base64字段，不应套用multipart文件对象规则。
        var ordinary = new ApiVerifyPlan { Id = "ordinary", Name = "业务base64字段", EnvironmentId = "local", Steps = new() {
            new() { Id = "json", ApiId = "POST:/json", Input = JsonNode.Parse("""{"body":{"base64":"business-value","purpose":"not a file object"}}""")!.AsObject() }
        } };
        Check((await runner.ValidateAsync(ordinary)).Count == 0, "普通JSON字段被误当上传文件");
        Console.WriteLine("PASS: request timeout fails its row, runs cleanup and continues; multipart required/file-path checks; pending/invalid/oversize files block all requests; MIME parameters upload; business JSON base64 is not treated as a file.");
    }

    sealed class StalledResponse : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) });
    }

    sealed class StalledStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        { await Task.Delay(Timeout.InfiniteTimeSpan, ct); return 0; }
    }

    sealed class Handler : HttpMessageHandler
    {
        internal int Requests, Cleanups, Uploads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath == "/request" && ++Requests == 1) throw new TaskCanceledException("simulated HttpClient timeout");
            if (request.RequestUri.AbsolutePath == "/cleanup") Cleanups++;
            if (request.RequestUri.AbsolutePath == "/upload")
            {
                var parts = ((MultipartFormDataContent)request.Content!).ToList();
                Check(parts.Count == 1 && parts[0].Headers.ContentType!.MediaType == "text/plain" && parts[0].Headers.ContentType!.CharSet == "utf-8", "上传MIME参数丢失");
                Check(parts[0].ReadAsByteArrayAsync(ct).GetAwaiter().GetResult().SequenceEqual("hello"u8.ToArray()), "文件没有解码成原始字节");
                Uploads++;
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
    }
}
