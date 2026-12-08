using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiPilot;

public sealed partial class ApiPilotController
{
    private static IEnumerable<object> FeatureTools()
    {
        object Schema(object properties, params string[] required) => new { type = "object", properties, required, additionalProperties = false };
        object Text() => new { type = "string" };
        object Id(string name) => new Dictionary<string, object> { [name] = Text() };
        yield return Tool("apipilot_get_overview", "读取当前项目的设计覆盖、实际通过、待补参数与就绪状态。", Schema(new { }), Array.Empty<string>());
        yield return Tool("apipilot_list_suites", "列出当前项目测试集和批量执行记录。", Schema(new { }), Array.Empty<string>());
        yield return Tool("apipilot_save_suite", "保存测试集，不执行请求；计划顺序运行，变量隔离。", Schema(new { suite_id = Text(), name = Text(), plan_ids = new { type = "array", minItems = 1, maxItems = 50, items = Text() } }, "suite_id", "name", "plan_ids"), Array.Empty<string>());
        yield return Tool("apipilot_validate_suite", "整批检查测试集执行条件，不发送请求。", Schema(Id("suite_id"), "suite_id"), Array.Empty<string>());
        yield return Tool("apipilot_start_execution", "明确要求运行时使用：后台执行已保存计划或测试集；返回执行ID，通过 get_execution 查看，stop_execution 停止。", Schema(new { kind = new { type = "string", @enum = new[] { "plan", "suite" } }, target_id = Text() }, "kind", "target_id"), Array.Empty<string>());
        yield return Tool("apipilot_get_execution", "读取实时执行状态、当前步骤及脱敏结果。", Schema(Id("execution_id"), "execution_id"), Array.Empty<string>());
        yield return Tool("apipilot_stop_execution", "明确停止运行中的任务，停止后续请求；远端已产生的副作用不回滚。", Schema(Id("execution_id"), "execution_id"), Array.Empty<string>());
        yield return Tool("apipilot_apply_scan", "应用先前生成的扫描预览；项目变化则拒绝，需重新预览。", Schema(Id("preview_id"), "preview_id"), Array.Empty<string>());
        yield return Tool("apipilot_review_plan", "用户已复查计划后，用最新接口快照更新计划并清除待复查标记；不执行。", Schema(Id("plan_id"), "plan_id"), Array.Empty<string>());
        yield return Tool("apipilot_compare_runs", "比较本项目两次脱敏运行的响应、状态、断言与耗时。", Schema(new { run_id = Text(), baseline_id = Text() }, "run_id", "baseline_id"), Array.Empty<string>());
        yield return Tool("apipilot_export_project", "导出项目备份，默认移除认证头、变量值、参数值、运行记录和源码绑定；include_secrets=true需用户明确要求。", Schema(new { project_id = Text(), include_secrets = new { type = "boolean" } }, "project_id"), Array.Empty<string>());
        yield return Tool("apipilot_preview_import", "预览备份的新建或合并；保留已有同ID数据，返回确认用 previewId；不写入。", Schema(new { mode = new { type = "string", @enum = new[] { "new", "merge" } }, backup = new { type = "object", additionalProperties = true } }, "mode", "backup"), Array.Empty<string>());
        yield return Tool("apipilot_apply_import", "应用已检查的项目导入预览，目标变化则拒绝；不执行业务请求。", Schema(Id("preview_id"), "preview_id"), Array.Empty<string>());
    }

    private async Task<object?> FeatureToolAsync(string name, JsonElement args, CancellationToken ct)
    {
        var action = name switch
        {
            "apipilot_get_overview" => await GetOverview(ct),
            "apipilot_list_suites" => Ok(await store.ReadAsync(s => new { s.Workspace.Suites, s.Workspace.SuiteRuns }, ct)),
            "apipilot_save_suite" => await SaveSuite(RequiredString(args, "suite_id"), new ApiPilotSuite { Name = RequiredString(args, "name"), PlanIds = args.GetProperty("plan_ids").Deserialize<List<string>>()! }, ct),
            "apipilot_validate_suite" => await ValidateSuite(RequiredString(args, "suite_id"), ct),
            "apipilot_start_execution" => await StartExecution(new ApiPilotExecutionRequest { Kind = RequiredString(args, "kind"), TargetId = RequiredString(args, "target_id") }, ct),
            "apipilot_get_execution" => await GetExecution(RequiredString(args, "execution_id"), ct),
            "apipilot_stop_execution" => await StopExecution(RequiredString(args, "execution_id"), ct),
            "apipilot_apply_scan" => await ApplyScan(RequiredString(args, "preview_id"), ct),
            "apipilot_review_plan" => await ReviewPlan(RequiredString(args, "plan_id"), ct),
            "apipilot_compare_runs" => await CompareRuns(RequiredString(args, "run_id"), RequiredString(args, "baseline_id"), ct),
            "apipilot_export_project" => await ExportProject(RequiredString(args, "project_id"), args.TryGetProperty("include_secrets", out var secrets) && secrets.ValueKind == JsonValueKind.True, ct),
            "apipilot_preview_import" => await PreviewBackup(new ApiPilotImportRequest { Mode = RequiredString(args, "mode"), Backup = args.GetProperty("backup").Deserialize<ApiPilotBackup>(JsonOptions)! }, ct),
            "apipilot_apply_import" => await ApplyBackup(RequiredString(args, "preview_id"), ct),
            _ => throw new ArgumentException("未知 MCP 工具：" + name)
        };
        return action switch
        {
            ObjectResult result when (result.StatusCode ?? 200) < 400 => result.Value,
            NoContentResult => new { completed = true },
            ObjectResult result => throw new InvalidOperationException(JsonSerializer.Serialize(result.Value, JsonOptions)),
            _ => throw new KeyNotFoundException("目标不存在。")
        };
    }
}
