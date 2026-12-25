using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    private static bool SensitiveRequestName(string name)
    {
        if (SensitiveNames.Contains(name) || SensitiveHeaders.Contains(name)) return true;
        var key = name.Replace("-", "").Replace("_", "").ToLowerInvariant();
        return key is "pwd" or "sig" or "sign" or "jwt" or "sessionid" or "apikeydata" ||
            key.EndsWith("token") || key.EndsWith("password") || key.EndsWith("passwd") ||
            key.EndsWith("secret") || key.EndsWith("signature") || key.EndsWith("apikey") ||
            key.EndsWith("authorization");
    }

    // 发送结束或失败后、释放请求前取最终头。正文复用构建时的值，不重读上传流。
    // 返回值只在执行器内部使用，RedactStep 完成后才允许发布进度或写入报告。
    private static void CaptureRequest(TestPilotStepResult result, HttpRequestMessage request,
        JsonObject path, JsonNode? body, TestPilotEnvironment environment, RequestSigning? signing,
        Dictionary<string, string> variables)
    {
        var headers = new JsonObject();
        var cookies = new JsonObject();
        var query = new JsonObject();
        var secrets = new HashSet<string>(StringComparer.Ordinal);
        void Remember(string? text)
        {
            if (!string.IsNullOrEmpty(text))
            {
                secrets.Add(text);
                var encoded = Uri.EscapeDataString(text);
                if (!string.Equals(encoded, text, StringComparison.Ordinal)) secrets.Add(encoded);
            }
        }
        foreach (var secret in Secrets(environment)) Remember(secret);
        void ReadHeaders(HttpHeaders source)
        {
            foreach (var (name, values) in source.NonValidated)
            {
                var value = values.ToString();
                if (name.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var part in value.Split(';', StringSplitOptions.TrimEntries))
                    {
                        var separator = part.IndexOf('=');
                        if (separator <= 0) continue;
                        cookies[part[..separator].Trim()] = "***";
                        Remember(part[(separator + 1)..]);
                    }
                }
                if (IsCredentialHeader(environment, name) || signing?.Generates(name) == true || SensitiveRequestName(name))
                {
                    headers[name] = "***";
                    Remember(value);
                }
                else headers[name] = value;
            }
        }

        ReadHeaders(request.Headers);
        if (request.Content != null) ReadHeaders(request.Content.Headers);
        foreach (var (key, value) in variables)
            if (SensitiveRequestName(key)) Remember(value);
        foreach (var (name, value) in path)
            if (SensitiveRequestName(name)) Remember(value?.ToString());
        foreach (var part in request.RequestUri!.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            var name = WebUtility.UrlDecode(pair[0]);
            var value = pair.Length == 2 ? WebUtility.UrlDecode(pair[1]) : "";
            if (SensitiveRequestName(name)) Remember(value);
            if (query[name] is JsonArray list) list.Add(value);
            else if (query[name] is { } first) query[name] = new JsonArray(first.DeepClone(), value);
            else query[name] = value;
        }
        result.RequestSecrets = secrets.ToArray();
        result.Request = new JsonObject
        {
            ["headers"] = headers, ["path"] = path, ["query"] = query, ["cookies"] = cookies, ["body"] = body
        };
    }
}
