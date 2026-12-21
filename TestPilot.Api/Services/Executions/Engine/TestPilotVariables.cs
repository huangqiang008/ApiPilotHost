using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TestPilot.Api.Services.Executions.Engine;

public sealed partial class TestPilotRunner
{
    // 只展开显式字符串参数中的运行标识，不递归解释用户输入、文件或响应中的模板。
    private static JsonNode ParameterValue(TestPilotPlanParameter parameter, string runKey) =>
        parameter.Type == "string" && parameter.Value is JsonValue scalar && scalar.TryGetValue<string>(out var text)
            ? JsonValue.Create(text.Replace("{{runKey}}", runKey, StringComparison.Ordinal))!
            : parameter.Value!;

    private static Dictionary<string, string> PlanVariables(TestPilotEnvironment environment, Dictionary<string, JsonNode> values)
    {
        var variables = new Dictionary<string, string>(environment.Variables, StringComparer.OrdinalIgnoreCase);
        foreach (var p in values) variables[p.Key] = GetScalarText(p.Value);
        return variables;
    }

    /// <summary>预检时只展开已填写的参数，其余引用保留占位符。</summary>
    /// <remarks>响应提取变量要到运行时才有值。预检先核对声明顺序，不对尚未解析的值做最终类型判断。</remarks>
    private static JsonNode ResolveParameters(JsonNode input, TestPilotPlan plan)
    {
        var placeholders = FindVariables(input).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(n => n, n => "{{" + n + "}}", StringComparer.OrdinalIgnoreCase);
        var values = plan.Parameters.Where(p => p.Value is not null).ToDictionary(p => p.Name, p => ParameterValue(p, "000000000000"), StringComparer.OrdinalIgnoreCase);
        foreach (var p in values) placeholders[p.Key] = GetScalarText(p.Value);
        return RenderNode(input, placeholders, values)!;
    }

    /// <summary>字符串取原文，其他非空值使用 JSON 表示，避免给路径和表单中的字符串多加一层引号。</summary>
    private static string GetScalarText(JsonNode? value)
    {
        if (value is null) return "";
        if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text)) return text;
        return value.ToJsonString();
    }

    // 路径合法性与查找结果分开。找到 JSON null 时返回 true，缺字段或下标越界返回 false。
    private static bool ValidPath(string? path) => path == "$" || path?.StartsWith("$.", StringComparison.Ordinal) == true &&
        path[2..].Split('.').All(part => JsonPathSegment().Match(part) is { Success: true } match &&
            (!match.Groups["index"].Success || int.TryParse(match.Groups["index"].Value, out _)));

    private static bool TryReadJsonPath(JsonNode? root, string path, out JsonNode? value, Dictionary<string, JsonNode>? values, bool strictFilter = false)
    {
        value = root;
        if (path == "$") return true;
        if (!path.StartsWith("$.", StringComparison.Ordinal)) return false;
        foreach (var segment in path[2..].Split('.'))
        {
            var match = JsonPathSegment().Match(segment);
            if (!match.Success || value is not JsonObject obj || !obj.TryGetPropertyValue(match.Groups["name"].Value, out value)) return false;
            // 按字段精确过滤。变量值不能改变路径结构，空结果与字段缺失保持不同语义。
            if (match.Groups["field"].Success)
            {
                if (value is not JsonArray items || values is null ||
                    !values.TryGetValue(match.Groups["variable"].Value, out var target)) return false;
                var field = match.Groups["field"].Value;
                // 自动准备不能把缺少筛选字段的响应当成零匹配，否则会误触发创建。
                if (strictFilter && items.Any(i => i is not JsonObject entry || !entry.ContainsKey(field))) return false;
                var matches = items.OfType<JsonObject>().Where(item =>
                    item.TryGetPropertyValue(field, out var actual) && TestPilotJson.DeepEquals(actual, target));
                if (match.Groups["index"].Success)
                {
                    if (!int.TryParse(match.Groups["index"].Value, out var position)) return false;
                    value = matches.ElementAtOrDefault(position);
                    if (value is null) return false;
                    continue;
                }
                value = new JsonArray(matches.Select(item => item.DeepClone()).ToArray());
            }
            if (match.Groups["index"].Success)
            {
                if (value is not JsonArray array || !int.TryParse(match.Groups["index"].Value, out var index) || index >= array.Count) return false;
                value = array[index];
            }
        }
        return true;
    }

    /// <summary>递归枚举字符串值中的占位符，保留重复引用。对象键不参与解析，遍历范围应与 RenderNode 对齐。</summary>
    private static IEnumerable<string> FindVariables(JsonNode? node)
    {
        if (node is JsonValue scalar && scalar.TryGetValue<string>(out var text))
        {
            foreach (Match match in VariablePattern().Matches(text)) yield return match.Groups["name"].Value;
        }
        else if (node is JsonObject obj)
        {
            foreach (var property in obj)
                foreach (var name in FindVariables(property.Value)) yield return name;
        }
        else if (node is JsonArray array)
        {
            foreach (var item in array)
                foreach (var name in FindVariables(item)) yield return name;
        }
    }

    private static string Render(string text, Dictionary<string, string> variables) =>
        VariablePattern().Replace(text, match => variables.TryGetValue(match.Groups["name"].Value, out var value)
            ? value
            : throw new InvalidOperationException($"变量 {match.Groups["name"].Value} 尚未定义。"));

    /// <summary>构建新的 JSON 树并替换模板。复用参数值时需克隆节点，避免同一节点被挂到多个父对象上。</summary>
    private static JsonNode? RenderNode(JsonNode? node, Dictionary<string, string> variables, Dictionary<string, JsonNode>? parameterValues = null)
    {
        if (node is null) return null;
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            var match = VariablePattern().Match(text);
            // 计划参数或提取变量单独占据整个值时，保留原始 JSON 类型。嵌入文本时按字符串替换。
            if (match.Success && match.Length == text.Length && parameterValues?.TryGetValue(match.Groups["name"].Value, out var parameter) == true) return parameter.DeepClone();
            return JsonValue.Create(Render(text, variables))!;
        }
        if (node is JsonObject obj)
        {
            var result = new JsonObject();
            foreach (var pair in obj) result[pair.Key] = pair.Value is null ? null : RenderNode(pair.Value, variables, parameterValues);
            return result;
        }
        if (node is JsonArray array)
        {
            var result = new JsonArray();
            foreach (var item in array) result.Add(item is null ? null : RenderNode(item, variables, parameterValues));
            return result;
        }
        return node.DeepClone();
    }

    private static readonly Regex VarRegex = new(@"\{\{(?<name>[A-Za-z_][A-Za-z0-9_.-]*)\}\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex JsonRegex = new(@"^(?<name>[A-Za-z_][A-Za-z0-9_-]*)(?:\[\?(?<field>[A-Za-z_][A-Za-z0-9_-]*)=\{\{(?<variable>[A-Za-z_][A-Za-z0-9_]*)\}\}\])?(?:\[(?<index>\d+)\])?\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static Regex VariablePattern() => VarRegex;
    private static Regex JsonPathSegment() => JsonRegex;
}
