using System.Text.Json;
using Microsoft.Extensions.Hosting;

namespace FarmPaperlessService.ApiVerify;

/// <summary>读取指定的本地 OpenAPI 文档，不启动业务服务。</summary>
public sealed class ApiVerifyOpenApiFileSource : IApiVerifyOpenApiSource
{
    private readonly string path;
    /// <summary>创建文件来源，允许配置自定义文档路径。</summary>
    public ApiVerifyOpenApiFileSource(IConfiguration configuration, IHostEnvironment? environment = null)
    {
        var configured = configuration["OpenApiPath"];
        if (configured is not null && string.IsNullOrWhiteSpace(configured))
            throw new ArgumentException("OpenApiPath不能为空。");
        // 未配置路径时读取构建输出旁的 openapi.json。显式相对路径则以宿主内容根目录为准，启动脚本会传入绝对路径。
        path = configured is null ? Path.Combine(AppContext.BaseDirectory, "openapi.json") :
            Path.GetFullPath(configured, environment?.ContentRootPath ?? Directory.GetCurrentDirectory());
    }
    /// <inheritdoc />
    public async Task<JsonDocument> LoadAsync(CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 64 }, cancellationToken);
    }
}
