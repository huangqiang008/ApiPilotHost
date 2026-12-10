namespace FarmPaperlessService.ApiVerify;

internal static class ApiVerifyUploadLimits
{
    // 单文件50MB；Base64约膨胀1/3，执行准备请求留出JSON编码和其他参数空间。
    internal const int MaxFileBytes = 50_000_000;
    internal const int MaxBase64Characters = ((MaxFileBytes + 2) / 3) * 4;
    internal const int MaxPreparationBytes = 100_000_000;
}
