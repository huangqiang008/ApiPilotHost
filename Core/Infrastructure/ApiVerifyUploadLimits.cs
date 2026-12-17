namespace FarmPaperlessService.ApiVerify;

internal static class ApiVerifyUploadLimits
{
    // 单文件50MB；Base64约膨胀1/3，执行准备请求留出JSON编码和其他参数空间。
    internal const int MaxFileBytes = 50_000_000;
    // 每 3 个原始字节编码为 4 个字符，最后不足 3 字节的分组也占 4 个字符。
    internal const int MaxBase64Characters = ((MaxFileBytes + 2) / 3) * 4;
    // 单条和集中准备的整个 JSON 请求共用此上限。网页通过准备接口获取该值并按 UTF-8 字节数检查。
    internal const int MaxPreparationBytes = 100_000_000;
}
