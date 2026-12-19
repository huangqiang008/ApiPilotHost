using System.Text.Json;
using System.Text.Json.Nodes;

internal static class CoverageBatchChecks
{
    internal static void CheckMetrics()
    {
        static object FileReport(int count) => new Dictionary<string, object>
        {
            ["missing.cs"] = new
            {
                Catalog = new
                {
                    Query = new
                    {
                        Lines = new Dictionary<string, int> { ["5"] = 3 },
                        Branches = Enumerable.Range(0, count).Select(i => new
                        { Line = 5, Offset = 7, EndOffset = 12, Path = i, Hits = i == 0 ? 0 : 3 })
                    }
                }
            }
        };
        var raw = JsonSerializer.Serialize(new { A = FileReport(2), B = FileReport(10) });
        var summary = new BatchCoverage();
        var details = CoverageReader.Parse(raw, new() { ["A"] = new(), ["B"] = new() }, Path.GetTempPath(), summary);
        if (summary.Branches != new CoverageMetric(10, 12) || summary.Lines != new CoverageMetric(2, 2) ||
            summary.Methods != new CoverageMetric(2, 2) || details.Lines.Any(l => l.SourceError == null))
            throw new Exception("跨模块分母、重复命中或缺失源码处理错误");
        try
        {
            CoverageReader.Parse(raw, new() { ["C"] = new() }, Path.GetTempPath(), new());
            throw new Exception("目标模块不存在时仍采信了报告");
        }
        catch (KeyNotFoundException) { }
        Console.WriteLine("PASS: weighted branch counts 10/12, source mismatch and absent target module.");
    }

    internal static async Task RunAsync(string path)
    {
        var root = Path.GetDirectoryName(path)!;
        Environment.SetEnvironmentVariable("TESTPILOT_DATA_DIR", Path.Combine(root, "batch-state"));
        Environment.SetEnvironmentVariable("TESTPILOT_COVERAGE_PROFILE", path);
        var store = new TestPilotStore();
        var profile = CoverageProfile.Load("local")!;
        try
        {
            (profile with { BackgroundJobsDisabled = false }).Inspect();
            throw new Exception("未关闭后台任务仍允许采集");
        }
        catch (InvalidOperationException) { }
        var mismatch = Directory.CreateDirectory(Path.Combine(root, "mismatch")).FullName;
        var bad = Path.Combine(mismatch, profile.Entry);
        File.Copy(Path.Combine(profile.Directory, profile.Entry), bad);
        File.Copy(Path.ChangeExtension(typeof(CoverageBatchChecks).Assembly.Location, ".pdb"), Path.ChangeExtension(bad, ".pdb"));
        try
        {
            (profile with { Directory = mismatch }).Inspect();
            throw new Exception("未拦截符号不匹配");
        }
        catch (InvalidDataException) { }
        var plan = new TestPilotPlan
        {
            Name = "库查询",
            Id = "query",
            EnvironmentId = "sample",
            DataRowsVersion = 1,
            Parameters = [new() { Name = "library", Type = "integer", Description = "库类型" }],
            Steps = [new() { Id = "get", ApiId = "GET:/query", Input = JsonNode.Parse("""{"query":{"library":"{{library}}"}}""")!.AsObject(),
                Assertions = [new() { Kind = "httpStatus", Expected = JsonSerializer.SerializeToElement(200) }] }],
            DataRows = new[] { 1, 2 }.Select(n => new TestPilotDataRow
            {
                Id = "d" + n,
                Name = "查询" + n,
                Goal = "区分返回记录",
                Evidence = "CoverageSample Catalog.Query",
                Values = new() { ["library"] = n },
                Assertions = new() { ["get"] = [new() { Path = "$.result", Expected = JsonSerializer.SerializeToElement(n == 1 ? "standard" : "custom") }] }
            }).ToList()
        };
        await store.WriteAsync(s =>
        {
            s.Workspace = new()
            {
                Environments = [new() { Id = "sample", BaseUrl = profile.BaseUrl }],
                Apis = [new() { Id = "GET:/query", Method = "GET", Path = "/query" }]
            };
            return true;
        });
        using var host = ControllerFixture.Create(store);
        using var scope = host.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IExecutionService>();
        var generation = scope.ServiceProvider.GetRequiredService<PlanGenerationService>();
        var regression = scope.ServiceProvider.GetRequiredService<IRegressionService>();
        static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, ContractJson.Options);
        var initial = Json(await generation.ContextAsync(Json(new { project_id = "local" }), default));
        var saved = Json(await generation.SaveAsync(Json(new { project_id = "local", revision = initial.GetProperty("revision"), plans = new[] { plan } }), default));
        string? baseline = null;
        foreach (var n in new[] { 1, 2 })
        {
            var prep = await service.BatchPreparationAsync(default, "local");
            if (prep.CoverageTarget != profile.BaseUrl) throw new Exception(prep.Diagnostic);
            var request = new TestPilotExecutionRequest
            {
                Kind = "batch",
                ProjectId = "local",
                Mode = "coverage",
                PlanIds = [plan.Id],
                Selections = new() { [plan.Id] = plan.DataRows.Take(n).Select(r => r.Id).ToList() },
                Revision = prep.Revision
            };
            var check = await service.CheckBatchAsync(request, default);
            request.Revision = check.Revision;
            var task = await service.StartAsync(request, default);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(75));
            while (task.Status == "running" || task.PersistencePending)
            {
                await Task.Delay(100, limit.Token);
                task = (await service.GetAsync(task.Id, limit.Token, "local"))!;
            }
            var reopened = new TestPilotStore();
            var batch = (await reopened.ReadExecutionAsync(task.Id, default, "local"))!.SuiteRun!;
            var details = await reopened.ReadCoverageAsync(batch.Id, default, "local");
            var report = await reopened.ReadRunAsync(batch.Items.Single().RunId ?? "", default, "local");
            var json = JsonSerializer.Serialize(new { batch, report, details }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            File.WriteAllText(Path.Combine(root, $"batch-{n}.json"), json);
            if (batch.Coverage.Status != "complete" || batch.Status != "passed" || report?.Scope?.BatchId != batch.Id ||
                report.DataRows.Count != n || batch.Full != (n == 2) || batch.Coverage.CalledApis.Count != 1 ||
                details?.Lines.Where(l => l.Method.Contains("::Query(") && l.Source != null).SelectMany(l => l.Branches).Count(b => b.Hits > 0) != n ||
                !details.Lines.Any(l => l.Method.Contains("::Uncalled(") && l.Hits == 0))
                throw new Exception($"批次验收失败 {task.Error} {batch.Coverage.Diagnostic} {batch.Status} {batch.Coverage.Status}");
            var gaps = Json(await regression.QueryAsync(new("local", "gaps", batch.Id), default));
            if (gaps.GetProperty("total").GetInt32() == 0) throw new Exception("没有补测线索");
            if (baseline == null) baseline = batch.Id;
            else
            {
                var diff = Json(await regression.QueryAsync(new("local", "compare", batch.Id, baseline), default));
                if (!diff.GetProperty("changes").ToString().Contains("d2") && diff.GetProperty("changes").GetArrayLength() < 2)
                    throw new Exception("批次范围变化未展示");
                var draft = JsonNode.Parse(saved.GetProperty("plans")[0].GetRawText())!;
                var extra = draft["dataRows"]![1]!.DeepClone();
                extra["id"] = "d3";
                extra["name"] = "补测";
                draft["dataRows"]!.AsArray().Add(extra);
                var payload = new JsonObject
                {
                    ["project_id"] = "local",
                    ["revision"] = saved.GetProperty("revision").GetString(),
                    ["plans"] = new JsonArray(draft),
                    ["preview_only"] = true,
                    ["supplement_batch_id"] = batch.Id
                };
                var proposal = Json(await generation.SaveAsync(Json(payload), default));
                if (proposal.GetProperty("changes")[0].GetProperty("duplicates").GetArrayLength() != 1 ||
                    (await reopened.ReadPlanningAsync(default, "query", "local")).Plans.Single().DataRows.Count != 2)
                    throw new Exception("补测预览未识别重复组或写入了计划");
                File.WriteAllText(Path.Combine(root, "supplement.json"), proposal.GetRawText());
                draft["dataRows"]![0]!["enabled"] = false;
                try { await generation.SaveAsync(Json(payload), default); throw new Exception("补测停用了原组"); }
                catch (ArgumentException) { }
                draft["dataRows"]![0]!["enabled"] = true;
                extra["values"]!["library"] = 3;
                extra["name"] = "查询3";
                var updated = Json(await generation.SaveAsync(Json(payload), default));
                payload.Remove("preview_only");
                payload["preview_revision"] = proposal.GetProperty("previewRevision").GetString();
                try { await generation.SaveAsync(Json(payload), default); throw new Exception("沿用了旧预览"); }
                catch (ArgumentException) { }
                payload["preview_revision"] = updated.GetProperty("previewRevision").GetString();
                var adopted = Json(await generation.SaveAsync(Json(payload), default));
                if (adopted.GetProperty("saved").GetInt32() != 1 ||
                    !(await reopened.ReadPlanningAsync(default, "query", "local")).Plans.Single().DataRows.Select(r => r.Id).SequenceEqual(["d1", "d2", "d3"]))
                    throw new Exception("补测确认未保留原组或未追加新组");
                Console.WriteLine("PASS: coverage gaps, batch comparison, non-mutating preview, stale rejection and confirmed supplement.");
            }
            Console.WriteLine($"PASS batch-{n} Query {n}/2, saved and reopened. {batch.Coverage.Build!.Fingerprint}");
        }
    }
}
