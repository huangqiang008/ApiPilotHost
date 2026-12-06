using System.Text.Json;

namespace FarmPaperlessService.ApiPilot;

/// <summary>
/// 从程序当前 API 模型或外部 OpenAPI 文件提供文档快照。
/// </summary>
public interface IApiPilotOpenApiSource
{
    /// <summary>
    /// 获取有效期由调用方管理的 OpenAPI 文档快照。
    /// </summary>
    Task<JsonDocument> LoadAsync(CancellationToken cancellationToken);
}

