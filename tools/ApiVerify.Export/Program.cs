using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.OpenApi.Models;
using Microsoft.OpenApi.Writers;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Swashbuckle.AspNetCore.Swagger;
using Swashbuckle.AspNetCore.SwaggerGen;

// 只加载控制器元数据和 XML 注释。永不调用业务程序入口、控制器或数据库。
var root = Path.GetFullPath(args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var output = Path.GetFullPath(args.FirstOrDefault() ?? Path.Combine(root, "docs/api/openapi.json"));
var targetProject = args.Length > 2 ? Path.GetFullPath(args[2]) : null;
var assemblyPath = targetProject is null ? null : FindAssembly(targetProject);
if (assemblyPath is not null)
{
    var binRoot = Path.Combine(Path.GetDirectoryName(targetProject!)!, "bin");
    AssemblyLoadContext.Default.Resolving += (_, name) =>
        Directory.Exists(binRoot)
            ? Directory.EnumerateFiles(binRoot, name.Name + ".dll", SearchOption.AllDirectories)
                .Where(path => !path.Contains(Path.DirectorySeparatorChar + "runtimes" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                .Select(path => TryLoad(path))
                .FirstOrDefault(assembly => assembly is not null)
            : null;
}
var assembly = assemblyPath is null
    ? Assembly.Load("FarmPaperlessSercvice")
    : AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
var builder = WebApplication.CreateBuilder();
builder.Services.AddControllers().AddApplicationPart(assembly);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "API 文档", Version = "v1" });
    var xml = Path.ChangeExtension(assembly.Location, ".xml");
    if (File.Exists(xml)) options.IncludeXmlComments(xml);
});
await using var app = builder.Build();
var document = app.Services.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");
using var text = new StringWriter();
document.SerializeAsV3(new OpenApiJsonWriter(text));
var json = JsonNode.Parse(text.ToString())!.AsObject();
if (targetProject is not null)
{
    var inference = new ResponseDataInference(targetProject, Path.GetDirectoryName(assembly.Location)!, type =>
    {
        var repository = new SchemaRepository();
        var schema = app.Services.GetRequiredService<ISchemaGenerator>().GenerateSchema(type, repository);
        var schemas = (JsonObject)(json["components"]!["schemas"] ??= new JsonObject());
        foreach (var item in repository.Schemas)
        {
            using var writer = new StringWriter();
            item.Value.SerializeAsV3(new OpenApiJsonWriter(writer));
            schemas[item.Key] ??= JsonNode.Parse(writer.ToString());
        }
        using var schemaWriter = new StringWriter();
        schema.SerializeAsV3(new OpenApiJsonWriter(schemaWriter));
        return JsonNode.Parse(schemaWriter.ToString())!.AsObject();
    });
    var expanded = inference.Apply(json, app.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items.SelectMany(g => g.Items));
    Console.WriteLine($"已按代码展开 {expanded} 个接口的返回 data，并从源码注释或赋值生成 {inference.DescriptionCount} 项说明。");
    ApplyDirectoryGroups(json, Path.GetDirectoryName(targetProject)!);
}
// 保留手工核验过的表单、响应和认证说明，同时以编译结果为路由与参数来源。
var previous = File.Exists(output) ? JsonNode.Parse(await File.ReadAllTextAsync(output)) : null;
foreach (var path in json["paths"]!.AsObject())
foreach (var operation in path.Value!.AsObject())
{
    if (operation.Value is not JsonObject current || operation.Key == "parameters") continue;
    var segments = path.Key.Trim('/').Split('/');
    if (targetProject is null && segments.Length >= 2)
    {
        var sourcePath = Path.Combine(root, "FarmPaperlessSercvice", "Controllers", segments[1] + "Controller.cs");
        if (File.Exists(sourcePath))
            ApplyInferredResultData(current, await File.ReadAllTextAsync(sourcePath), segments[^1]);
    }
    var old = previous?["paths"]?[path.Key]?[operation.Key] as JsonObject;
    if (old is not null)
    {
        foreach (var field in new[] { "security", "requestBody" })
            if (old[field] is not null && (field != "requestBody" || current[field] is null)) current[field] = JsonNode.Parse(old[field]!.ToJsonString());
        MergeResponses(current, old);
        if (old["parameters"] is JsonArray oldParams && current["parameters"] is not JsonArray) current["parameters"] = new JsonArray();
        if (old["parameters"] is JsonArray headers && current["parameters"] is JsonArray pars)
            foreach (var parameter in headers.Where(p => p?["in"]?.ToString() == "header"))
                if (!pars.Any(p => p?["name"]?.ToString() == parameter?["name"]?.ToString())) pars.Add(JsonNode.Parse(parameter!.ToJsonString()));
    }
}
if (previous?["components"]?["securitySchemes"] is { } security) json["components"]!["securitySchemes"] = JsonNode.Parse(security.ToJsonString());
FarmPaperlessService.ApiVerify.ApiVerifyDescriptionText.Clean(json);
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
await File.WriteAllTextAsync(output, json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
Console.WriteLine($"已扫描 {json["paths"]!.AsObject().Count} 个路径，写入 {output}。未启动业务服务。");

string FindAssembly(string project)
{
    var projectDirectory = Path.GetDirectoryName(project)!;
    var projectName = Path.GetFileNameWithoutExtension(project);
    var binDirectory = Path.Combine(projectDirectory, "bin");
    var assembly = Directory.Exists(binDirectory)
        ? Directory.EnumerateFiles(binDirectory, projectName + ".dll", SearchOption.AllDirectories)
            .Where(path => !path.Contains(Path.DirectorySeparatorChar + "runtimes" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(path => path.Contains(Path.DirectorySeparatorChar + "Debug" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(path => path, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault()
        : null;
    if (assembly is null) throw new FileNotFoundException("未找到已编译的目标程序集，请先构建项目。", Path.Combine(binDirectory, projectName + ".dll"));
    return assembly;
}

Assembly? TryLoad(string path)
{
    try { return AssemblyLoadContext.Default.LoadFromAssemblyPath(path); }
    catch (BadImageFormatException) { return null; }
    catch (FileLoadException) { return null; }
}

void ApplyDirectoryGroups(JsonObject document, string projectDirectory)
{
    var controllerDirectories = Directory.EnumerateFiles(projectDirectory, "*Controller.cs", SearchOption.AllDirectories)
        .Where(path => !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                       !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        .GroupBy(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
    if (document["paths"] is not JsonObject paths) return;
    foreach (var path in paths)
    foreach (var operation in (path.Value as JsonObject ?? new JsonObject()))
    {
        if (operation.Value is not JsonObject details || details["tags"] is not JsonArray tags || tags.Count == 0) continue;
        var controllerName = tags[0]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(controllerName)) continue;
        var fileName = controllerName.EndsWith("Controller", StringComparison.OrdinalIgnoreCase) ? controllerName : controllerName + "Controller";
        if (!controllerDirectories.TryGetValue(fileName, out var controllerPath)) continue;
        var relativeDirectory = Path.GetRelativePath(projectDirectory, Path.GetDirectoryName(controllerPath)!);
        tags[0] = relativeDirectory == "." ? "根目录" : relativeDirectory.Replace(Path.DirectorySeparatorChar, '/');
    }
}

void ApplyInferredResultData(JsonObject operation, string source, string action)
{
    var method = Regex.Match(source, $@"\b{Regex.Escape(action)}\s*\([^)]*\)\s*(?:=>\s*(?<expression>[^;\r\n]+)|\{{(?<body>[\s\S]*?)\n\s*\}})");
    if (!method.Success) return;
    var body = method.Groups["expression"].Success ? method.Groups["expression"].Value : method.Groups["body"].Value;
    var inferred = new List<string>();
    foreach (Match match in Regex.Matches(body, @"new\s+Result\s*\(\s*(?<value>[^,\r\n]+)\s*,\s*ResponseData\.\w+"))
    {
        var expression = match.Groups["value"].Value.Trim();
        var type = InferExpressionType(expression, source);
        if (type is not null && !inferred.Contains(type, StringComparer.Ordinal)) inferred.Add(type);
    }
    if (inferred.Count == 0 && method.Groups["expression"].Success)
    {
        var type = InferExpressionType(body, source);
        if (type is not null) inferred.Add(type);
    }
    if (inferred.Count == 0) return;
    var schemas = (JsonObject)(json["components"]!["schemas"] ??= new JsonObject());
    var dataSchema = inferred.Count == 1 ? BuildSchema(inferred[0], schemas) : new JsonObject
    {
        ["oneOf"] = new JsonArray(inferred.Select(type => (JsonNode?)BuildSchema(type, schemas)).ToArray())
    };
    if (schemas["Result"] is not JsonObject result || result["properties"] is not JsonObject) return;
    var specialized = JsonNode.Parse(result.ToJsonString())!.AsObject();
    var properties = specialized["properties"]!.AsObject();
    if (properties["data"] is JsonObject data)
    {
        if (data["description"] is { } description) dataSchema["description"] = JsonNode.Parse(description.ToJsonString());
        if (data["nullable"] is { } nullable) dataSchema["nullable"] = JsonNode.Parse(nullable.ToJsonString());
        properties["data"] = dataSchema;
    }
    if (operation["responses"] is not JsonObject responses) return;
    foreach (var response in responses)
        if (response.Value?["content"] is JsonObject content)
            foreach (var media in content)
                if (media.Value?["schema"]?["$ref"]?.ToString() == "#/components/schemas/Result")
                    media.Value!["schema"] = JsonNode.Parse(specialized.ToJsonString());
}

string? InferExpressionType(string expression, string source, int depth = 0)
{
    if (depth > 5) return null;
    expression = expression.Trim();
    if (expression.StartsWith("new List<object>", StringComparison.Ordinal) || expression.StartsWith("new()", StringComparison.Ordinal)) return null;
    if (expression.StartsWith("new ")) return expression[4..].Split('(', '{', ' ').FirstOrDefault();
    if (expression.StartsWith('"') || expression.StartsWith("nDay >=", StringComparison.Ordinal)) return expression.StartsWith('"') ? "string" : "object";
    var list = Regex.Match(expression, @"^(?<source>\w+)\.(?:Where|Select|Distinct|OrderBy|ThenBy)\([\s\S]*\)\.ToList\(\)$");
    if (list.Success)
    {
        var itemType = InferExpressionType(list.Groups["source"].Value, source, depth + 1);
        if (itemType is not null) return $"List<{itemType}>";
    }
    var symbol = Regex.Match(expression, @"^[\w.]+$");

    var declaration = Regex.Match(source, $@"\b(?:var|[\w.<>]+)\s+{Regex.Escape(expression)}\s*=\s*new\s+(?<type>[\w.<> ,]+)");
    if (declaration.Success) return declaration.Groups["type"].Value.Trim().TrimEnd('(');
    var assignment = Regex.Match(source, $@"\bvar\s+{Regex.Escape(expression)}\s*=\s*(?<value>[^;]+);");
    if (assignment.Success) return InferExpressionType(assignment.Groups["value"].Value, source, depth + 1);
    var call = Regex.Match(expression, @"(?<owner>[\w.]+)\.(?<method>\w+)\(.*\)$");
    if (call.Success)
    {
        var owner = call.Groups["owner"].Value.Split('.').Last();
        var target = owner == "CommonOper" ? Path.Combine(root, "FarmPaperlessSercvice", "Oper", "CommonOper.cs") : owner == "FixedTimeHelper" ? Path.Combine(root, "FarmPaperlessSercvice", "Helper", "FixedTimeHelper.cs") : null;
        if (target is null)
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "FarmPaperlessSercvice"), "*.cs", SearchOption.AllDirectories).Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")))
            {
                var candidate = File.ReadAllText(file);
                if (!Regex.IsMatch(candidate, $@"\bclass\s+{Regex.Escape(owner)}\b")) continue;
                target = file;
                break;
            }
        }
        if (target is null || !File.Exists(target)) return null;
        var methodSource = File.ReadAllText(target);
        var methodName = call.Groups["method"].Value;
        var signature = Regex.Match(methodSource, $@"public\s+(?:static\s+)?(?<type>[\w.<> ,]+)\s+{Regex.Escape(methodName)}\s*\(");
        if (!signature.Success) return null;
        var returnType = signature.Groups["type"].Value.Trim();
        if (returnType != "Result") return returnType;
        var methodBody = Regex.Match(methodSource, $@"\b{Regex.Escape(methodName)}\s*\([^)]*\)\s*(?:=>\s*(?<expression>[^;\r\n]+)|\{{(?<body>[\s\S]*?)\n\s*\}})");
        var body = methodBody.Groups["expression"].Success ? methodBody.Groups["expression"].Value : methodBody.Groups["body"].Value;
        foreach (Match result in Regex.Matches(body, @"new\s*\(\s*(?<value>[^,\r\n]+)\s*,\s*ResponseData\.\w+|new\s+Result\s*\(\s*(?<value2>[^,\r\n]+)\s*,\s*ResponseData\.\w+"))
        {
            var value = result.Groups["value"].Success ? result.Groups["value"].Value : result.Groups["value2"].Value;
            var type = InferExpressionType(value, methodSource, depth + 1);
            if (type is not null) return type;
        }
    }
    return null;
}

JsonObject BuildSchema(string type, JsonObject schemas)
{
    type = type.Trim();
    if (type.EndsWith("[]", StringComparison.Ordinal)) return new JsonObject { ["type"] = "array", ["items"] = BuildSchema(type[..^2], schemas) };
    var generic = Regex.Match(type, @"^(?:System\.Collections\.Generic\.)?(?:List|IList|IEnumerable|ICollection)<(.+)>$");
    if (generic.Success) return new JsonObject { ["type"] = "array", ["items"] = BuildSchema(generic.Groups[1].Value, schemas) };
    if (type.EndsWith("?", StringComparison.Ordinal)) type = type[..^1];
    var primitives = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["string"] = "string", ["int"] = "integer", ["int32"] = "integer", ["long"] = "integer", ["double"] = "number", ["decimal"] = "number", ["bool"] = "boolean", ["boolean"] = "boolean", ["object"] = "object" };
    if (primitives.TryGetValue(type.Split('.').Last(), out var primitive)) return new JsonObject { ["type"] = primitive };
    var name = type.Split('.').Last();
    if (schemas.ContainsKey(name)) return new JsonObject { ["$ref"] = $"#/components/schemas/{name}" };
    var modelType = assembly.GetTypes().FirstOrDefault(t => t.Name == name && t.IsPublic);
    if (modelType is not null)
    {
        var repository = new SchemaRepository();
        var model = app.Services.GetRequiredService<ISchemaGenerator>().GenerateSchema(modelType, repository);
        foreach (var item in repository.Schemas)
        {
            using var writer = new StringWriter();
            item.Value.SerializeAsV3(new OpenApiJsonWriter(writer));
            schemas[item.Key] ??= JsonNode.Parse(writer.ToString());
        }
        using var modelWriter = new StringWriter();
        model.SerializeAsV3(new OpenApiJsonWriter(modelWriter));
        return JsonNode.Parse(modelWriter.ToString())!.AsObject();
    }
    return new JsonObject { ["type"] = "object", ["description"] = $"无法静态展开返回类型：{name}" };
}

void MergeResponses(JsonObject current, JsonObject old)
{
    if (old["responses"] is not JsonObject oldResponses) return;
    if (current["responses"] is not JsonObject responses)
    {
        current["responses"] = JsonNode.Parse(oldResponses.ToJsonString());
        return;
    }
    foreach (var (status, oldResponse) in oldResponses)
    {
        if (responses[status] is not JsonObject newResponse)
        {
            responses[status] = JsonNode.Parse(oldResponse!.ToJsonString());
            continue;
        }
        if (oldResponse?["content"] is not JsonObject oldContent) continue;
        if (newResponse["content"] is not JsonObject newContent)
        {
            newResponse["content"] = JsonNode.Parse(oldContent.ToJsonString());
            continue;
        }
        foreach (var (mediaType, oldMedia) in oldContent)
        {
            if (oldMedia is not JsonObject media) continue;
            if (newContent[mediaType] is not JsonObject target)
            {
                newContent[mediaType] = JsonNode.Parse(media.ToJsonString());
                continue;
            }
            foreach (var key in new[] { "schema", "example", "examples" })
                if (media[key] is not null && target[key] is null) target[key] = JsonNode.Parse(media[key]!.ToJsonString());
        }
    }
}

