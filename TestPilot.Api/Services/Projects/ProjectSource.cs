namespace TestPilot.Api.Services.Projects;

// 旧绑定均为服务器绝对路径。标记只留在存储和版本中，不把客户端路径交给服务器文件系统。
internal static class ProjectSource
{
    private const string Prefix = "client:";
    internal static bool IsClient(string? binding) => binding?.StartsWith(Prefix, StringComparison.Ordinal) == true;
    internal static string? PathOf(string? binding) => IsClient(binding) ? binding![Prefix.Length..] : binding;
    internal static string Mode(string? binding) => binding is null || IsClient(binding) ? "client" : "server";

    internal static string Client(string path)
    {
        path = path.Trim();
        if (path.Length == 0 || path.Length > 1024 - Prefix.Length || path.Any(char.IsControl) ||
            !(path.StartsWith('/') || path.StartsWith(@"\\") ||
              path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/'))
            throw new ArgumentException("请填写本地智能体可访问的绝对路径，例如 E:\\Work\\OrderApi 或 /work/OrderApi。");
        return Prefix + path;
    }

    internal static bool SameClient(string left, string right)
    {
        var a = PathOf(left)!;
        var b = PathOf(right)!;
        if (a.StartsWith('/') || b.StartsWith('/'))
            return a.TrimEnd('/') == b.TrimEnd('/');
        return string.Equals(a.Replace('\\', '/').TrimEnd('/'), b.Replace('\\', '/').TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }

    internal static string ProjectName(string binding)
    {
        var name = PathOf(binding)!.Replace('\\', '/').TrimEnd('/').Split('/').Last();
        if (name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) name = name[..^7];
        if (name.Length is < 1 or > 100) throw new ArgumentException("请先在设置中新建项目并填写名称。");
        return name;
    }
}
