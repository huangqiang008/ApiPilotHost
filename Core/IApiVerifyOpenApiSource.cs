using System.Text.Json;

namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// 从程序当前 API 模型或外部 OpenAPI 文件提供文档快照。
/// </summary>
public interface IApiVerifyOpenApiSource
{
    /// <summary>
    /// 获取有效期由调用方管理的 OpenAPI 文档快照。
    /// </summary>
    Task<JsonDocument> LoadAsync(CancellationToken cancellationToken);
}

