using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace AwAUI.Router.Generator;

/// <summary>
/// 文件式路由 Roslyn 增量源生成器（design/57）：
/// 扫描 <c>&lt;AwAUIRoutesDir&gt;</c> 下的 <c>*.awaui</c> 与 <c>*.cs</c> 页面组件，编译期生成可二次修改的
/// <c>AppRoutes.CreateBuilder()</c>、<c>AppRoutes.Build(...)</c> 与强类型路径辅助类 <c>AppRoutes.Paths</c> / <c>AppRoutes.Names</c>。
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class RouterSourceGenerator : IIncrementalGenerator
{
    static readonly DiagnosticDescriptor DuplicatePathDiagnostic = new(
        "AWR001",
        "Duplicate route path",
        "Duplicate file-based route path '{0}' declared by '{1}' and '{2}'",
        "AwAUI.Router",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    static readonly DiagnosticDescriptor DuplicateNameDiagnostic = new(
        "AWR002",
        "Duplicate route name",
        "Duplicate route name '{0}' declared by '{1}' and '{2}'",
        "AwAUI.Router",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    static readonly DiagnosticDescriptor InvalidTemplateDiagnostic = new(
        "AWR003",
        "Invalid route template",
        "Invalid route template on '{0}': {1}",
        "AwAUI.Router",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    static readonly DiagnosticDescriptor MissingParameterlessCtorDiagnostic = new(
        "AWR004",
        "Route component has no public parameterless constructor",
        "Route component '{0}' does not have an accessible parameterless constructor and cannot be instantiated by file-based routing",
        "AwAUI.Router",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    sealed class GeneratorSettings : IEquatable<GeneratorSettings>
    {
        public GeneratorSettings(
            string rootNamespace,
            string? projectDir,
            string? routesDir,
            string className,
            string targetNamespace,
            RouteCaseStyle caseStyle)
        {
            RootNamespace = rootNamespace;
            ProjectDir = projectDir;
            RoutesDir = routesDir;
            ClassName = className;
            TargetNamespace = targetNamespace;
            CaseStyle = caseStyle;
        }

        public string RootNamespace { get; }
        public string? ProjectDir { get; }
        public string? RoutesDir { get; }
        public string ClassName { get; }
        public string TargetNamespace { get; }
        public RouteCaseStyle CaseStyle { get; }

        public bool IsEnabled => !string.IsNullOrWhiteSpace(RoutesDir);

        public bool Equals(GeneratorSettings? other) =>
            other is not null
            && string.Equals(RootNamespace, other.RootNamespace, StringComparison.Ordinal)
            && string.Equals(ProjectDir, other.ProjectDir, StringComparison.OrdinalIgnoreCase)
            && string.Equals(RoutesDir, other.RoutesDir, StringComparison.OrdinalIgnoreCase)
            && string.Equals(ClassName, other.ClassName, StringComparison.Ordinal)
            && string.Equals(TargetNamespace, other.TargetNamespace, StringComparison.Ordinal)
            && CaseStyle == other.CaseStyle;

        public override bool Equals(object? obj) => obj is GeneratorSettings s && Equals(s);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = StringComparer.Ordinal.GetHashCode(RootNamespace);
                h = h * 31 + (ProjectDir is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(ProjectDir));
                h = h * 31 + (RoutesDir is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(RoutesDir));
                h = h * 31 + StringComparer.Ordinal.GetHashCode(ClassName);
                h = h * 31 + StringComparer.Ordinal.GetHashCode(TargetNamespace);
                h = h * 31 + (int)CaseStyle;
                return h;
            }
        }
    }

    sealed class MarkupRouteFile : IEquatable<MarkupRouteFile>
    {
        public MarkupRouteFile(string path, string text)
        {
            Path = path;
            Text = text;
        }

        public string Path { get; }
        public string Text { get; }

        public bool Equals(MarkupRouteFile? other) =>
            other is not null
            && string.Equals(Path, other.Path, StringComparison.Ordinal)
            && string.Equals(Text, other.Text, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is MarkupRouteFile o && Equals(o);

        public override int GetHashCode() => unchecked(StringComparer.Ordinal.GetHashCode(Path) * 31 + StringComparer.Ordinal.GetHashCode(Text));
    }

    sealed class FolderNode
    {
        public FolderNode(string name, string? urlSegment)
        {
            Name = name;
            UrlSegment = urlSegment;
        }

        public string Name { get; }
        public string? UrlSegment { get; }
        public DiscoveredRouteItem? Layout { get; set; }
        public DiscoveredRouteItem? NotFound { get; set; }
        public DiscoveredRouteItem? Loading { get; set; }
        public DiscoveredRouteItem? Error { get; set; }
        public List<DiscoveredRouteItem> Pages { get; } = new();
        public SortedDictionary<string, FolderNode> SubFolders { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    sealed class EmittedPathHelper
    {
        public EmittedPathHelper(
            string memberName,
            string fullTemplate,
            string? routeName,
            List<(string Name, string CSharpType, bool IsCatchAll)> parameters)
        {
            MemberName = memberName;
            FullTemplate = fullTemplate;
            RouteName = routeName;
            Parameters = parameters;
        }

        public string MemberName { get; }
        public string FullTemplate { get; }
        public string? RouteName { get; }
        public List<(string Name, string CSharpType, bool IsCatchAll)> Parameters { get; }
    }

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var settings = context.AnalyzerConfigOptionsProvider
            .Combine(context.CompilationProvider.Select(static (c, _) => c.AssemblyName ?? "App"))
            .Select(static (pair, _) => ReadSettings(pair.Left.GlobalOptions, pair.Right));

        var markupFiles = context.AdditionalTextsProvider
            .Where(static f => f.Path.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
            .Select(static (f, ct) => new MarkupRouteFile(f.Path, f.GetText(ct)?.ToString() ?? ""))
            .Collect();

        var csCandidates = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is ClassDeclarationSyntax,
                transform: static (ctx, _) => (ClassDeclarationSyntax)ctx.Node)
            .Collect();

        var combined = settings
            .Combine(markupFiles)
            .Combine(csCandidates)
            .Combine(context.CompilationProvider);

        context.RegisterSourceOutput(combined, static (spc, tuple) =>
        {
            var cfg = tuple.Left.Left.Left;
            if (!cfg.IsEnabled) return;
            Execute(spc, cfg, tuple.Left.Left.Right, tuple.Left.Right, tuple.Right);
        });
    }

    static GeneratorSettings ReadSettings(AnalyzerConfigOptions options, string assemblyName)
    {
        options.TryGetValue("build_property.RootNamespace", out var rootNs);
        options.TryGetValue("build_property.ProjectDir", out var projectDir);
        options.TryGetValue("build_property.AwAUIRoutesDir", out var routesDir);
        options.TryGetValue("build_property.AwAUIRoutesClassName", out var className);
        options.TryGetValue("build_property.AwAUIRoutesNamespace", out var targetNs);
        options.TryGetValue("build_property.AwAUIRoutesCaseStyle", out var caseStyleRaw);

        string cleanRoot = RouteConventionParser.SanitizeNamespace(string.IsNullOrWhiteSpace(rootNs) ? assemblyName : rootNs!.Trim());
        string cleanClass = string.IsNullOrWhiteSpace(className) ? "AppRoutes" : RouteConventionParser.SanitizeIdentifier(className!.Trim());
        string cleanTargetNs = string.IsNullOrWhiteSpace(targetNs) ? cleanRoot : RouteConventionParser.SanitizeNamespace(targetNs!.Trim());
        string? cleanRoutesDir = string.IsNullOrWhiteSpace(routesDir) ? null : NormalizeDirPrefix(routesDir!.Trim());

        var caseStyle = (caseStyleRaw ?? "").Trim().ToLowerInvariant() switch
        {
            "lower" => RouteCaseStyle.Lower,
            "preserve" => RouteCaseStyle.Preserve,
            _ => RouteCaseStyle.Kebab,
        };

        return new GeneratorSettings(
            cleanRoot,
            string.IsNullOrWhiteSpace(projectDir) ? null : NormalizeDirPath(projectDir!),
            cleanRoutesDir,
            cleanClass,
            cleanTargetNs,
            caseStyle);
    }

    static void Execute(
        SourceProductionContext spc,
        GeneratorSettings settings,
        ImmutableArray<MarkupRouteFile> markupFiles,
        ImmutableArray<ClassDeclarationSyntax> csClasses,
        Compilation compilation)
    {
        var componentBase = compilation.GetTypeByMetadataName("AwAUI.UI.Component");
        var byFullType = new Dictionary<string, DiscoveredRouteItem>(StringComparer.Ordinal);

        // 1. 收集 .awaui 路由文件
        foreach (var file in markupFiles)
        {
            spc.CancellationToken.ThrowIfCancellationRequested();
            if (!TryGetRelativePaths(file.Path, settings.ProjectDir, settings.RoutesDir!, out var relProject, out var relRoutes))
                continue;

            var (fullTypeName, className, attrs) = RouteConventionParser.ParseMarkupMetadata(file.Text, relProject, settings.RootNamespace);
            var role = RouteConventionParser.ClassifyFileName(className);
            if (role == RouteFileRole.Ignored || attrs.Ignore) continue;

            // 若项目中存在同类型代码后置（.awaui.cs），合并其中的符号特性
            string metadataName = fullTypeName.StartsWith("global::", StringComparison.Ordinal) ? fullTypeName.Substring(8) : fullTypeName;
            var existingSymbol = compilation.GetTypeByMetadataName(metadataName);
            bool hasCtor = true;
            if (existingSymbol is not null)
            {
                attrs.MergeFrom(RouteConventionParser.ReadSymbolAttributes(existingSymbol));
                if (attrs.Ignore) continue;
                hasCtor = HasAccessibleParameterlessConstructor(existingSymbol);
            }

            byFullType[fullTypeName] = new DiscoveredRouteItem(
                fullTypeName,
                file.Path,
                relRoutes,
                className,
                isMarkup: true,
                hasParameterlessCtor: hasCtor,
                attributes: attrs);
        }

        // 2. 收集路由目录下的纯 C# Component 类（若与 .awaui 同类型则已在上面合并，避免重复）
        if (componentBase is not null)
        {
            var seenSymbols = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var clsSyntax in csClasses)
            {
                spc.CancellationToken.ThrowIfCancellationRequested();
                string filePath = clsSyntax.SyntaxTree.FilePath;
                if (string.IsNullOrEmpty(filePath)) continue;
                if (!TryGetRelativePaths(filePath, settings.ProjectDir, settings.RoutesDir!, out _, out var relRoutes))
                    continue;

                var model = compilation.GetSemanticModel(clsSyntax.SyntaxTree);
                if (model.GetDeclaredSymbol(clsSyntax) is not INamedTypeSymbol symbol) continue;
                if (!seenSymbols.Add(symbol)) continue;
                if (symbol.IsAbstract || symbol.IsStatic || symbol.TypeParameters.Length > 0) continue;
                if (symbol.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal)) continue;
                if (!InheritsFrom(symbol, componentBase)) continue;

                string fullTypeName = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                if (byFullType.ContainsKey(fullTypeName)) continue;

                var attrs = RouteConventionParser.ReadSymbolAttributes(symbol);
                var role = RouteConventionParser.ClassifyFileName(symbol.Name);
                if (role == RouteFileRole.Ignored || attrs.Ignore) continue;

                bool hasCtor = HasAccessibleParameterlessConstructor(symbol);
                if (!hasCtor)
                {
                    spc.ReportDiagnostic(Diagnostic.Create(
                        MissingParameterlessCtorDiagnostic,
                        clsSyntax.Identifier.GetLocation(),
                        symbol.ToDisplayString()));
                    continue;
                }

                byFullType[fullTypeName] = new DiscoveredRouteItem(
                    fullTypeName,
                    filePath,
                    relRoutes,
                    symbol.Name,
                    isMarkup: false,
                    hasParameterlessCtor: true,
                    attributes: attrs);
            }
        }

        // 3. 构建目录路由树
        var rootFolder = new FolderNode("", null);
        foreach (var item in byFullType.Values)
        {
            var role = RouteConventionParser.ClassifyFileName(item.ClassName);
            string[] parts = item.RelativeToRoutesDir.Split('/');
            var folder = rootFolder;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                string dirName = parts[i];
                if (!folder.SubFolders.TryGetValue(dirName, out var child))
                {
                    string? urlSeg = RouteConventionParser.MapSegment(dirName, settings.CaseStyle, isDirectory: true);
                    child = new FolderNode(dirName, urlSeg);
                    folder.SubFolders.Add(dirName, child);
                }
                folder = child;
            }

            switch (role)
            {
                case RouteFileRole.Layout:
                    folder.Layout = item;
                    break;
                case RouteFileRole.NotFound:
                    folder.NotFound = item;
                    break;
                case RouteFileRole.Loading:
                    folder.Loading = item;
                    break;
                case RouteFileRole.Error:
                    folder.Error = item;
                    break;
                case RouteFileRole.Index:
                case RouteFileRole.Page:
                    folder.Pages.Add(item);
                    break;
            }
        }

        // 4. 校验重复路径 / 重复路由名 / 模板语法，并收集强类型路径辅助项
        var seenPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var seenNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pathHelpers = new List<EmittedPathHelper>();
        var usedHelperNames = new HashSet<string>(StringComparer.Ordinal);
        bool hasErrors = false;

        ValidateFolder(rootFolder, "/", settings.CaseStyle, spc, seenPaths, seenNames, pathHelpers, usedHelperNames, ref hasErrors);
        if (hasErrors) return;

        // 5. 生成 C# 源码
        string source = EmitSource(settings, rootFolder, pathHelpers);
        spc.AddSource(settings.ClassName + ".g.cs", SourceText.From(source, Encoding.UTF8));
    }

    static void ValidateFolder(
        FolderNode folder,
        string prefix,
        RouteCaseStyle caseStyle,
        SourceProductionContext spc,
        Dictionary<string, string> seenPaths,
        Dictionary<string, string> seenNames,
        List<EmittedPathHelper> pathHelpers,
        HashSet<string> usedHelperNames,
        ref bool hasErrors)
    {
        folder.Pages.Sort(ComparePages);

        foreach (var page in folder.Pages)
        {
            var templates = ResolvePageTemplates(page, prefix, caseStyle);
            if (!string.IsNullOrEmpty(page.Attributes.RouteName))
            {
                string rname = page.Attributes.RouteName!;
                if (seenNames.TryGetValue(rname, out var firstOwner))
                {
                    spc.ReportDiagnostic(Diagnostic.Create(DuplicateNameDiagnostic, Location.None, rname, firstOwner, page.FullTypeName));
                    hasErrors = true;
                }
                else
                {
                    seenNames.Add(rname, page.FullTypeName);
                }
            }

            for (int i = 0; i < templates.Count; i++)
            {
                string fullTmpl = templates[i];
                if (!RouteConventionParser.TryExtractTemplateParams(fullTmpl, out var paramList, out var err))
                {
                    spc.ReportDiagnostic(Diagnostic.Create(InvalidTemplateDiagnostic, Location.None, page.FullTypeName, err));
                    hasErrors = true;
                    continue;
                }

                if (seenPaths.TryGetValue(fullTmpl, out var existing))
                {
                    spc.ReportDiagnostic(Diagnostic.Create(DuplicatePathDiagnostic, Location.None, fullTmpl, existing, page.FullTypeName));
                    hasErrors = true;
                    continue;
                }
                seenPaths.Add(fullTmpl, page.FullTypeName);

                string helperName = BuildHelperMemberName(fullTmpl, page.Attributes.RouteName, usedHelperNames);
                pathHelpers.Add(new EmittedPathHelper(helperName, fullTmpl, i == 0 ? page.Attributes.RouteName : null, paramList));
            }
        }

        foreach (var sub in folder.SubFolders.Values)
        {
            string nextPrefix = sub.UrlSegment is null
                ? prefix
                : RouteConventionParser.CombinePaths(prefix, sub.UrlSegment);
            ValidateFolder(sub, nextPrefix, caseStyle, spc, seenPaths, seenNames, pathHelpers, usedHelperNames, ref hasErrors);
        }
    }

    static List<string> ResolvePageTemplates(DiscoveredRouteItem page, string folderPrefix, RouteCaseStyle caseStyle)
    {
        var list = new List<string>();
        if (page.Attributes.ExplicitRoutes.Count > 0)
        {
            foreach (var raw in page.Attributes.ExplicitRoutes)
            {
                string full = raw.StartsWith("/", StringComparison.Ordinal)
                    ? RouteConventionParser.NormalizePath(raw)
                    : RouteConventionParser.CombinePaths(folderPrefix, raw);
                list.Add(full);
            }
            return list;
        }

        var role = RouteConventionParser.ClassifyFileName(page.ClassName);
        if (role == RouteFileRole.Index)
        {
            list.Add(RouteConventionParser.NormalizePath(folderPrefix));
        }
        else
        {
            string seg = RouteConventionParser.MapSegment(page.ClassName, caseStyle, isDirectory: false) ?? "";
            list.Add(RouteConventionParser.CombinePaths(folderPrefix, seg));
        }
        return list;
    }

    static int ComparePages(DiscoveredRouteItem a, DiscoveredRouteItem b)
    {
        int cmp = a.Attributes.Order.CompareTo(b.Attributes.Order);
        if (cmp != 0) return cmp;
        bool aIndex = RouteConventionParser.ClassifyFileName(a.ClassName) == RouteFileRole.Index;
        bool bIndex = RouteConventionParser.ClassifyFileName(b.ClassName) == RouteFileRole.Index;
        if (aIndex != bIndex) return aIndex ? -1 : 1;
        return StringComparer.OrdinalIgnoreCase.Compare(a.RelativeToRoutesDir, b.RelativeToRoutesDir);
    }

    static string BuildHelperMemberName(string fullTemplate, string? routeName, HashSet<string> used)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(routeName))
        {
            AppendPascalWords(sb, routeName!);
        }
        else if (fullTemplate == "/")
        {
            sb.Append("Index");
        }
        else
        {
            foreach (var seg in fullTemplate.Substring(1).Split('/'))
            {
                string cleaned = seg.TrimStart(':', '*', '{').TrimEnd('}');
                int sep = cleaned.IndexOf(':');
                if (sep >= 0) cleaned = cleaned.Substring(0, sep);
                int paren = cleaned.IndexOf('(');
                if (paren >= 0) cleaned = cleaned.Substring(0, paren);
                AppendPascalWords(sb, cleaned);
            }
        }

        string baseName = sb.Length == 0 ? "Route" : RouteConventionParser.SanitizeIdentifier(sb.ToString());
        if (baseName == "Paths" || baseName == "Names") baseName += "Route";
        string candidate = baseName;
        int suffix = 2;
        while (!used.Add(candidate))
            candidate = baseName + (suffix++).ToString(CultureInfo.InvariantCulture);
        return candidate;
    }

    static void AppendPascalWords(StringBuilder sb, string text)
    {
        bool upperNext = true;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (!char.IsLetterOrDigit(c))
            {
                upperNext = true;
                continue;
            }
            sb.Append(upperNext ? char.ToUpperInvariant(c) : c);
            upperNext = false;
        }
    }

    static string EmitSource(GeneratorSettings settings, FolderNode root, List<EmittedPathHelper> helpers)
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Globalization;");
        sb.AppendLine("using AwAUI.Router;");
        sb.AppendLine();
        if (settings.TargetNamespace.Length > 0)
        {
            sb.Append("namespace ").Append(settings.TargetNamespace).AppendLine(";");
            sb.AppendLine();
        }

        sb.AppendLine("/// <summary>由 AwAUI.Router.Generator 编译期扫描生成的文件式路由入口（支持通过 CreateBuilder() 二次修改与混合配置式路由）。</summary>");
        sb.Append("public static partial class ").Append(settings.ClassName).AppendLine();
        sb.AppendLine("{");

        // 1. CreateBuilder()
        sb.AppendLine("    /// <summary>创建包含全部文件式路由的可变 <see cref=\"RouterBuilder\"/>；可在其上追加自定义路由、守卫或覆盖配置。</summary>");
        sb.AppendLine("    public static RouterBuilder CreateBuilder()");
        sb.AppendLine("    {");
        sb.AppendLine("        var builder = new RouterBuilder();");
        EmitFolder(sb, root, "builder", "/", settings.CaseStyle, indentLevel: 2, isRoot: true);
        sb.AppendLine("        return builder;");
        sb.AppendLine("    }");
        sb.AppendLine();

        // 2. Build(...)
        sb.AppendLine("    /// <summary>构建路由器；可选传入 <paramref name=\"configure\"/> 在自动扫描路由基础上二次定制。</summary>");
        sb.AppendLine("    public static Router Build(Action<RouterBuilder>? configure = null, RouterHistory? history = null)");
        sb.AppendLine("    {");
        sb.AppendLine("        var builder = CreateBuilder();");
        sb.AppendLine("        configure?.Invoke(builder);");
        sb.AppendLine("        return builder.Build(history);");
        sb.AppendLine("    }");
        sb.AppendLine();

        // 3. Paths 强类型辅助类
        sb.AppendLine("    /// <summary>类型安全的路径常量与参数化路径构造器。</summary>");
        sb.AppendLine("    public static class Paths");
        sb.AppendLine("    {");
        foreach (var h in helpers)
        {
            if (h.Parameters.Count == 0)
            {
                sb.Append("        public const string ").Append(h.MemberName).Append(" = ")
                    .Append(RouteConventionParser.EscapeCSharpString(h.FullTemplate)).AppendLine(";");
            }
            else
            {
                sb.Append("        public static string ").Append(h.MemberName).Append('(');
                for (int i = 0; i < h.Parameters.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    var p = h.Parameters[i];
                    sb.Append(p.CSharpType).Append(' ').Append(SafeParamIdent(p.Name));
                }
                sb.Append(") => ");
                EmitPathExpression(sb, h.FullTemplate, h.Parameters);
                sb.AppendLine(";");
            }
        }
        sb.AppendLine("    }");

        // 4. Names 常量类
        sb.AppendLine();
        sb.AppendLine("    /// <summary>通过 <c>[RouteName]</c> 声明的路由名称常量。</summary>");
        sb.AppendLine("    public static class Names");
        sb.AppendLine("    {");
        var emittedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var h in helpers)
        {
            if (string.IsNullOrEmpty(h.RouteName)) continue;
            string constName = BuildHelperMemberName(h.FullTemplate, h.RouteName, emittedNames);
            sb.Append("        public const string ").Append(constName).Append(" = ")
                .Append(RouteConventionParser.EscapeCSharpString(h.RouteName!)).AppendLine(";");
        }
        sb.AppendLine("    }");

        sb.AppendLine("}");
        return sb.ToString();
    }

    static void EmitFolder(
        StringBuilder sb,
        FolderNode folder,
        string containerVar,
        string prefix,
        RouteCaseStyle caseStyle,
        int indentLevel,
        bool isRoot)
    {
        string ind = new string(' ', indentLevel * 4);

        // 如果当前目录包含 _Layout，使用 Shell(...) 包裹目录内所有页面、子目录与局部 404
        if (folder.Layout is not null)
        {
            string shellVar = "shell" + indentLevel.ToString(CultureInfo.InvariantCulture);
            sb.Append(ind).Append(containerVar).Append(".Shell<").Append(folder.Layout.FullTypeName).Append(">(")
                .Append(shellVar).AppendLine(" =>");
            sb.Append(ind).AppendLine("{");

            string innerInd = new string(' ', (indentLevel + 1) * 4);
            if (folder.Loading is not null)
                sb.Append(innerInd).Append(shellVar).Append(".WithLoading<").Append(folder.Loading.FullTypeName).AppendLine(">();");
            if (folder.Error is not null)
                sb.Append(innerInd).Append(shellVar).Append(".WithError(_ => new ").Append(folder.Error.FullTypeName).AppendLine("());");

            EmitFolderContents(sb, folder, shellVar, prefix, caseStyle, indentLevel + 1);

            sb.Append(ind).Append("}, pathPrefix: null");
            if (!string.IsNullOrEmpty(folder.Layout.Attributes.RouteName))
                sb.Append(", name: ").Append(RouteConventionParser.EscapeCSharpString(folder.Layout.Attributes.RouteName!));
            string? layoutMeta = BuildMetaExpression(folder.Layout.Attributes);
            if (layoutMeta is not null)
                sb.Append(", meta: ").Append(layoutMeta);
            sb.AppendLine(");");
            return;
        }

        if (isRoot)
        {
            if (folder.Loading is not null)
                sb.Append(ind).Append(containerVar).Append(".Loading<").Append(folder.Loading.FullTypeName).AppendLine(">();");
            if (folder.Error is not null)
                sb.Append(ind).Append(containerVar).Append(".Error(_ => new ").Append(folder.Error.FullTypeName).AppendLine("());");
        }

        EmitFolderContents(sb, folder, containerVar, prefix, caseStyle, indentLevel);
    }

    static void EmitFolderContents(
        StringBuilder sb,
        FolderNode folder,
        string containerVar,
        string prefix,
        RouteCaseStyle caseStyle,
        int indentLevel)
    {
        string ind = new string(' ', indentLevel * 4);

        foreach (var page in folder.Pages)
        {
            var templates = ResolvePageTemplates(page, prefix, caseStyle);
            string? metaExpr = BuildMetaExpression(page.Attributes);

            for (int i = 0; i < templates.Count; i++)
            {
                string fullTmpl = templates[i];
                sb.Append(ind).Append(containerVar).Append(".Page<").Append(page.FullTypeName).Append(">(")
                    .Append(RouteConventionParser.EscapeCSharpString(fullTmpl));

                if (i == 0 && !string.IsNullOrEmpty(page.Attributes.RouteName))
                    sb.Append(", name: ").Append(RouteConventionParser.EscapeCSharpString(page.Attributes.RouteName!));
                if (metaExpr is not null)
                    sb.Append(", meta: ").Append(metaExpr);

                if (!string.IsNullOrEmpty(page.Attributes.RedirectTarget))
                {
                    sb.Append(", configure: r => r.WithRedirect(")
                        .Append(RouteConventionParser.EscapeCSharpString(page.Attributes.RedirectTarget!))
                        .Append(", permanent: ")
                        .Append(page.Attributes.RedirectPermanent ? "true" : "false")
                        .Append(')');
                }

                sb.AppendLine(");");
            }
        }

        foreach (var sub in folder.SubFolders.Values)
        {
            string nextPrefix = sub.UrlSegment is null
                ? prefix
                : RouteConventionParser.CombinePaths(prefix, sub.UrlSegment);
            EmitFolder(sb, sub, containerVar, nextPrefix, caseStyle, indentLevel, isRoot: false);
        }

        if (folder.NotFound is not null)
        {
            string? nfMeta = BuildMetaExpression(folder.NotFound.Attributes);
            sb.Append(ind).Append(containerVar).Append(".NotFound<").Append(folder.NotFound.FullTypeName).Append(">(");
            if (nfMeta is not null) sb.Append("meta: ").Append(nfMeta);
            sb.AppendLine(");");
        }
    }

    static string? BuildMetaExpression(RouteAttributeInfo attrs)
    {
        bool hasAny = attrs.MetaTitle is not null
            || attrs.MetaIcon is not null
            || attrs.MetaRequiresAuth.HasValue
            || attrs.MetaEntries.Count > 0;
        if (!hasAny) return null;

        var sb = new StringBuilder();
        sb.Append("new RouteMeta");
        var inits = new List<string>();
        if (attrs.MetaTitle is not null) inits.Add("Title = " + RouteConventionParser.EscapeCSharpString(attrs.MetaTitle));
        if (attrs.MetaIcon is not null) inits.Add("Icon = " + RouteConventionParser.EscapeCSharpString(attrs.MetaIcon));
        if (attrs.MetaRequiresAuth.HasValue) inits.Add("RequiresAuth = " + (attrs.MetaRequiresAuth.Value ? "true" : "false"));
        if (inits.Count > 0)
            sb.Append(" { ").Append(string.Join(", ", inits)).Append(" }");
        else
            sb.Append("()");

        for (int i = 0; i < attrs.MetaEntries.Count; i++)
        {
            var (k, lit) = attrs.MetaEntries[i];
            sb.Append(".With(").Append(RouteConventionParser.EscapeCSharpString(k)).Append(", ").Append(lit).Append(')');
        }
        return sb.ToString();
    }

    static void EmitPathExpression(StringBuilder sb, string fullTemplate, List<(string Name, string CSharpType, bool IsCatchAll)> parameters)
    {
        string[] segs = fullTemplate.Substring(1).Split('/');
        int paramIdx = 0;
        sb.Append("$\"");
        for (int i = 0; i < segs.Length; i++)
        {
            string raw = segs[i];
            sb.Append('/');
            if (raw.StartsWith(":", StringComparison.Ordinal) || raw.StartsWith("{", StringComparison.Ordinal) || raw.StartsWith("*", StringComparison.Ordinal))
            {
                var p = parameters[paramIdx++];
                string arg = SafeParamIdent(p.Name);
                if (p.IsCatchAll)
                    sb.Append('{').Append(arg).Append(".TrimStart('/')}");
                else if (p.CSharpType == "string")
                    sb.Append("{Uri.EscapeDataString(").Append(arg).Append(")}");
                else
                    sb.Append("{Uri.EscapeDataString(Convert.ToString(").Append(arg).Append(", CultureInfo.InvariantCulture) ?? \"\")}");
            }
            else
            {
                sb.Append(raw);
            }
        }
        sb.Append('"');
    }

    static string SafeParamIdent(string name) => name switch
    {
        "class" or "event" or "object" or "string" or "params" or "ref" or "out" or "in" or "default" or "namespace" or "base" or "this" => "@" + name,
        _ => name,
    };

    static bool TryGetRelativePaths(
        string fullPath,
        string? projectDir,
        string routesDirPrefix,
        out string relativeToProject,
        out string relativeToRoutes)
    {
        string normalized = fullPath.Replace('\\', '/');
        relativeToProject = normalized;
        if (projectDir is not null && normalized.StartsWith(projectDir, StringComparison.OrdinalIgnoreCase))
            relativeToProject = normalized.Substring(projectDir.Length);
        else
        {
            // 若无法确定 ProjectDir，尝试按 "/<routesDirPrefix>" 截取
            int idx = normalized.IndexOf("/" + routesDirPrefix, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                relativeToRoutes = "";
                return false;
            }
            relativeToProject = normalized.Substring(idx + 1);
        }

        if (!relativeToProject.StartsWith(routesDirPrefix, StringComparison.OrdinalIgnoreCase))
        {
            relativeToRoutes = "";
            return false;
        }

        relativeToRoutes = relativeToProject.Substring(routesDirPrefix.Length);
        return relativeToRoutes.Length > 0;
    }

    static string NormalizeDirPath(string dir)
    {
        string d = dir.Replace('\\', '/');
        if (!d.EndsWith("/", StringComparison.Ordinal)) d += "/";
        return d;
    }

    static string NormalizeDirPrefix(string dir)
    {
        string d = dir.Replace('\\', '/').Trim('/');
        return d.Length == 0 ? "" : d + "/";
    }

    static bool InheritsFrom(INamedTypeSymbol type, INamedTypeSymbol baseType)
    {
        for (var cur = type.BaseType; cur is not null; cur = cur.BaseType)
            if (SymbolEqualityComparer.Default.Equals(cur, baseType))
                return true;
        return false;
    }

    static bool HasAccessibleParameterlessConstructor(INamedTypeSymbol symbol)
    {
        foreach (var ctor in symbol.InstanceConstructors)
        {
            if (ctor.Parameters.Length == 0
                && ctor.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal)
                return true;
        }
        return false;
    }
}
