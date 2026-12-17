using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

public sealed partial class ApiVerifyController
{
    /// <summary>
    /// 获取接口、环境、计划和最近 50 条报告摘要。已保存附件仅返回元数据。
    /// </summary>
    [HttpGet("workspace")]
    public async Task<ActionResult<ApiVerifyWorkspace>> GetWorkspace(CancellationToken cancellationToken)
    {
        return Ok(await store.ReadDashboardAsync(cancellationToken));
    }

    /// <summary>列出本机项目及其接口数量。</summary>
    [HttpGet("projects")]
    public Task<List<ApiVerifyProjectSummary>> GetProjects(CancellationToken cancellationToken) =>
        store.ProjectSummariesAsync(cancellationToken);

    /// <summary>新建独立 API 项目并切换到该项目。</summary>
    [HttpPost("projects")]
    public async Task<IActionResult> CreateProject([FromBody] ApiVerifyCreateProjectRequest request, CancellationToken cancellationToken)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length is < 1 or > 100) return BadRequest(new { error = "项目名称必须为 1 到 100 个字符。" });
        string? sourcePath;
        try { sourcePath = NormalizeProjectSourcePath(request.SourcePath); }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        { return BadRequest(new { error = exception.Message }); }
        var project = await store.WriteAsync(state =>
        {
            // 已绑定的同一来源直接切换到原项目，避免用目录和项目文件两种写法重复创建工作区。
            var existing = sourcePath is null ? null : ApiVerifyScans.FindTarget(state.Projects, sourcePath);
            if (existing is not null) { state.ActiveProjectId = existing.Id; return existing; }
            var id = "project_" + Guid.NewGuid().ToString("N");
            var created = new ApiVerifyProject
            {
                Id = id,
                Name = name,
                SourcePath = sourcePath,
                Workspace = new ApiVerifyWorkspace
                {
                    ProjectId = id,
                    ApiCatalogInitialized = true,
                    Environments = new List<ApiVerifyEnvironment>
                    {
                        store.Settings.CreateDefaultEnvironment()
                    }
                }
            };
            state.Projects.Add(created);
            state.ActiveProjectId = id;
            return created;
        }, cancellationToken);
        return Ok(new { project.Id, project.Name, project.Workspace });
    }

    /// <summary>编辑项目名称和源码绑定，保留已有工作区数据。</summary>
    [HttpPut("projects/{id}")]
    public async Task<IActionResult> UpdateProject(string id, [FromBody] ApiVerifyCreateProjectRequest request, CancellationToken cancellationToken)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length is < 1 or > 100) return BadRequest(new { error = "项目名称必须为 1 到 100 个字符。" });
        string? sourcePath;
        try { sourcePath = NormalizeProjectSourcePath(request.SourcePath); }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        { return BadRequest(new { error = exception.Message }); }
        var updateStatus = await store.WriteAsync(state =>
        {
            var project = state.Projects.FirstOrDefault(p => p.Id == id);
            if (project is null) return 404;
            if (sourcePath is not null && state.Projects.Any(p => p.Id != id && ApiVerifyScans.SameSource(p.SourcePath, sourcePath)))
                return 409;
            project.Name = name;
            project.SourcePath = sourcePath;
            project.UpdatedAt = DateTimeOffset.UtcNow;
            return 204;
        }, cancellationToken, shouldCommit: status => status == 204, projectId: id);
        return updateStatus == 204 ? NoContent() : updateStatus == 409 ? Conflict(new { error = "已有项目绑定此源码，请复用已有项目或先解除绑定。" }) : NotFound();
    }

    /// <summary>删除项目及其工作区；至少保留一个项目。</summary>
    [HttpDelete("projects/{id}")]
    public async Task<IActionResult> DeleteProject(string id, CancellationToken cancellationToken)
    {
        var result = await store.WriteAsync(state =>
        {
            var project = state.Projects.FirstOrDefault(p => p.Id == id);
            if (project is null) return 404;
            // 启动登记与删除使用同一 Store 写锁，直到终态落盘前始终存在 running 记录。
            if (project.Workspace.Executions.Any(e => e.Status == "running")) return 423;
            if (state.Projects.Count == 1) return 409;
            state.Projects.Remove(project);
            if (state.ActiveProjectId == id) state.ActiveProjectId = state.Projects[0].Id;
            return 204;
        }, cancellationToken, shouldCommit: status => status == 204);
        return result switch
        {
            204 => NoContent(),
            423 => Conflict(new { error = "项目有运行、排队或等待保存的任务，请等待结束后再删除。" }),
            409 => Conflict(new { error = "至少需要保留一个项目，无法删除最后一个项目。" }),
            _ => NotFound()
        };
    }

    /// <summary>切换工作台共享的当前项目。使用显式项目 ID 或已冻结快照的后台任务仍指向原项目。</summary>
    [HttpPut("projects/{id}/activate")]
    public async Task<IActionResult> ActivateProject(string id, CancellationToken cancellationToken)
    {
        var exists = await store.WriteAsync(state =>
        {
            if (!state.Projects.Any(project => project.Id == id)) return false;
            state.ActiveProjectId = id;
            return true;
        }, cancellationToken, shouldCommit: changed => changed);
        return exists ? NoContent() : NotFound();
    }

    private static string? NormalizeProjectSourcePath(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return null;
        var requestedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath.Trim()));
        if (System.IO.File.Exists(requestedPath) && requestedPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            return requestedPath;
        var root = ResolveSourceRoot(requestedPath)
            ?? throw new ArgumentException($"无法从“{requestedPath}”定位源码项目。请提供 .csproj 文件、包含该文件的目录，或其下级目录。");
        return ApiVerifyScans.SourceKey(root);
    }

    private static string? ResolveSourceRoot(string requestedPath)
    {
        if (!Directory.Exists(requestedPath)) return null;
        for (var directory = new DirectoryInfo(requestedPath); directory is not null; directory = directory.Parent)
        {
            if (Directory.EnumerateFiles(directory.FullName, "*.csproj", SearchOption.AllDirectories)
                .Any(path => !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                             !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) return directory.FullName;
        }
        return null;
    }
}
