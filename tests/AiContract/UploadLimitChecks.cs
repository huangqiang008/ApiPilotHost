using System.Text.Json.Nodes;
using FarmPaperlessService.ApiVerify;

internal static class UploadLimitChecks
{
    internal static void Run()
    {
        JsonObject FileValue(int bytes) => new() {
            ["fileName"] = "limit.bin", ["contentType"] = "application/octet-stream", ["base64"] = Convert.ToBase64String(new byte[bytes])
        };
        // max和max+1的Base64可能同长，必须校验实际解码大小。
        ApiVerifyRunner.ValidateFileValues(FileValue(ApiVerifyUploadLimits.MaxFileBytes));
        try { ApiVerifyRunner.ValidateFileValues(FileValue(ApiVerifyUploadLimits.MaxFileBytes + 1)); throw new Exception("超过50MB的文件被接受"); }
        catch (ArgumentException e) when (e.Message.Contains("50MB")) { }
        try { ApiVerifyRunner.ValidateFileValues(new JsonObject { ["fileName"] = "bad.bin", ["base64"] = "not base64!" }); throw new Exception("无效Base64被接受"); }
        catch (FormatException) { }
        Console.WriteLine("PASS: exactly 50,000,000 bytes accepted; 50,000,001 rejected by decoded size; malformed Base64 rejected.");
    }
}
