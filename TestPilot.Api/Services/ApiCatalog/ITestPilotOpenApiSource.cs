using System.Text.Json;

namespace TestPilot.Api.Services.ApiCatalog;

/// <summary>
/// 从程序当前 API 模型或外部 OpenAPI 文件提供文档快照。
/// </summary>
public interface ITestPilotOpenApiSource
{
    /// <summary>
    /// 获取有效期由调用方管理的 OpenAPI 文档快照。
    /// </summary>
    /// <remarks>调用方负责释放文档。若要跨请求保存预览，请在释放前克隆所需的 JsonElement。</remarks>
    Task<JsonDocument> LoadAsync(CancellationToken cancellationToken);
}
