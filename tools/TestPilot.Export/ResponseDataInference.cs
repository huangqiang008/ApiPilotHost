using System.Reflection;
using System.Xml.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using TestPilot.Api.Services.ApiCatalog;

/// <summary>只分析源码和类型信息，不执行目标方法。每个接口独立展开未声明具体类型的 data。</summary>
internal sealed class ResponseDataInference
{
    private readonly CSharpCompilation compilation;
    private readonly Func<Type, JsonObject> runtimeSchema;
    private readonly Dictionary<SyntaxTree, SemanticModel> models = new();
    private readonly HashSet<string> evidence = new();
    private readonly Dictionary<ISymbol, List<ExpressionSyntax>> propertyAssignments = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<string, INamedTypeSymbol> sourceTypes = new(StringComparer.Ordinal);
    // 参数经多层方法转发时，表达式中的符号仍属于调用方。保存实参及其所在调用上下文，才能逐层追溯原值。
    private sealed record BoundValue(ExpressionSyntax Expression, CallContext Context);
    private sealed class CallContext
    {
        public Dictionary<IParameterSymbol, BoundValue> Arguments { get; } = new(SymbolEqualityComparer.Default);
    }
    private bool partial;
    public int DescriptionCount { get; private set; }

    /// <summary>为一次项目扫描建立源码编译上下文和属性赋值索引，供所有控制器操作复用。能定位到运行时类型时由 runtimeSchema 生成模型。</summary>
    public ResponseDataInference(string project, EvaluatedProject target, Func<Type, JsonObject> runtimeSchema)
    {
        this.runtimeSchema = runtimeSchema;
        var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var assemblyDirectory = Path.GetDirectoryName(target.AssemblyPath)!;
        void ReadProject(string path)
        {
            if (!projects.Add(path)) return;
            var metadata = path == project ? target : EvaluatedProject.Read(path, target.Framework);
            files.UnionWith(metadata.Files);
            foreach (var reference in metadata.References) ReadProject(reference);
        }
        ReadProject(project);
        var assemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator)
            .Concat(Directory.EnumerateFiles(assemblyDirectory, "*.dll"))
            .Where(File.Exists).GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Select(g => g.Last());
        var references = new List<MetadataReference>();
        foreach (var path in assemblies)
        {
            try { references.Add(MetadataReference.CreateFromFile(path)); }
            catch (BadImageFormatException) { /* Native DLLs in the output directory have no C# metadata. */ }
        }
        compilation = CSharpCompilation.Create("TestPilot.SourceAnalysis", files.Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f)),
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        foreach (var tree in compilation.SyntaxTrees)
        {
            foreach (var declaration in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
                if (Model(declaration).GetDeclaredSymbol(declaration) is INamedTypeSymbol type)
                    sourceTypes[type.ToDisplayString()] = type;
            foreach (var assignment in tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>())
                if (Model(assignment).GetSymbolInfo(assignment.Left).Symbol is IPropertySymbol property)
                {
                    if (!propertyAssignments.TryGetValue(property.OriginalDefinition, out var values)) propertyAssignments[property.OriginalDefinition] = values = new();
                    values.Add(assignment.Right);
                }
        }
    }

    private SemanticModel Model(SyntaxNode node)
    {
        if (!models.TryGetValue(node.SyntaxTree, out var model)) models[node.SyntaxTree] = model = compilation.GetSemanticModel(node.SyntaxTree);
        return model;
    }

    /// <summary>逐接口分析控制器方法，并只对成功响应里结构未知的 data 补充模型。返回发生补充的接口数。</summary>
    public int Apply(JsonObject document, IEnumerable<ApiDescription> descriptions)
    {
        var count = 0;
        foreach (var api in descriptions)
        {
            if (api.ActionDescriptor is not ControllerActionDescriptor action || api.RelativePath is null || api.HttpMethod is null) continue;
            var path = "/" + api.RelativePath.Split('?')[0].TrimStart('/');
            if (document["paths"]?[path]?[api.HttpMethod.ToLowerInvariant()] is not JsonObject operation || operation["responses"] is not JsonObject responses) continue;
            var type = compilation.GetTypeByMetadataName(action.MethodInfo.DeclaringType!.FullName!);
            var method = type?.GetMembers(action.MethodInfo.Name).OfType<IMethodSymbol>()
                .FirstOrDefault(m => m.DeclaringSyntaxReferences.Length > 0 && m.Parameters.Length == action.MethodInfo.GetParameters().Length &&
                    m.Parameters.Zip(action.MethodInfo.GetParameters()).All(p => Matches(p.First.Type, p.Second.ParameterType)));
            if (method is null) continue;
            // 同一推断器会处理多个接口。每个操作单独记录来源和未解析分支，防止信息串到下一个接口。
            partial = false; evidence.Clear();
            var shapes = new List<JsonObject>();
            AnalyzeMethod(method, shapes, new HashSet<ISymbol>(SymbolEqualityComparer.Default), 0, new CallContext());
            var distinct = shapes.GroupBy(s => s.ToJsonString()).Select(g => g.First()).ToList();
            if (distinct.Count == 0) continue;
            var changed = false;
            foreach (var response in responses)
            {
                if (!response.Key.StartsWith('2') || response.Value?["content"] is not JsonObject content) continue;
                foreach (var media in content)
                {
                    if (media.Value is not JsonObject mediaObject || Resolve(mediaObject["schema"], document) is not JsonObject envelope ||
                        envelope["properties"] is not JsonObject properties) continue;
                    var dataName = properties.Select(p => p.Key).FirstOrDefault(n => n.Equals("data", StringComparison.OrdinalIgnoreCase));
                    if (dataName is null || properties[dataName] is not JsonObject data || !IsUnknown(data)) continue;
                    // 多个接口可能共享同一个响应外层模型。只改当前媒体类型的副本，避免一个接口推断出的 data 影响其他接口。
                    var specialized = envelope.DeepClone().AsObject();
                    // 多个返回分支的字段结构可能同时成立。保留各个候选结构，由 anyOf 表达，避免合成没有实际依据的字段组合。
                    JsonObject inferred = distinct.Count == 1 ? distinct[0].DeepClone().AsObject() : new JsonObject {
                        ["anyOf"] = new JsonArray(distinct.Select(s => s.DeepClone()).ToArray())
                    };
                    inferred["nullable"] = true;
                    inferred["description"] = string.Join("\n", new[] { data["description"]?.ToString(),
                        "[代码推断] 根据返回值及 data 赋值展开；可能因业务分支返回空值。" + (partial ? " 部分路径或字段无法静态确定，此结构不代表完整覆盖。" : "") }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    inferred["x-apiverify-source"] = new JsonArray(evidence.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
                    if (partial) inferred["x-apiverify-inference-partial"] = true;
                    specialized["properties"]![dataName] = inferred;
                    mediaObject["schema"] = specialized;
                    changed = true;
                }
            }
            if (changed) count++;
        }
        ApplyDeclaredDescriptions(document);
        return count;
    }

    private static bool IsUnknown(JsonObject data) => data["$ref"] is null && data["properties"] is null &&
        data["items"] is null && data["oneOf"] is null && data["anyOf"] is null && data["allOf"] is null &&
        data["additionalProperties"] is not JsonObject &&
        (data["type"] is null || data["type"]!.ToString() == "object");

    private static bool Matches(ITypeSymbol symbol, Type runtime)
    {
        if (runtime.IsByRef) runtime = runtime.GetElementType()!;
        if (symbol is IArrayTypeSymbol array) return runtime.IsArray && array.Rank == runtime.GetArrayRank() && Matches(array.ElementType, runtime.GetElementType()!);
        if (symbol is not INamedTypeSymbol named || named.MetadataName != runtime.Name || named.ContainingNamespace.ToDisplayString() != runtime.Namespace) return false;
        return !runtime.IsGenericType || named.TypeArguments.Length == runtime.GetGenericArguments().Length &&
            named.TypeArguments.Zip(runtime.GetGenericArguments()).All(p => Matches(p.First, p.Second));
    }

    private static JsonObject? Resolve(JsonNode? node, JsonObject document)
    {
        var seen = new HashSet<string>();
        while (node is JsonObject obj && obj["$ref"] is { } reference)
        {
            var value = reference.ToString();
            const string prefix = "#/components/schemas/";
            if (!value.StartsWith(prefix, StringComparison.Ordinal) || !seen.Add(value)) return null;
            node = document["components"]?["schemas"]?[value[prefix.Length..].Replace("~1", "/").Replace("~0", "~")];
        }
        return node as JsonObject;
    }

    /// <summary>沿方法返回值追踪响应结构。payload 表示已定位到 data 内容，此后直接收集值的模型。</summary>
    private void AnalyzeMethod(IMethodSymbol method, List<JsonObject> shapes, HashSet<ISymbol> seen, int depth, CallContext context, bool payload = false)
    {
        method = method.OriginalDefinition;
        if (depth > 12 || !seen.Add(method)) { partial = true; return; }
        var declarations = method.DeclaringSyntaxReferences;
        if (declarations.Length == 0) { partial = true; seen.Remove(method); return; }
        foreach (var declaration in declarations)
        {
            if (declaration.GetSyntax() is not MethodDeclarationSyntax syntax) continue;
            evidence.Add(syntax.SyntaxTree.FilePath + ":" + (syntax.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
            void ReadValue(ExpressionSyntax value)
            {
                if (payload) AddShape(value, shapes, seen, depth + 1, context);
                else Analyze(value, shapes, seen, depth + 1, context);
            }
            if (syntax.ExpressionBody is { } expression) ReadValue(expression.Expression);
            // 局部函数和匿名函数也可能含有 return，只有最近的所属函数是当前方法时才纳入分析。
            foreach (var statement in syntax.DescendantNodes().OfType<ReturnStatementSyntax>()
                .Where(r => r.Ancestors().FirstOrDefault(a => a is MethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax) == syntax))
                if (statement.Expression is { } value) ReadValue(value);
        }
        seen.Remove(method);
    }

    /// <summary>使用语义模型给出的形参序号绑定实参。命名参数可能改变书写顺序，不能直接按源码位置配对。</summary>
    private CallContext BindCall(InvocationExpressionSyntax call, IMethodSymbol method, CallContext caller)
    {
        var context = new CallContext();
        if (Model(call).GetOperation(call) is IInvocationOperation invocation)
            foreach (var argument in invocation.Arguments)
                if (argument.Parameter is { } parameter && argument.Value.Syntax is ExpressionSyntax value &&
                    parameter.Ordinal < method.OriginalDefinition.Parameters.Length)
                    context.Arguments[method.OriginalDefinition.Parameters[parameter.Ordinal]] = new(value, caller);
        return context;
    }

    private void Analyze(ExpressionSyntax expression, List<JsonObject> shapes, HashSet<ISymbol> seen, int depth, CallContext context)
    {
        if (depth > 16) { partial = true; return; }
        switch (expression)
        {
            case AwaitExpressionSyntax awaited: Analyze(awaited.Expression, shapes, seen, depth + 1, context); return;
            case ParenthesizedExpressionSyntax paren: Analyze(paren.Expression, shapes, seen, depth + 1, context); return;
            case ConditionalExpressionSyntax conditional:
                Analyze(conditional.WhenTrue, shapes, seen, depth + 1, context); Analyze(conditional.WhenFalse, shapes, seen, depth + 1, context); return;
            case InvocationExpressionSyntax call:
                if (Model(call).GetSymbolInfo(call).Symbol is IMethodSymbol invoked)
                {
                    // MVC Ok/Json wrappers carry the returned envelope as their sole argument.
                    if (call.ArgumentList.Arguments.Count == 1 &&
                        (invoked.ContainingNamespace.ToDisplayString().StartsWith("Microsoft.AspNetCore.Mvc", StringComparison.Ordinal) ||
                         invoked.ContainingType.ToDisplayString() == "System.Threading.Tasks.Task" && invoked.Name == "FromResult"))
                        Analyze(call.ArgumentList.Arguments[0].Expression, shapes, seen, depth + 1, context);
                    else AnalyzeMethod(invoked, shapes, seen, depth + 1, BindCall(call, invoked, context));
                }
                else partial = true;
                return;
        }
        if (Model(expression).GetOperation(expression) is IObjectCreationOperation creation)
        {
            var found = false;
            foreach (var argument in creation.Arguments)
            {
                if (argument.Parameter is null || creation.Constructor is null || !FeedsData(creation.Constructor, argument.Parameter)) continue;
                if (argument.Value.Syntax is ExpressionSyntax value) AddShape(value, shapes, seen, depth + 1, context);
                found = true;
            }
            if (creation.Initializer?.Syntax is InitializerExpressionSyntax initializer)
                foreach (var assignment in initializer.Expressions.OfType<AssignmentExpressionSyntax>())
                    if (IsData(assignment.Left)) { AddShape(assignment.Right, shapes, seen, depth + 1, context); found = true; }
            // Constructors without a data argument commonly represent status-only branches.
            if (!found && creation.Constructor?.DeclaringSyntaxReferences.Length == 0) partial = true;
            return;
        }
        var symbol = Model(expression).GetSymbolInfo(expression).Symbol;
        if (symbol is IParameterSymbol parameter && context.Arguments.TryGetValue(parameter.OriginalDefinition, out var bound))
        {
            Analyze(bound.Expression, shapes, seen, depth + 1, bound.Context);
            return;
        }
        if (symbol is ILocalSymbol local && seen.Add(local))
        {
            foreach (var declaration in local.DeclaringSyntaxReferences)
                if (declaration.GetSyntax() is VariableDeclaratorSyntax variable && variable.Initializer is { } initializer)
                    Analyze(initializer.Value, shapes, seen, depth + 1, context);
            var method = expression.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
            if (method is not null)
                foreach (var assignment in method.DescendantNodes().OfType<AssignmentExpressionSyntax>())
                {
                    if (SymbolEqualityComparer.Default.Equals(Model(assignment).GetSymbolInfo(assignment.Left).Symbol, local))
                        Analyze(assignment.Right, shapes, seen, depth + 1, context);
                    if (assignment.Left is MemberAccessExpressionSyntax member && IsData(member) &&
                        SymbolEqualityComparer.Default.Equals(Model(member.Expression).GetSymbolInfo(member.Expression).Symbol, local)) AddShape(assignment.Right, shapes, seen, depth + 1, context);
                }
            seen.Remove(local);
        }
        else if (!expression.IsKind(SyntaxKind.NullLiteralExpression)) partial = true;
    }

    private bool FeedsData(IMethodSymbol constructor, IParameterSymbol parameter)
    {
        foreach (var declaration in constructor.OriginalDefinition.DeclaringSyntaxReferences)
            foreach (var assignment in declaration.GetSyntax().DescendantNodes().OfType<AssignmentExpressionSyntax>())
                if (IsData(assignment.Left) &&
                    SymbolEqualityComparer.Default.Equals(Model(assignment).GetSymbolInfo(assignment.Left).Symbol?.ContainingType?.OriginalDefinition, constructor.ContainingType.OriginalDefinition) &&
                    SymbolEqualityComparer.Default.Equals(Model(assignment).GetSymbolInfo(assignment.Right).Symbol?.OriginalDefinition, parameter.OriginalDefinition)) return true;
        return false;
    }

    private bool IsData(ExpressionSyntax expression) => Model(expression).GetSymbolInfo(expression).Symbol is ISymbol symbol &&
        symbol is IPropertySymbol or IFieldSymbol && symbol.Name.Equals("data", StringComparison.OrdinalIgnoreCase);

    /// <summary>从 data 表达式收集候选模型。静态类型只有 object 或类型参数时，继续检查实参、初始化值、赋值和方法返回值。</summary>
    private void AddShape(ExpressionSyntax value, List<JsonObject> shapes, HashSet<ISymbol> seen, int depth, CallContext context)
    {
        if (depth > 32) { partial = true; return; }
        if (value.IsKind(SyntaxKind.NullLiteralExpression)) return;
        switch (value)
        {
            case ParenthesizedExpressionSyntax paren:
                AddShape(paren.Expression, shapes, seen, depth + 1, context); return;
            case ConditionalExpressionSyntax conditional:
                AddShape(conditional.WhenTrue, shapes, seen, depth + 1, context);
                AddShape(conditional.WhenFalse, shapes, seen, depth + 1, context); return;
        }
        var symbol = Model(value).GetSymbolInfo(value).Symbol;
        if (symbol is IParameterSymbol parameter && context.Arguments.TryGetValue(parameter.OriginalDefinition, out var bound))
        {
            AddShape(bound.Expression, shapes, seen, depth + 1, bound.Context);
            return;
        }
        var type = Model(value).GetTypeInfo(value).Type;
        if (type?.SpecialType == SpecialType.System_Object || type is ITypeParameterSymbol)
        {
            if (value is AwaitExpressionSyntax awaited && awaited.Expression is InvocationExpressionSyntax awaitedCall &&
                Model(awaitedCall).GetSymbolInfo(awaitedCall).Symbol is IMethodSymbol awaitedMethod)
            {
                AnalyzeMethod(awaitedMethod, shapes, seen, depth + 1, BindCall(awaitedCall, awaitedMethod, context), payload: true);
                return;
            }
            if (value is CastExpressionSyntax cast)
            {
                AddShape(cast.Expression, shapes, seen, depth + 1, context);
                return;
            }
            if (symbol is ILocalSymbol local && seen.Add(local))
            {
                var found = false;
                foreach (var declaration in local.DeclaringSyntaxReferences)
                    if (declaration.GetSyntax() is VariableDeclaratorSyntax variable && variable.Initializer is { } initializer)
                    {
                        AddShape(initializer.Value, shapes, seen, depth + 1, context);
                        found = true;
                    }
                var method = value.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                if (method is not null)
                    foreach (var assignment in method.DescendantNodes().OfType<AssignmentExpressionSyntax>())
                        if (SymbolEqualityComparer.Default.Equals(Model(assignment).GetSymbolInfo(assignment.Left).Symbol, local))
                        {
                            AddShape(assignment.Right, shapes, seen, depth + 1, context);
                            found = true;
                        }
                seen.Remove(local);
                if (found) return;
            }
            if (value is InvocationExpressionSyntax call && symbol is IMethodSymbol invoked)
            {
                AnalyzeMethod(invoked, shapes, seen, depth + 1, BindCall(call, invoked, context), payload: true);
                return;
            }
        }
        var schema = Shape(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), 0);
        if (schema is not null) shapes.Add(schema); else partial = true;
    }

    private JsonObject? Shape(ITypeSymbol? type, HashSet<ITypeSymbol> seen, int depth)
    {
        if (type is null || type.TypeKind is TypeKind.Error or TypeKind.Dynamic || type.SpecialType == SpecialType.System_Object || depth > 12) { partial = true; return null; }
        var primitive = type.SpecialType switch {
            SpecialType.System_String or SpecialType.System_Char => typeof(string),
            SpecialType.System_Boolean => typeof(bool),
            SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 => typeof(int),
            SpecialType.System_Int64 or SpecialType.System_UInt64 => typeof(long),
            SpecialType.System_Single => typeof(float), SpecialType.System_Double => typeof(double), SpecialType.System_Decimal => typeof(decimal),
            _ => null
        };
        if (primitive is not null) return runtimeSchema(primitive);
        if (type is IArrayTypeSymbol array) return new JsonObject { ["type"] = "array", ["items"] = Shape(array.ElementType, seen, depth + 1) ?? Unknown() };
        if (type is INamedTypeSymbol named)
        {
            if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                var nullable = Shape(named.TypeArguments[0], seen, depth + 1);
                if (nullable is not null) nullable["nullable"] = true;
                return nullable;
            }
            // 字典同样实现枚举接口，须先处理键值映射，否则会被错误展开为键值对数组。
            var dictionary = named.AllInterfaces.Prepend(named).FirstOrDefault(t => t.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IDictionary<TKey, TValue>");
            if (dictionary is not null) return new JsonObject { ["type"] = "object", ["additionalProperties"] = Shape(dictionary.TypeArguments[1], seen, depth + 1) ?? Unknown() };
            if (type.SpecialType != SpecialType.System_String)
            {
                var enumerable = named.AllInterfaces.Prepend(named).FirstOrDefault(t => t.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T);
                if (enumerable is not null) return new JsonObject { ["type"] = "array", ["items"] = Shape(enumerable.TypeArguments[0], seen, depth + 1) ?? Unknown() };
            }
            if (!named.IsAnonymousType)
            {
                var metadataName = named.ToDisplayString();
                var candidates = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(metadataName)).Where(t => t is not null).ToArray();
                var runtime = candidates.FirstOrDefault(t => t!.Assembly.GetName().Name == named.ContainingAssembly.Name) ??
                    (candidates.Length == 1 ? candidates[0] : null);
                if (runtime is not null) return runtimeSchema(runtime);
            }
            if (!seen.Add(type)) { partial = true; return Unknown(); }
            var properties = new JsonObject();
            foreach (var property in named.GetMembers().OfType<IPropertySymbol>().Where(p => !p.IsStatic && !p.IsIndexer && p.DeclaredAccessibility == Accessibility.Public && p.GetMethod is not null))
            {
                if (property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonIgnoreAttribute")) continue;
                var attribute = property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonPropertyNameAttribute");
                var name = attribute?.ConstructorArguments.FirstOrDefault().Value as string ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
                var field = Shape(property.Type, seen, depth + 1) ?? Unknown();
                Describe(field, property);
                properties[name] = field;
            }
            seen.Remove(type);
            if (properties.Count > 0) return new JsonObject { ["type"] = "object", ["properties"] = properties };
        }
        partial = true;
        return null;
    }

    private static JsonObject Unknown() => new() { ["description"] = "无法静态确定具体类型或递归展开，保留未知结构。" };

    private void ApplyDeclaredDescriptions(JsonObject document)
    {
        if (document["components"]?["schemas"] is not JsonObject schemas) return;
        foreach (var entry in schemas)
        {
            if (entry.Value is not JsonObject schema) continue;
            var types = sourceTypes.Values.Where(t => t.Name == entry.Key).ToArray();
            if (types.Length != 1) continue;
            var type = types[0];
            Describe(schema, type);
            if (schema["properties"] is not JsonObject properties) continue;
            foreach (var field in properties)
            {
                if (field.Value is not JsonObject definition) continue;
                var property = type.GetMembers().OfType<IPropertySymbol>().FirstOrDefault(p => PropertyName(p) == field.Key);
                if (property is not null) Describe(definition, property);
            }
        }
    }

    private static string PropertyName(IPropertySymbol property)
    {
        var attribute = property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() is
            "System.Text.Json.Serialization.JsonPropertyNameAttribute" or "Newtonsoft.Json.JsonPropertyAttribute");
        return attribute?.ConstructorArguments.FirstOrDefault().Value as string ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
    }

    /// <summary>优先使用已有说明和源码文档。缺少文字依据时仅记录代码赋值来源，并标记为可被后续说明替换。</summary>
    private void Describe(JsonObject schema, ISymbol symbol)
    {
        if (!string.IsNullOrWhiteSpace(schema["description"]?.ToString()) && !TestPilotDescriptionText.IsReference(schema["description"]?.ToString(), symbol.Name)) return;
        if (TestPilotDescriptionText.IsReference(schema["description"]?.ToString(), symbol.Name))
        {
            schema["x-apiverify-description-reference"] = schema["description"]!.ToString();
            schema.Remove("description");
        }
        var xml = symbol.GetDocumentationCommentXml();
        if (!string.IsNullOrWhiteSpace(xml))
        {
            try
            {
                var summary = ReadSummary(symbol, new HashSet<ISymbol>(SymbolEqualityComparer.Default));
                if (!string.IsNullOrWhiteSpace(summary))
                {
                    schema["description"] = string.Join(" ", summary.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    schema["x-apiverify-description-origin"] = "source-comment";
                    DescriptionCount++;
                    return;
                }
            }
            catch (System.Xml.XmlException) { /* Malformed comments cannot supply a reliable description. */ }
        }
        if (symbol is not IPropertySymbol property) return;
        var expressions = new List<ExpressionSyntax>();
        foreach (var declaration in symbol.DeclaringSyntaxReferences)
        {
            var node = declaration.GetSyntax();
            if (node is AnonymousObjectMemberDeclaratorSyntax member) expressions.Add(member.Expression);
            if (node is PropertyDeclarationSyntax prop && prop.Initializer is { } initializer) expressions.Add(initializer.Value);
        }
        if (propertyAssignments.TryGetValue(property.OriginalDefinition, out var assignments)) expressions.AddRange(assignments);
        if (expressions.Count == 0) return;
        var facts = expressions.Select(expression => {
            var value = expression.ToString();
            var origin = expression.SyntaxTree.FilePath + ":" + (expression.GetLocation().GetLineSpan().StartLinePosition.Line + 1);
            var detail = "取值自代码表达式 " + value;
            if (expression is IdentifierNameSyntax && Model(expression).GetSymbolInfo(expression).Symbol is ILocalSymbol local)
            {
                foreach (var declaration in local.DeclaringSyntaxReferences)
                {
                    var node = declaration.GetSyntax();
                    if (node is VariableDeclaratorSyntax variable && variable.Initializer is { } initializer)
                        detail += "；变量初始化为 " + initializer.Value;
                    if (node is SingleVariableDesignationSyntax designation && designation.Ancestors().OfType<AssignmentExpressionSyntax>().FirstOrDefault() is { } assignment)
                        detail += "；变量来自 " + assignment.Right;
                }
            }
            return (Detail: detail, Origin: origin);
        }).DistinctBy(f => f.Detail).Take(3).ToArray();
        schema["description"] = "[代码推断] " + string.Join("；其他赋值：", facts.Select(f => f.Detail.Length > 450 ? f.Detail[..450] + "…" : f.Detail)) +
            (expressions.Count > 3 ? "；仅展示部分赋值来源。" : "。") + "未从代码确认的业务含义不作推测。";
        schema["x-apiverify-description-origin"] = "code-assignment";
        schema["x-apiverify-description-source"] = new JsonArray(facts.Select(f => (JsonNode?)JsonValue.Create(f.Origin)).ToArray());
        DescriptionCount++;
    }

    private string? ReadSummary(ISymbol symbol, HashSet<ISymbol> visited)
    {
        if (visited.Count >= 16 || !visited.Add(symbol)) return null;
        var xml = symbol.GetDocumentationCommentXml();
        if (string.IsNullOrWhiteSpace(xml)) return null;
        var summary = XElement.Parse(xml).Element("summary");
        if (summary is null) return null;
        var text = string.Join(" ", summary.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (!string.IsNullOrWhiteSpace(text) && !TestPilotDescriptionText.IsReference(text, symbol.Name)) return text;
        var references = summary.Descendants("see").Select(e => (string?)e.Attribute("cref")).Where(r => !string.IsNullOrWhiteSpace(r)).Distinct().ToArray();
        if (references.Length != 1) return null;
        var reference = references[0]!;
        var target = DocumentationCommentId.GetFirstSymbolForDeclarationId(reference, compilation);
        if (target is null)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(reference, @"^(?:!:|[TPMFEN]:)")) reference = reference[2..];
            var split = reference.LastIndexOf('.');
            if (split < 0) return null;
            var typeName = reference[..split]; var memberName = reference[(split + 1)..];
            var matches = sourceTypes.Values.Where(t => t.ToDisplayString() == typeName || t.ToDisplayString().EndsWith("." + typeName, StringComparison.Ordinal))
                .SelectMany(t => t.GetMembers(memberName)).ToArray();
            if (matches.Length != 1) return null;
            target = matches[0];
        }
        return ReadSummary(target, visited);
    }
}
