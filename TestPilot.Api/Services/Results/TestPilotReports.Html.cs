using System.Buffers;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace TestPilot.Api.Services.Results;

internal static partial class TestPilotReports
{
    private static string E(string? value) => WebUtility.HtmlEncode(value ?? "");

    /// <summary>离线报告只读取运行快照。动态文本统一做 HTML 编码，折叠和筛选无需脚本。</summary>
    internal static string Html(TestPilotRun run)
    {
        var passed = run.Steps.Count(s => s.Passed && !s.Skipped);
        var skipped = run.Steps.Count(s => s.Skipped);
        var failed = run.Steps.Count - passed - skipped;
        var checks = run.Steps.Sum(s => s.Assertions.Count);
        var passedChecks = run.Steps.Sum(s => s.Assertions.Count(a => a.Passed));
        var (tone, label) = TestPilotResultOverview.FromRun(run).Status switch
        {
            "passed" => ("pass", "通过"),
            "failed" => ("fail", "失败"),
            "running" => ("info", "执行中"),
            "cancelled" => ("skip", "已取消"),
            "interrupted" => ("fail", "已中断"),
            var other => ("skip", other)
        };
        var category = run.PlanCategory is null ? "历史分类未记录" :
            string.IsNullOrWhiteSpace(run.PlanCategory) ? "未分类" : run.PlanCategory;
        var environment = run.EnvironmentName ?? run.EnvironmentId ?? "历史环境未记录";
        var scope = run.Scope is { EnabledRows: > 0 } rows
            ? $"<span>{(rows.Partial ? "仅执行" : "完整执行")} {rows.SelectedIds.Count}/{rows.EnabledRows} 组 · 版本 {E(rows.PlanRevision)}</span>" : "";
        var filter = failed > 0 ? """<label><input type="checkbox">仅看失败</label>""" : "";
        var title = E(run.PlanName);
        var html = new StringBuilder($"""
            <!doctype html>
            <html lang="zh-CN">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{title} · TestPilot 执行报告</title>
            <style>{ReportStyles}</style>
            </head>
            <body>
            <main>
              <header>
                <div class="brand">
                  <svg width="28" height="28" viewBox="0 0 28 28" aria-hidden="true">
                    <rect width="28" height="28" rx="8" fill="#305ff0"/>
                    <path d="M4 12 23 5 16 24 12 16Z" fill="white"/>
                    <path d="m12 16 11-11-9 14Z" fill="#9ebaff"/>
                  </svg>
                  <strong>TestPilot</strong><span>接口测试报告</span>
                </div>
                <time datetime="{run.StartedAt:O}">开始时间　{run.StartedAt:yyyy-MM-dd HH:mm:ss} (UTC{run.StartedAt:zzz})</time>
              </header>
              <section class="panel overview">
                <div class="headline"><h1>{title}</h1><span class="badge {tone}">{E(label)}</span></div>
                <div class="meta"><span>分类　<b>{E(category)}</b></span><span>环境　<b>{E(environment)}</b></span>{scope}</div>
                <dl>
                  <div class="pass"><dt>通过步骤</dt><dd>{passed}</dd></div>
                  <div class="fail"><dt>失败步骤</dt><dd>{failed}</dd></div>
                  <div class="skip"><dt>跳过步骤</dt><dd>{skipped}</dd></div>
                  <div><dt>断言通过</dt><dd>{(checks == 0 ? "—" : $"{passedChecks} <small>/ {checks}</small>")}</dd></div>
                  <div><dt>总耗时</dt><dd>{run.ElapsedMs} <small>ms</small></dd></div>
                </dl>
              </section>
              <section class="steps">
                <div class="toolbar"><h2>执行步骤 <small>{run.Steps.Count}</small></h2>{filter}</div>
                <div class="panel">
            """);
        if (run.Unexecuted is { Count: > 0 } pending)
        {
            html.Append($"<details><summary>未执行步骤 {pending.Count}</summary><ul>");
            foreach (var step in pending)
            {
                html.Append($"<li>{E(step.RowId ?? "")} · {E(step.StepId)}");
                foreach (var group in step.Checklist.GroupBy(c => c.GroupName))
                    html.Append($" · {E(group.Key ?? "未分组")} 未执行 {group.Count()}");
                html.Append("</li>");
            }
            html.Append("</ul></details>");
        }
        if (run.Steps.Count == 0) html.Append("<p class=\"empty\">本次执行没有步骤记录</p>");
        else html.Append("""
            <div class="grid columns" aria-hidden="true">
              <span>#</span><span>步骤名称</span><span>结果</span><span>HTTP</span><span>断言通过</span><span>耗时</span>
            </div>
            """);
        for (var i = 0; i < run.Steps.Count; i++) AppendStep(html, run.Steps[i], i + 1);
        return html.Append("</div></section></main></body></html>").ToString();
    }

    private static void AppendStep(StringBuilder html, TestPilotStepResult step, int index)
    {
        var (tone, label) = step.Skipped ? ("skip", "跳过") : step.Passed ? ("pass", "通过") : ("fail", "失败");
        var name = step.DataRowName is null ? step.Name : $"{step.DataRowName} / {step.Name}";
        var role = TestPilotRoleCredentials.IsAnonymous(step.AuthRole) ? "未登录" : step.AuthRole;
        var roleLine = string.IsNullOrEmpty(role) ? "" : $"<small>执行角色：{E(role)}</small>";
        var checks = step.Assertions.Count == 0 ? "—" : $"{step.Assertions.Count(a => a.Passed)} / {step.Assertions.Count}";
        html.Append($"""
            <details class="step {tone}"{(tone == "fail" ? " open" : "")}>
              <summary class="grid">
                <span class="index">{index:00}</span>
                <span class="name">{E(name)}{roleLine}</span>
                <span class="badge">{label}</span>
                <span class="metrics">
                  <span><span class="compact">HTTP </span>{step.StatusCode?.ToString() ?? "—"}</span>
                  <span><span class="compact">断言 </span>{checks}</span>
                  <span>{step.ElapsedMs} ms</span>
                </span>
              </summary>
              <div class="detail">
            """);
        if (!string.IsNullOrEmpty(step.Error))
            html.Append($"<p class=\"error\">{E(step.Error)}</p>");
        if (step.Request is { } request)
        {
            var title = step.RequestSent ? "请求详情" : "请求详情（未发送）";
            if (step.Attempts > 1) title += $" · 第 {step.Attempts} 次";
            html.Append($"<details class=\"response\"><summary>{title}</summary><pre>{E(step.Method)} {E(step.Url)}\n{E(FormatJson(request.AsJsonElement()))}</pre></details>");
        }
        if (step.Origins is { Count: > 0 })
        {
            html.Append("<details><summary>参数来源与执行身份</summary>");
            foreach (var o in step.Origins)
                html.Append($"<p>{E(o.Location)} · {E(o.Name)} ← {E(o.Source)} {E(o.SourceStep ?? "")} {E(o.Path ?? "")} · {E(o.State)}</p>");
            html.Append("</details>");
        }
        if (step.AssertionGroups is { } groups && (step.Checklist!.Any(c => c.GroupName != null) || groups.Any(g => g.Pending > 0)))
        {
            foreach (var group in groups)
            {
                html.Append($"<h3>{E(group.Name)} · 通过 {group.Passed} · 失败 {group.Failed} · 未执行 {group.Pending}</h3><ul>");
                foreach (var i in group.Indexes)
                {
                    if (step.Checklist!.ElementAtOrDefault(i) is { PointIds.Length: > 0 } check)
                        html.Append($"<li>测试点 {E(string.Join("、", check.PointIds))} · 用例 {E(string.Join("、", check.SourceIds))}</li>");
                    if (i < step.Assertions.Count) AppendAssertion(html, step.Assertions[i]);
                    else html.Append($"<li>第 {i+1} 项未执行</li>");
                }
                html.Append("</ul>");
            }
        }
        else if (step.Assertions.Count > 0)
        {
            html.Append("<h3>断言结果</h3><ul>");
            foreach (var assertion in step.Assertions) AppendAssertion(html, assertion);
            html.Append("</ul>");
        }
        if (step.ResponseBody is { } body)
        {
            var text = body.ValueKind == JsonValueKind.String ? body.GetString() : FormatJson(body);
            html.Append($"<details class=\"response\"><summary>响应正文</summary><pre>{E(text)}</pre></details>");
        }
        else if (step.Assertions.Count == 0 && string.IsNullOrEmpty(step.Error))
            html.Append("<span>无断言或响应记录</span>");
        html.Append("</div></details>");
    }

    private static void AppendAssertion(StringBuilder html, TestPilotAssertionResult a)
    {
        var subject = a.Kind switch
        {
            "httpStatus" => "HTTP 状态码",
            "responseSchema" => "OpenAPI 响应结构",
            "contains" => "响应正文",
            _ => a.Path ?? a.Kind ?? "响应检查"
        };
        var op = a.Kind == "contains" ? (a.Operator == "notEquals" ? "不包含" : "包含") : a.Operator switch
        {
            "equals" => "等于", "notEquals" => "不等于", "arrayLength" => "数组长度等于",
            "contains" => "包含", "exists" => "存在", "greaterThan" => "大于", _ => a.Operator
        };
        var sensitive = a.Path?.Split('.', '[', ']').Any(IsToken) == true;
        string Value(JsonElement value) => sensitive ? "***" : E(FormatJson(value));

        html.Append(a.Passed ? """<li class="pass"><b>通过</b><div>""" : """<li class="fail"><b>失败</b><div>""");
        if (!string.IsNullOrWhiteSpace(a.Message) && a.Message != subject)
            html.Append($"<strong>{E(a.Message)}</strong>");
        html.Append($"<code>{E(subject)}</code> {E(op)}");
        if (a.Operator != "exists" && a.Expected is { } expected)
            html.Append($" <code>{Value(expected)}</code>");
        if (a.Actual is { } actual)
            html.Append($" <span class=\"actual\">实际值 <code>{Value(actual)}</code></span>");
        else if (a.Error is null && a.Kind == "jsonPath")
            html.Append(" <span class=\"actual\">实际值 <code>null</code></span>");
        if (!string.IsNullOrEmpty(a.Error)) html.Append($"<strong class=\"reason\">{E(a.Error)}</strong>");
        html.Append("</div></li>");
    }

    // 历史登录响应可能保留 jwToken 等字段。仅在生成报告时遮盖，不改写运行快照。
    private static bool IsToken(string name) => name.Equals("jwToken", StringComparison.OrdinalIgnoreCase)
        || name.Equals("jwtToken", StringComparison.OrdinalIgnoreCase) || name.Equals("token", StringComparison.OrdinalIgnoreCase);

    private static string FormatJson(JsonElement value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        Write(value);
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);

        void Write(JsonElement item)
        {
            if (item.ValueKind == JsonValueKind.Object)
            {
                writer.WriteStartObject();
                foreach (var field in item.EnumerateObject())
                {
                    writer.WritePropertyName(field.Name);
                    if (IsToken(field.Name)) writer.WriteStringValue("***");
                    else Write(field.Value);
                }
                writer.WriteEndObject();
            }
            else if (item.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                foreach (var child in item.EnumerateArray()) Write(child);
                writer.WriteEndArray();
            }
            else item.WriteTo(writer);
        }
    }

    private const string ReportStyles = """
        * { box-sizing:border-box }
        :root { --line:#e2e8f2; --muted:#596b85; --blue:#305ff0; --ink:#182742 }
        body { margin:0; color:var(--ink); background:#f4f6fa; font:14px/1.6 "Segoe UI","Microsoft YaHei",sans-serif;
          font-variant-numeric:tabular-nums; overflow-wrap:anywhere }
        main { width:min(1100px,94%); margin:0 auto; padding:26px 0 54px }
        header,.brand,.headline,.meta,.toolbar,label,h2 { display:flex; align-items:center; gap:12px; flex-wrap:wrap }
        header,.toolbar { justify-content:space-between }
        header { margin-bottom:20px; color:var(--muted) }
        .brand { gap:9px }
        .brand strong { font-size:19px; color:var(--ink); letter-spacing:-.5px }
        .brand span { border-left:1px solid #c7d1e0; padding-left:13px; margin-left:4px; line-height:1.2 }
        time,small,label,.meta,.columns,.index { color:var(--muted); font-size:13px; font-weight:400 }
        .panel { background:white; border:1px solid var(--line); border-radius:14px; box-shadow:0 3px 10px #152a5105 }
        .overview { padding:26px 30px 22px }
        h1,h2,h3,dd,dl,ul,p,pre { margin:0 }
        h1 { font-size:clamp(20px,2.3vw,26px); line-height:1.45 }
        .meta { margin:12px 0 22px; gap:6px 26px }
        .meta b { font-weight:500; color:var(--ink) }
        .pass { --tone:#00795f; --bg:#e2f7ef }
        .fail { --tone:#c43347; --bg:#ffebee }
        .skip { --tone:#596b85; --bg:#edf1f6 }
        .info { --tone:var(--blue); --bg:#eaf0ff }
        .badge { display:inline-flex; align-items:center; gap:6px; color:var(--tone); background:var(--bg);
          padding:3px 10px; border-radius:20px; font-size:13px; font-weight:600; white-space:nowrap }
        .badge:before,dt:before { content:""; width:7px; height:7px; border-radius:50%; background:currentColor }
        dl { display:grid; grid-template-columns:repeat(5,1fr); border-top:1px solid var(--line); padding-top:20px }
        dl div + div { border-left:1px solid var(--line); padding-left:clamp(16px,4vw,56px) }
        dt { color:var(--muted); font-size:13px; display:flex; align-items:center; gap:7px }
        dt:before { color:var(--tone,var(--blue)) }
        dd { font-size:26px; line-height:1.25; margin-top:4px; font-weight:650 }
        dd small { font-size:15px }
        .toolbar { margin:26px 2px 12px }
        h2 { font-size:18px; gap:8px }
        h2 small { background:#e3eafb; color:#3055bb; font-weight:600; padding:0 8px; border-radius:6px }
        label { cursor:pointer; gap:6px }
        input { accent-color:var(--blue); width:15px; height:15px }
        .steps:has(input:checked) .step:not(.fail) { display:none }
        .empty { text-align:center; padding:32px; color:var(--muted) }
        .grid { display:grid; grid-template-columns:32px minmax(0,1fr) 76px 62px 88px 90px 16px;
          align-items:center; justify-items:start; gap:16px; padding:16px 24px }
        .columns { padding-block:11px; background:#f8faff; border-radius:14px 14px 0 0 }
        .step { border-top:1px solid var(--line) }
        summary { list-style:none; cursor:pointer }
        summary::-webkit-details-marker { display:none }
        summary:focus-visible { outline:2px solid var(--blue); outline-offset:-3px }
        summary:after { content:""; width:7px; height:7px; border:solid #72839c; border-width:0 2px 2px 0;
          transform:rotate(45deg); margin:0 0 4px 3px }
        details[open] > summary:after { transform:rotate(225deg); margin:4px 0 0 3px }
        .step:last-child:not([open]) summary { border-radius:0 0 14px 14px }
        .step[open] > summary,.step > summary:hover { background:#f3f7ff }
        .step.fail[open] > summary { background:#fff6f6 }
        .name { font-weight:600; font-size:15px }
        .name small,li strong { display:block; margin-top:2px }
        .metrics { display:contents }
        .compact { display:none }
        .detail { padding:18px 26px 22px 72px; color:var(--muted) }
        h3,li strong { font-size:14px; color:var(--ink) }
        .error,.reason { color:#b52338; white-space:pre-wrap }
        .error { background:#fff2f3; padding:10px 14px; border-radius:7px; margin-bottom:12px }
        ul { list-style:none; padding:0 }
        li { padding:10px 0; display:grid; grid-template-columns:40px minmax(0,1fr); gap:8px; font-size:13px }
        li + li { border-top:1px dashed var(--line) }
        li b { color:var(--tone) }
        code,pre { font:13px/1.65 Consolas,"Microsoft YaHei",monospace; white-space:pre-wrap; overflow-wrap:anywhere }
        code { color:var(--ink) }
        .actual { margin-left:12px }
        .response { margin-top:8px }
        .response summary { display:flex; align-items:center; gap:8px; font-weight:600; color:var(--blue) }
        .response summary:after { border-color:currentColor }
        pre { margin-top:10px; padding:16px 20px; background:#17253d; color:#e4edff; border-radius:9px;
          max-height:60vh; overflow:auto }
        @media(max-width:800px) {
          .columns { display:none }
          .step:first-of-type { border:0 }
          .step:first-of-type > summary { border-top-left-radius:14px; border-top-right-radius:14px }
          .grid:not(.columns) { grid-template-columns:24px minmax(0,1fr) auto 14px; gap:8px; padding:16px }
          .grid:after { grid-area:1/4 }
          .grid .badge { grid-area:1/3 }
          .index { grid-area:1/1 }
          .name { grid-area:1/2; font-size:14px }
          .metrics { grid-area:2/2/3/5; justify-self:stretch; display:flex; justify-content:space-between;
            gap:6px; flex-wrap:wrap; font-size:12px; color:var(--muted) }
          h1,.name { text-wrap:balance }
          .compact { display:inline }
          .detail { padding:16px }
          .overview { padding:20px }
        }
        @media(max-width:600px) {
          main { padding:16px 0 }
          header { margin-bottom:14px; gap:6px }
          .headline,.meta { gap:8px }
          .meta { margin:10px 0 16px; column-gap:18px }
          dl { grid-template-columns:repeat(6,1fr); row-gap:16px; padding-top:16px }
          dl div { grid-column:span 2 }
          dl div:nth-child(n+4) { grid-column:span 3 }
          dl div:nth-child(4) { padding-left:0; border:0 }
          dd { font-size:22px }
          .actual { display:block; margin:2px 0 0 }
          .toolbar { margin:18px 0 10px }
          pre { padding:12px }
        }
        @media print {
          body { background:white }
          main { width:100%; padding:0 }
          label { display:none }
          summary,li { break-inside:avoid }
          pre { background:white; color:black; border:1px solid var(--line); max-height:none; overflow:visible }
        }
        """;
}
