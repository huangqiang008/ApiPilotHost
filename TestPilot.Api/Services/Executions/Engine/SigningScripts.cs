using Acornima;
using Acornima.Ast;
using Jint;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TestPilot.Api.Services.Executions.Engine;

internal static class SigningScripts
{
    internal static readonly SigningScript Legacy = new(
        """
        return {
          timeStampData: timestamp,
          apiKeyData: md5(secret + timestamp).slice(8, 24)
        }
        """, ["timeStampData", "apiKeyData"], "/YunKu/OpenApi/Common/Health");

    private static BusinessException Invalid(string message) => new(FailureKind.Invalid, message);

    internal static RequestSigning? Configure(RequestSigningInput? input, TestPilotEnvironment? previous, TestPilotEnvironment target)
    {
        var old = previous?.Signing;
        if (input is { Enabled: null }) throw Invalid("请明确选择是否启用动态签名。");
        if (input is { Enabled: false } || input == null && old == null) return null;
        var prefix = Path(input == null ? old!.PathPrefix : input.PathPrefix);
        // 老客户端保存其他配置时保留现有脚本，不能静默切回云库模板。
        var script = input?.Script == null ? old?.Script :
            new SigningScript(input.Script, ReadNames(input.Script),
                string.IsNullOrWhiteSpace(input.ExcludedSuffix) ? "" : Path(input.ExcludedSuffix));
        var secret = input?.Secret ?? "";
        if (input?.ClearSecret == true) secret = "";
        else if (secret.Length == 0 && old?.Secret.Length > 0)
        {
            if (previous!.BaseUrl != target.BaseUrl) throw Invalid("服务地址已变化，请重新填写或清除签名密钥。");
            secret = old.Secret;
        }
        if (secret.Length > 8000 || secret.Any(char.IsControl) ||
            (script == null || script.Source.Trim() == Legacy.Source) && string.IsNullOrWhiteSpace(secret))
            throw Invalid("请检查签名密钥，云库模板必须配置密钥，最多 8000 个字符。");
        var signing = new RequestSigning(prefix, secret, script);
        if (target.Headers.Keys.Any(signing.Generates) || target.RoleCredentials.Any(c => signing.Generates(c.HeaderName)))
            throw Invalid("动态签名与公共请求头或角色认证头同名，请移除重复配置。");
        return signing;
    }

    private static string Path(string? value)
    {
        var path = value?.Trim();
        if (string.IsNullOrEmpty(path) || path.Length > 1024 || !path.StartsWith('/') ||
            path.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) || path.IndexOfAny(['?', '#', '\\', '*', '{', '}']) >= 0 ||
            path.Contains("//") || path.Split('/').Any(segment => Uri.UnescapeDataString(segment) is "." or ".."))
            throw Invalid("签名路径须以 / 开头，不含域名、通配符、查询参数或片段。");
        return path == "/" ? path : path.TrimEnd('/');
    }

    internal static bool Applies(RequestSigning? signing, string path, string? role)
    {
        if (signing == null || TestPilotRoleCredentials.IsAnonymous(role)) return false;
        if (!path.StartsWith('/')) path = "/" + path;
        path = EscapeUnicode(path).TrimEnd('/');
        var prefix = EscapeUnicode(signing.PathPrefix);
        var excluded = EscapeUnicode(signing.Rule.ExcludedSuffix);
        return (excluded.Length == 0 || !path.EndsWith(excluded, StringComparison.OrdinalIgnoreCase)) &&
            (prefix == "/" || path.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
             path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase));
    }

    private static string EscapeUnicode(string path) => System.Text.Ascii.IsValid(path) ? path :
        System.Text.RegularExpressions.Regex.Replace(path, @"[^\x00-\x7F]+", match => Uri.EscapeDataString(match.Value));

    private static string Wrap(string source) => "function sign() {\n\"use strict\";\n" + source + "\n}";

    // 只解析返回对象，不在保存或计划预检阶段运行用户脚本，也不要求用户再维护字段清单。
    internal static string[] ReadNames(string source)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Length > 16000) throw Invalid("请填写签名脚本，最多 16000 个字符。");
        try
        {
            var body = new Parser().ParseScript(Wrap(source)).Body;
            if (body.Count != 1 || body[0] is not FunctionDeclaration fn ||
                fn.Body.Body.LastOrDefault(s => s is not EmptyStatement) is not ReturnStatement { Argument: ObjectExpression result })
                throw Invalid("签名脚本最后请直接返回请求头对象，例如 return { 'X-Time': timestamp }。");
            var names = new List<string>();
            foreach (var node in result.Properties)
            {
                var name = node is Property { Computed: false } property ? property.Key switch
                {
                    Identifier id => id.Name,
                    StringLiteral literal => literal.Value,
                    _ => null
                } : null;
                if (string.IsNullOrEmpty(name) || name.Length > 128 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && !"!#$%&'*+-.^_\u0060|~".Contains(c)) ||
                    name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) ||
                    name.ToLowerInvariant() is "host" or "connection" or "transfer-encoding" or "proxy-authorization" or
                        "proxy-connection" or "upgrade" or "te" or "trailer" or "keep-alive" or "expect" or "__proto__")
                    throw Invalid("请使用合法的请求头名称，不能使用计算属性、展开语法或传输控制头。");
                if (names.Contains(name, StringComparer.OrdinalIgnoreCase)) throw Invalid("签名脚本返回了重复的请求头名称。");
                names.Add(name);
            }
            if (names.Count is < 1 or > 32) throw Invalid("请返回 1 至 32 个动态请求头。");
            return names.ToArray();
        }
        catch (BusinessException) { throw; }
        catch (SyntaxErrorException ex) { throw Invalid($"签名脚本第 {Math.Max(1, ex.LineNumber - 2)} 行附近有语法错误。"); }
        catch (Exception) { throw Invalid("无法解析签名脚本，请检查 JavaScript 语法。"); }
    }

    // 每次发送使用独立解释器。只注入字符串、数字、JSON 副本和限定的计算函数。
    internal static async Task<Dictionary<string, string>> GenerateAsync(RequestSigning signing, HttpRequestMessage message,
        Dictionary<string, string> variables, CancellationToken ct)
    {
        try
        {
            var uri = message.RequestUri!;
            var media = message.Content?.Headers.ContentType?.MediaType;
            var body = "";
            if (message.Content != null && media is not ("multipart/form-data" or "application/octet-stream"))
            {
                if (message.Content.Headers.ContentLength > 2_000_000) throw Invalid("签名脚本支持的文本正文上限为 2 MB。");
                body = await message.Content.ReadAsStringAsync(ct);
            }
            var request = new
            {
                method = message.Method.Method, url = uri.AbsoluteUri, path = uri.AbsolutePath, query = uri.Query.TrimStart('?'),
                body, contentType = media ?? "",
                headers = message.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(", ", h.Value))
            };
            using var js = new Jint.Engine(options =>
            {
                options.Strict().DisableStringCompilation().LimitRecursion(48).MaxStatements(20000)
                    .LimitMemory(32_000_000).TimeoutInterval(TimeSpan.FromMilliseconds(500)).CancellationToken(ct);
                options.Constraints.MaxArraySize = 100000;
                options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(50);
                options.Interop.Enabled = false;
            });
            js.SetValue("contextJson", JsonSerializer.Serialize(new { request, env = variables }))
                .SetValue("timestamp", DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                .SetValue("nonce", Guid.NewGuid().ToString("N"))
                .SetValue("secret", signing.Secret)
                .SetValue("md5", (string input) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(input))))
                .SetValue("sha256", (string input) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input))))
                .SetValue("hmacSha256", (string key, string input) => string.IsNullOrEmpty(key)
                    ? throw Invalid("使用 hmacSha256 时请提供非空密钥。")
                    : Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(input))))
                .SetValue("base64", (string input) => Convert.ToBase64String(Encoding.UTF8.GetBytes(input)));
            var output = js.Evaluate("const { request, env } = JSON.parse(contextJson);\n" + Wrap(signing.Rule.Source) +
                "\nJSON.stringify(sign())");
            if (!output.IsString() || output.AsString().Length > 64000) throw Invalid("签名脚本须返回请求头对象，总长度至多 64000 个字符。");
            using var json = JsonDocument.Parse(output.AsString());
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (json.RootElement.ValueKind != JsonValueKind.Object) throw Invalid("签名脚本须返回请求头对象。");
            foreach (var entry in json.RootElement.EnumerateObject())
            {
                if (!signing.Generates(entry.Name) || result.ContainsKey(entry.Name))
                    throw Invalid("签名脚本的输出字段与声明不一致。");
                var value = entry.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number ? entry.Value.ToString() : null;
                if (string.IsNullOrWhiteSpace(value) || value.Length > 8000 || value.Any(c => c < ' ' || c > '~'))
                    throw Invalid($"动态请求头 {entry.Name} 须返回非空数字或可打印 ASCII 文本，最多 8000 个字符。");
                result.Add(entry.Name, value);
            }
            if (result.Count != signing.Rule.HeaderNames.Length) throw Invalid("签名脚本未生成全部请求头，请检查返回值。");
            return result;
        }
        catch (BusinessException) { throw; }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        // 脚本异常可能包含密钥、登录参数和请求正文，不允许返回原始错误。
        catch (Exception) { throw Invalid("签名脚本运行失败或超出资源限制，请检查变量、计算和返回值。"); }
    }
}
