using System.Text.Json;

namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// 本地接口工作区，保存接口目录、环境、AI 执行计划和执行记录。
/// </summary>
public sealed class ApiVerifyWorkspace
{
    // 仅在工作区摘要返回环境版本，持久化状态保持 null。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? EnvironmentRevision { get; set; }

    internal ApiVerifyWorkspace PlanningView(string? planId = null)
    {
        var view = (ApiVerifyWorkspace)MemberwiseClone();
        view.Runs = new();
        view.Executions = new();
        view.SuiteRuns = new();
        view.LatestResults = new();
        if (planId is not null) view.Plans = Plans.Where(p => p.Id == planId).ToList();
        return view;
    }

    /// <summary>工作区格式版本。</summary>
    public int Version { get; set; } = 1;
    /// <summary>最近一次更新时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>已导入的接口。</summary>
    public List<ApiVerifyOperation> Apis { get; set; } = new List<ApiVerifyOperation>();
    /// <summary>请求环境。</summary>
    public List<ApiVerifyEnvironment> Environments { get; set; } = new List<ApiVerifyEnvironment>();
    /// <summary>AI 生成或手工编辑的执行计划。</summary>
    public List<ApiVerifyPlan> Plans { get; set; } = new List<ApiVerifyPlan>();
    /// <summary>智能体的计划生成记录，保留未自动覆盖的场景，不替代外部用例库。</summary>
    public List<ApiVerifyGeneration> Generations { get; set; } = new();
    /// <summary>最近的执行记录。</summary>
    public List<ApiVerifyRun> Runs { get; set; } = new List<ApiVerifyRun>();
    /// <summary>每条计划的最近执行摘要，完整报告按原有历史保留策略处理。</summary>
    public List<ApiVerifyLatestResult> LatestResults { get; set; } = new();
    /// <summary>旧版本保存的测试集。网页临时批次只复用执行流程，不写入此集合。</summary>
    public List<ApiVerifySuite> Suites { get; set; } = new();
    /// <summary>按批次保存的运行记录，各条目关联 Runs 中的单计划报告。</summary>
    public List<ApiVerifySuiteRun> SuiteRuns { get; set; } = new();
    /// <summary>最近一次确认应用的扫描差异。只生成预览时不更新。</summary>
    public ApiVerifyScanChanges? LastScan { get; set; }
    /// <summary>任务启动与结束时保存的记录。查询实时进度还需读取 ApiVerifyExecutions 中的活动任务。</summary>
    public List<ApiVerifyExecution> Executions { get; set; } = new();
    /// <summary>OpenAPI components.schemas 的快照，供 AI 理解请求和响应模型。</summary>
    public JsonElement Schemas { get; set; } = JsonSerializer.SerializeToElement(new { });
    /// <summary>接口目录已初始化或已由用户主动清空，启动时无需导入默认文档。</summary>
    public bool ApiCatalogInitialized { get; set; }
    /// <summary>工作区所属项目的标识，后台任务据此将结果写回启动时的项目。</summary>
    public string ProjectId { get; set; } = "local";
}

/// <summary>
/// 本机 API 项目及其独立工作区摘要。
/// </summary>
public sealed class ApiVerifyProject
{
    /// <summary>项目稳定标识。</summary>
    public string Id { get; set; } = "local";
    /// <summary>项目名称。</summary>
    public string Name { get; set; } = "本地项目";
    /// <summary>源码工作区目录或 .csproj 文件。</summary>
    public string? SourcePath { get; set; }
    /// <summary>项目工作区数据。</summary>
    public ApiVerifyWorkspace Workspace { get; set; } = new();
    /// <summary>项目创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>最近更新时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>项目列表中的轻量摘要。</summary>
public sealed class ApiVerifyProjectSummary
{
    /// <summary>项目标识。</summary>
    public string Id { get; set; } = "";
    /// <summary>项目名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>绑定的源码目录或项目文件。</summary>
    public string? SourcePath { get; set; }
    /// <summary>当前项目数据文件所在的目录。</summary>
    public string DataDirectory { get; set; } = "";
    /// <summary>接口数量。</summary>
    public int ApiCount { get; set; }
    /// <summary>计划数量。</summary>
    public int PlanCount { get; set; }
    /// <summary>环境数量。</summary>
    public int EnvironmentCount { get; set; }
    /// <summary>执行记录数量。</summary>
    public int RunCount { get; set; }
    /// <summary>是否为当前项目。</summary>
    public bool Active { get; set; }
}

/// <summary>新建或编辑项目请求。</summary>
public sealed class ApiVerifyCreateProjectRequest
{
    /// <summary>源码工作区目录或 .csproj 文件，可选；编辑时留空解除绑定。</summary>
    public string? SourcePath { get; set; }
    /// <summary>项目名称。</summary>
    public string Name { get; set; } = "";
}
