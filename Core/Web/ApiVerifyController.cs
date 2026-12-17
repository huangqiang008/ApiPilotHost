using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;

namespace FarmPaperlessService.ApiVerify;

/// <summary>
/// 提供工作台 HTTP 接口和本机 MCP 服务。来自局域网的工作台 API 请求需通过登录校验。
/// </summary>
[ApiController]
[Route("api/apiverify")]
[ApiVerifyLocalOnly]
public sealed partial class ApiVerifyController : ControllerBase
{
    private const int MaxJsonDocumentBytes = 2_000_000;
    // 当前控制器按文件拆分。MCP 分派见 ApiVerifyMcpDispatcher，输入准备见 ApiVerifyPreparation，后台任务入口见 ApiVerifyExecutionController。
    private readonly ApiVerifyStore store;
    private readonly ApiVerifyDescriptionService descriptions;
    private readonly ILogger<ApiVerifyController> logger;

    /// <summary>
    /// 构建 API 工作台控制器。
    /// </summary>
    public ApiVerifyController(
        ApiVerifyStore store,
        ApiVerifyDescriptionService descriptions,
        ILogger<ApiVerifyController> logger)
    {
        this.store = store;
        this.descriptions = descriptions;
        this.logger = logger;
    }

    private static readonly Regex SafeId = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 48
    };

    private static bool SafeIdPattern(string value) => SafeId.IsMatch(value);
}
