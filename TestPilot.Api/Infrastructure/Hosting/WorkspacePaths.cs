namespace TestPilot.Api.Infrastructure.Hosting;

internal static class WorkspacePaths
{
    /// <summary>源码加载同级 Vue 构建产物，部署目录加载 wwwroot。静态文件不能与数据或密钥目录重叠。</summary>
    internal static void ConfigureWebRoot(WebApplicationBuilder builder, string workspaceRoot, TestPilotRuntimeSettings settings)
    {
        var contentRoot = builder.Environment.ContentRootPath;
        var publicRoot = builder.Environment.WebRootPath ?? Path.Combine(contentRoot, "wwwroot");
        if (builder.Configuration[WebHostDefaults.WebRootKey] is null && workspaceRoot != contentRoot)
        {
            publicRoot = Path.Combine(workspaceRoot, "TestPilot.Web", "dist");
            builder.Environment.WebRootPath = publicRoot;
            if (Directory.Exists(publicRoot))
                builder.Environment.WebRootFileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(publicRoot);
        }
        static bool ContainsPath(string parent, string child)
        {
            var relative = Path.GetRelativePath(parent, child);
            return !Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        var keysRoot = Path.Combine(settings.DataRoot, "keys");
        if (ContainsPath(publicRoot, settings.ProjectDataRoot) || ContainsPath(settings.ProjectDataRoot, publicRoot)
            || ContainsPath(publicRoot, keysRoot) || ContainsPath(keysRoot, publicRoot))
            throw new InvalidOperationException("工作台数据目录和网页静态资源目录不可重叠。");
    }
}
