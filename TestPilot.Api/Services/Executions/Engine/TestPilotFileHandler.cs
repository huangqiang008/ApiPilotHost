using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    /// <summary>递归验证上传对象的文件名、内容和媒体类型。遇到 base64 字段时把整个对象当作单个文件。</summary>
    /// <remarks>先检查编码长度，再检查解码字节数。相同长度的 Base64 文本可能因尾部填充不同而还原出不同大小的文件。</remarks>
    internal static void ValidateFileValues(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            if (obj.ContainsKey("base64"))
            {
                _ = DecodeFile(obj);
            }
            else foreach (var property in obj) ValidateFileValues(property.Value);
        }
        if (node is JsonArray array) foreach (var item in array) ValidateFileValues(item);
    }

    private static byte[] DecodeFile(JsonObject obj)
    {
        var name = obj["fileName"]?.GetValue<string>();
        var base64 = obj["base64"]?.GetValue<string>();
        byte[] bytes;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(Path.GetFileName(name)) || name.Length > 200 || name.IndexOfAny(new[] { '\r', '\n', '"' }) >= 0 ||
            base64 is null || base64.Length > TestPilotUploadLimits.MaxBase64Characters || (bytes = Convert.FromBase64String(base64)).Length > TestPilotUploadLimits.MaxFileBytes)
            throw new ArgumentException("上传文件需有效文件名和 base64 内容，单文件最多50MB（50,000,000字节）。");
        if (!System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(obj["contentType"]?.ToString() ?? "application/octet-stream", out _))
            throw new ArgumentException("文件 MIME 类型无效。");
        return bytes;
    }

    /// <summary>沿本地引用和 allOf 检查表单结构。非法输入负例允许缺必填字段，仍要求表单主体为对象。</summary>
    private static void ValidateMultipartBody(JsonNode body, JsonElement schema, JsonElement schemas, bool allowInvalid, int depth = 0)
    {
        if (depth > 40) throw new ArgumentException("multipart schema嵌套超过限制。");
        if (body is JsonValue template && template.TryGetValue<string>(out var text) && VarRegex.IsMatch(text)) return;
        if (schema.ValueKind != JsonValueKind.Object) return;
        if (schema.TryGetProperty("$ref", out var reference))
        {
            const string prefix = "#/components/schemas/";
            var path = reference.GetString() ?? "";
            if (!path.StartsWith(prefix) || schemas.ValueKind != JsonValueKind.Object ||
                !schemas.TryGetProperty(path[prefix.Length..].Replace("~1", "/").Replace("~0", "~"), out var target))
                throw new ArgumentException("无法解析multipart schema引用：" + path);
            ValidateMultipartBody(body, target, schemas, allowInvalid, depth + 1); return;
        }
        if (schema.TryGetProperty("allOf", out var all))
            foreach (var part in all.EnumerateArray()) ValidateMultipartBody(body, part, schemas, allowInvalid, depth + 1);
        if (body is not JsonObject fields) throw new ArgumentException("multipart/form-data请求体必须是对象。");
        if (!allowInvalid && schema.TryGetProperty("required", out var required))
            foreach (var name in required.EnumerateArray().Select(p => p.GetString()!))
                if (fields[name] is null) throw new ArgumentException("缺少multipart必填字段：" + name);
        if (!schema.TryGetProperty("properties", out var properties)) return;
        foreach (var property in properties.EnumerateObject())
        {
            if (fields[property.Name] is not { } value) continue;
            if (value is JsonValue placeholder && placeholder.TryGetValue<string>(out var expression) && VarRegex.IsMatch(expression)) continue;
            if (property.Value.TryGetProperty("format", out var format) && format.GetString() == "binary" && !allowInvalid &&
                (value is not JsonObject file || file["fileName"] is null || file["base64"] is null))
                throw new ArgumentException("文件字段 " + property.Name + " 需要选择文件（fileName/base64），不能填写本机路径或普通字符串。");
        }
    }

    /// <summary>把带 base64 的对象转换成文件部分，其他非空字段转换成 UTF-8 文本。文件名仅用于表单元数据。</summary>
    private static MultipartFormDataContent CreateMultipart(JsonNode body, JsonObject? snapshot = null)
    {
        if (body is not JsonObject fields) throw new InvalidOperationException("multipart/form-data 请求体必须是 JSON 对象。");
        var form = new MultipartFormDataContent();
        foreach (var field in fields)
        {
            if (field.Value is null) continue;
            if (field.Value is JsonObject file && file.ContainsKey("base64"))
            {
                var content = new ByteArrayContent(DecodeFile(file));
                content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(file["contentType"]?.GetValue<string>() ?? "application/octet-stream");
                var name = Path.GetFileName(file["fileName"]!.GetValue<string>());
                form.Add(content, field.Key, name);
                if (snapshot != null) snapshot[field.Key] = new JsonObject
                {
                    ["fileName"] = name, ["sizeBytes"] = content.Headers.ContentLength,
                    ["contentType"] = content.Headers.ContentType.ToString()
                };
            }
            else
            {
                var text = GetScalarText(field.Value);
                form.Add(new StringContent(text, Encoding.UTF8), field.Key);
                if (snapshot != null) snapshot[field.Key] = text;
            }
        }
        return form;
    }
}
