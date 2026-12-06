using System.Text.Json;

namespace FarmPaperlessService.ApiPilot;

/// <summary>读取指定的本地 OpenAPI 文档，不启动业务服务。</summary>
public sealed class ApiPilotOpenApiFileSource : IApiPilotOpenApiSource
{
    private readonly string path;
    /// <summary>创建文件来源，允许配置自定义文档路径。</summary>
    public ApiPilotOpenApiFileSource(IConfiguration configuration) => path =
        Path.GetFullPath(configuration["OpenApiPath"] ?? Path.Combine(AppContext.BaseDirectory, "openapi.json"));
    /// <inheritdoc />
    public async Task<JsonDocument> LoadAsync(CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 64 }, cancellationToken);
    }
}
