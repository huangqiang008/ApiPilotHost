using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace TestPilot.Api.Services.Results;

internal static class TestPilotReports
{
    /// <summary>按步骤标识比较响应、断言和结果，耗时单列。差异达到上限后设置 truncated，调用方不能据此认定已列出全部变化。</summary>
    internal static object Compare(TestPilotRun baseline, TestPilotRun current)
    {
        var changes = new List<object>();
        void Diff(JsonNode? left, JsonNode? right, string path)
        {
            if (changes.Count >= 1000 || TestPilotJson.DeepEquals(left, right)) return;
            if (left is JsonObject a && right is JsonObject b)
            { foreach (var key in a.Select(p => p.Key).Union(b.Select(p => p.Key))) Diff(a[key], b[key], path + "/" + key.Replace("~", "~0").Replace("/", "~1")); }
            else if (left is JsonArray x && right is JsonArray y)
            { for (var i = 0; i < Math.Max(x.Count, y.Count); i++) Diff(i < x.Count ? x[i] : null, i < y.Count ? y[i] : null, path + "/" + i); }
            else changes.Add(new { path, before = left?.DeepClone(), after = right?.DeepClone() });
        }
        // 旧数据行会多次使用同一批步骤 ID。组合行 ID 和步骤 ID 可在报告间定位同一次输入。
        string StepKey(TestPilotStepResult s) => s.DataRowId is null ? (string.IsNullOrEmpty(s.StepId) ? s.Name : s.StepId) : JsonSerializer.Serialize(new[] { s.DataRowId, s.StepId });
        JsonNode Body(TestPilotRun run) => JsonSerializer.SerializeToNode(run.Steps.ToDictionary(StepKey,
            s => new { s.DataRowName, s.ApiId, s.StatusCode, s.Passed, s.Skipped, s.Error, s.ResponseBody, s.Assertions }))!;
        Diff(Body(baseline), Body(current), "");
        return new { baselineId = baseline.Id, currentId = current.Id, samePlan = baseline.PlanId == current.PlanId,
            elapsedDeltaMs = current.ElapsedMs - baseline.ElapsedMs, baselinePassed = baseline.Passed, currentPassed = current.Passed,
            steps = current.Steps.Select(s => new { s.StepId, s.DataRowId, s.Name, elapsedDeltaMs = s.ElapsedMs - (baseline.Steps.FirstOrDefault(b => b.StepId == s.StepId && b.DataRowId == s.DataRowId)?.ElapsedMs ?? 0) }),
            changes, truncated = changes.Count >= 1000 };
    }

    /// <summary>自包含的历史报告。计划名、响应和错误文本来自工作区或远端，拼入页面前通过 E 做 HTML 编码。</summary>
    internal static string Html(TestPilotRun run)
    {
        static string E(object? text) => WebUtility.HtmlEncode(text?.ToString() ?? "");
        var rows = string.Join("", run.Steps.Select(s => $"<tr><td>{E(s.DataRowName is null ? s.Name : s.DataRowName + " / " + s.Name)}{(string.IsNullOrEmpty(s.AuthRole) ? "" : "<br>执行角色：" + E(TestPilotRoleCredentials.IsAnonymous(s.AuthRole) ? "未登录" : s.AuthRole))}</td><td>{(s.Skipped ? "跳过" : s.Passed ? "通过" : "失败")}</td><td>{s.StatusCode}</td><td>{s.ElapsedMs}</td><td><pre>{E(s.Error)}\n{E(s.ResponseBody)}\n{E(JsonSerializer.Serialize(s.Assertions))}</pre></td></tr>"));
        return $"<!doctype html><html lang=\"zh-CN\"><meta charset=\"utf-8\"><title>{E(run.PlanName)}</title><style>body{{font:14px sans-serif;margin:32px}}table{{width:100%;border-collapse:collapse}}td,th{{border:1px solid #ccc;padding:10px;text-align:left}}pre{{white-space:pre-wrap;overflow-wrap:anywhere}}</style><h1>{E(run.PlanName)}</h1><p>{E(run.StartedAt.ToString("O"))} · {E(run.Status)} · {run.ElapsedMs} ms</p><p>分类：{E(run.PlanCategory is null ? "历史分类未记录" : string.IsNullOrWhiteSpace(run.PlanCategory) ? "未分类" : run.PlanCategory)} · 环境：{E(run.EnvironmentName ?? run.EnvironmentId ?? "历史环境未记录")}</p><p>{E(run.Scope is { EnabledRows: > 0 } scope ? $"{(scope.Partial ? "仅执行" : "完整执行")} {scope.SelectedIds.Count}/{scope.EnabledRows} 组 · 版本 {scope.PlanRevision}" : "")}</p><table><thead><tr><th>步骤</th><th>结果</th><th>HTTP</th><th>耗时ms</th><th>响应与断言</th></tr></thead><tbody>{rows}</tbody></table></html>";
    }

    /// <summary>保留的工作簿导出实现。当前 Report 路由仅开放 HTML，增加导出格式时需同步更新路由和页面入口。</summary>
    internal static byte[] Excel(TestPilotRun run)
    {
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var values = new List<string[]> { new[] { "计划", "数据行ID", "数据行", "步骤", "结果", "HTTP", "耗时ms", "错误", "响应", "断言" } };
        values.AddRange(run.Steps.Select(s => new[] { run.PlanName, s.DataRowId ?? "", s.DataRowName ?? "", s.Name, s.Skipped ? "跳过" : s.Passed ? "通过" : "失败", s.StatusCode?.ToString() ?? "", s.ElapsedMs.ToString(), s.Error ?? "", s.ResponseBody?.ToString() ?? "", JsonSerializer.Serialize(s.Assertions) }));
        var sheet = new XDocument(new XElement(ns + "worksheet", new XElement(ns + "sheetData", values.Select(row => new XElement(ns + "row",
            row.Select(text => new XElement(ns + "c", new XAttribute("t", "inlineStr"), new XElement(ns + "is", new XElement(ns + "t", new string(text.Where(ch => ch is '\r' or '\n' or '\t' || ch >= ' ').Take(32767).ToArray()))))))))));
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            void Add(string path, string text) { using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false)); writer.Write(text); }
            Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>");
            Add("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Add("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"执行报告\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            Add("xl/worksheets/sheet1.xml", sheet.ToString());
        }
        return stream.ToArray();
    }
}
