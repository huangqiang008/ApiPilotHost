using System.Text.Json;

namespace TestPilot.Api.Services.ApiCatalog;

/// <summary>读取指定的本地 OpenAPI 文档，不启动业务服务。</summary>
public sealed class TestPilotOpenApiFileSource : ITestPilotOpenApiSource
{
    private readonly string path;
    /// <summary>创建文件来源，允许配置自定义文档路径。</summary>
    public TestPilotOpenApiFileSource(IConfiguration configuration, string? workspaceRoot = null)
    {
        var configured = configuration["OpenApiPath"];
        if (configured is not null && string.IsNullOrWhiteSpace(configured))
            throw new ArgumentException("OpenApiPath不能为空。");
        path = configured is null ? Path.Combine(AppContext.BaseDirectory, "docs", "api", "openapi.json") :
            Path.GetFullPath(configured, workspaceRoot ?? Directory.GetCurrentDirectory());
    }
    /// <inheritdoc />
    public async Task<JsonDocument> LoadAsync(CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 64 }, cancellationToken);
    }
}
