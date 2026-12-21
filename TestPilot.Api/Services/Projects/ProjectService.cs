namespace TestPilot.Api.Services.Projects;

internal sealed class ProjectService(IProjectRepository store, TestPilotRuntimeSettings settings) : IProjectService
{
    public async Task<WorkspaceDto> GetWorkspaceAsync(CancellationToken ct, bool compact = false, string? projectId = null) =>
        WorkspaceDto.From(await store.ReadDashboardAsync(ct, compact, projectId));

    public Task<DirectoryDto> GetDirectoryAsync(DirectoryRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ProjectId) || request.Kind is not ("apis" or "plans" or "runs") ||
            request.Mode is not ("groups" or "page" or "ids" or "detail") || request.Offset < 0 ||
            request.Mode == "detail" && request.Kind != "apis" ||
            request.ApiId != null && request.Mode != "detail" ||
            request.Status is not (null or "passed" or "failed" or "cancelled") ||
            request.From >= request.Until || request.Kind != "plans" && request.GenerationId != null)
            throw new BusinessException(FailureKind.Invalid, "目录查询参数无效。");
        return store.ReadDirectoryAsync(request, ct);
    }

    public Task<List<TestPilotProjectSummary>> GetProjectsAsync(CancellationToken ct) =>
        store.ProjectSummariesAsync(ct);

    /// <summary>新建独立 API 项目，返回给发起请求的页面选择。</summary>
    public async Task<ProjectCreatedDto> CreateProjectAsync(TestPilotCreateProjectRequest request, CancellationToken cancellationToken)
    {
        var (name, sourcePath) = Validate(request);
        var project = await store.WriteAsync(state =>
        {
            // 已绑定的同一来源直接返回原项目，避免用目录和项目文件两种写法重复创建工作区。
            var existing = sourcePath is null ? null : TestPilotScans.FindTarget(state.Projects, sourcePath);
            if (existing is not null)
            {
                // 离开数据库会话前完成加载，避免在返回结果时访问已关闭的连接。
                _ = existing.Workspace;
                return existing;
            }
            var id = "project_" + Guid.NewGuid().ToString("N");
            var created = new TestPilotProject
            {
                Id = id,
                Name = name,
                SourcePath = sourcePath,
                Workspace = new TestPilotWorkspace
                {
                    ProjectId = id,
                    ApiCatalogInitialized = true,
                    Environments = new List<TestPilotEnvironment>
                    {
                        settings.CreateDefaultEnvironment()
                    }
                }
            };
            state.Projects.Add(created);
            return created;
        }, cancellationToken);
        return new(project.Id, project.Name, WorkspaceDto.From(project.Workspace.DashboardView()));
    }

    /// <summary>编辑项目名称和源码绑定，保留已有工作区数据。</summary>
    public async Task UpdateProjectAsync(string id, TestPilotCreateProjectRequest request, CancellationToken cancellationToken)
    {
        var (name, sourcePath) = Validate(request);
        await store.WriteAsync(state =>
        {
            var project = state.Projects.FirstOrDefault(p => p.Id == id);
            if (project is null) throw new BusinessException(FailureKind.Missing, "项目不存在。");
            // 旧客户端未发送 sourceMode 时，保留已有服务器源码绑定，避免升级后路径突然改成 client。
            if (request.Revision != RevisionHash.Project(project.Id, project.Name, project.SourcePath))
                throw new BusinessException(FailureKind.Conflict, "项目名称或源码绑定已变化，请刷新后核对。");
            if (request.SourceMode is null && !string.IsNullOrWhiteSpace(request.SourcePath) && !ProjectSource.IsClient(project.SourcePath))
                sourcePath = NormalizeProjectSourcePath(request.SourcePath);
            if (sourcePath is not null && state.Projects.Any(p => p.Id != id && TestPilotScans.SameSource(p.SourcePath, sourcePath)))
                throw new BusinessException(FailureKind.Conflict, "已有项目绑定此源码，请复用已有项目或先解除绑定。");
            project.Name = name;
            project.SourcePath = sourcePath;
            project.UpdatedAt = DateTimeOffset.UtcNow;
            return true;
        }, cancellationToken, projectId: id);
    }

    /// <summary>删除项目及其工作区；至少保留一个项目。</summary>
    public async Task DeleteProjectAsync(string id, CancellationToken cancellationToken)
    {
        await store.WriteAsync(state =>
        {
            var project = state.Projects.FirstOrDefault(p => p.Id == id);
            if (project is null) throw new BusinessException(FailureKind.Missing, "项目不存在。");
            // 启动登记与删除使用同一 Store 写锁，直到终态落盘前始终存在 running 记录。
            if (project.Workspace.Executions.Any(e => e.Status == "running")) throw new BusinessException(FailureKind.Conflict, "项目有运行、排队或等待保存的任务，请等待结束后再删除。");
            if (state.Projects.Count == 1) throw new BusinessException(FailureKind.Conflict, "至少需要保留一个项目，无法删除最后一个项目。");
            state.Projects.Remove(project);
            if (state.ActiveProjectId == id) state.ActiveProjectId = state.Projects[0].Id;
            return true;
        }, cancellationToken);
    }

    private static string? NormalizeProjectSourcePath(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return null;
        var requestedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath.Trim()));
        if (System.IO.File.Exists(requestedPath) && requestedPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            return requestedPath;
        var root = ResolveSourceRoot(requestedPath)
            ?? throw new ArgumentException($"无法从“{requestedPath}”定位源码项目。请提供 .csproj 文件、包含该文件的目录，或其下级目录。");
        return TestPilotScans.SourceKey(root);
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

    private static (string Name, string? SourcePath) Validate(TestPilotCreateProjectRequest request)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length is < 1 or > 100) throw new BusinessException(FailureKind.Invalid, "项目名称必须为 1 到 100 个字符。");
        try
        {
            if (request.SourceMode is not (null or "client" or "server")) throw new ArgumentException("源码位置须为 client 或 server。");
            if (string.IsNullOrWhiteSpace(request.SourcePath)) return (name, null);
            return (name, request.SourceMode == "server"
                ? NormalizeProjectSourcePath(request.SourcePath)
                : ProjectSource.Client(request.SourcePath));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        { throw new BusinessException(FailureKind.Invalid, exception.Message); }
    }
}
