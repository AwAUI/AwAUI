using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text;
using System.Threading;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.CodeGen;
using AwAUI.Markup.Compiler.Syntax;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using MarkupSeverity = AwAUI.Markup.Compiler.DiagnosticSeverity;
using DiagnosticSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;
using RoslynSourceText = Microsoft.CodeAnalysis.Text.SourceText;
using RoslynTextSpan = Microsoft.CodeAnalysis.Text.TextSpan;
using LinePosition = Microsoft.CodeAnalysis.Text.LinePosition;
using LinePositionSpan = Microsoft.CodeAnalysis.Text.LinePositionSpan;

namespace AwAUI.Markup.Generator;

/// <summary>
/// <c>.awaui</c> 源生成器（design/14、17）：
/// <list type="number">
/// <item><b>输入</b>：AdditionalFiles 中的 <c>*.awaui</c>；命名空间 = <c>RootNamespace</c> + 相对项目目录的文件夹（<c>@namespace</c> 可覆盖），类名 = 文件名。</item>
/// <item><b>声明阶段</b>：每个文件只依赖自身文本，解析出类骨架（指令 + <c>@code</c> 成员）、用到的组件标签与 <c>@bind</c> 目标。</item>
/// <item><b>解析阶段</b>：把全部骨架加入一份临时编译，基于它解析组件标签（手写 C# 组件、引用程序集中的组件、其他 <c>.awaui</c> 组件）的 Props 类别，
/// 并用 Roslyn 符号得出本组件的 Props（含代码后置文件与基类）、手写的胶水方法、哪些 <c>@bind</c> 目标是 <c>State&lt;T&gt;</c>。</item>
/// <item><b>生成阶段</b>：调用标记编译器，加入生成的 C#，把编译器诊断按 <c>.awaui</c> 的位置报告为 Roslyn 诊断（AW4001–AW4013）。</item>
/// </list>
/// 本生成器是 <c>.awaui</c> 组件 Props 胶水的唯一产出者：C# 胶水生成器（AwAUI.Generators）看不到本生成器的输出，
/// 代码后置文件（<c>X.awaui.cs</c>）不应再声明基类，否则那边也会生成胶水而重复定义（见 design/17）。
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class MarkupSourceGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var settings = context.AnalyzerConfigOptionsProvider
            .Combine(context.CompilationProvider.Select(static (c, _) => c.AssemblyName ?? ""))
            .Select(static (pair, _) => ReadSettings(pair.Left.GlobalOptions, pair.Right));

        var markupFiles = context.AdditionalTextsProvider
            .Where(static t => t.Path.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase));

        // 目录级 _Imports.awaui（Blazor 的 _Imports.razor）：先收集，再分发给同目录及子目录的文件
        var imports = markupFiles
            .Where(static t => GlobalImports.IsImportsFile(t.Path))
            .Select(static (t, ct) => GlobalImports.Create(t.Path, t.GetText(ct)?.ToString() ?? ""))
            .Collect();

        // 组件旁的样式文件：X.awaui.css（唯一/作用域）与 X.awaui.global.css（随组件注册的全局样式）
        var componentStyles = context.AdditionalTextsProvider
            .Where(static t => IsComponentStylePath(t.Path))
            .Select(static (t, ct) => (Path: NormalizePath(t.Path), Text: t.GetText(ct)?.ToString() ?? ""))
            .Collect();

        var inputs = markupFiles
            .Where(static t => !GlobalImports.IsImportsFile(t.Path))
            .Combine(settings)
            .Combine(imports)
            .Combine(componentStyles)
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Select(static (pair, ct) =>
            {
                var file = pair.Left.Left.Left.Left;
                var projectSettings = pair.Left.Left.Left.Right;
                var globalUsings = GlobalImports.Collect(file.Path, pair.Left.Left.Right);
                var (scoped, global) = ComponentStylesFor(file.Path, pair.Left.Right);
                var fileOptions = pair.Right.GetOptions(file);
                fileOptions.TryGetValue("build_metadata.AdditionalFiles.AwAUIMarkupSourceDir", out var sourceDir);
                fileOptions.TryGetValue("build_metadata.AdditionalFiles.AwAUIMarkupRootNamespace", out var sourceRootNs);
                return FileInput.Create(file.Path, file.GetText(ct)?.ToString() ?? "", projectSettings,
                    globalUsings, scoped, global, sourceDir, sourceRootNs);
            });

        var declarations = inputs.Select(static (input, ct) => MarkupDeclarations.Declare(input, ct));

        var resolved = declarations.Collect()
            .Combine(context.CompilationProvider)
            .Combine(context.ParseOptionsProvider)
            .SelectMany(static (pair, ct) => ComponentResolver.Resolve(pair.Left.Left, pair.Left.Right, pair.Right as CSharpParseOptions, ct));

        context.RegisterSourceOutput(resolved, static (spc, file) => Produce(spc, file));

        // Tailwind 构建期接入（design/23）：有 AwAUITailwindStylesheet 入口时生成 TailwindStyles
        TailwindIntegration.TailwindPipeline.Register(context, inputs);

        // 项目级共享样式（<AwAUIGlobalStylesheet>）：生成 AwAUIGlobalStyles 并在模块初始化时登记
        GlobalStylesPipeline.Register(context);
    }

    /// <summary>组件样式文件：<c>X.awaui.css</c>（作用域）或 <c>X.awaui.global.css</c>（全局）。</summary>
    internal static bool IsComponentStylePath(string path) =>
        path.EndsWith(".awaui.css", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".awaui.global.css", StringComparison.OrdinalIgnoreCase);

    internal static string NormalizePath(string path) => GlobalImports.CanonicalizePath(path);

    /// <summary>为 <paramref name="markupPath"/> 找到同名的作用域 / 全局样式文件内容。</summary>
    internal static (string? Scoped, string? Global) ComponentStylesFor(
        string markupPath, ImmutableArray<(string Path, string Text)> styles)
    {
        string path = NormalizePath(markupPath);
        string? scoped = null, global = null;
        foreach (var style in styles)
        {
            if (scoped is null
                && string.Equals(style.Path, path + ".css", StringComparison.OrdinalIgnoreCase))
            {
                scoped = style.Text;
                continue;
            }
            if (global is null
                && string.Equals(style.Path, path + ".global.css", StringComparison.OrdinalIgnoreCase))
                global = style.Text;
        }
        return (scoped, global);
    }

    static ProjectSettings ReadSettings(AnalyzerConfigOptions options, string assemblyName)
    {
        options.TryGetValue("build_property.RootNamespace", out var root);
        options.TryGetValue("build_property.ProjectDir", out var dir);
        options.TryGetValue("build_property.AwAUIMarkupNamespaces", out var namespaces);
        options.TryGetValue("build_property.AwAUIMarkupBuiltInNamespaces", out var builtIns);
        options.TryGetValue("build_property.AwAUICssMinify", out var minifyCss);
        options.TryGetValue("build_property.AwAUIDirectBindings", out var directBindings);
        options.TryGetValue("build_property.AwAUIHotReloadHooks", out var hotReloadHooks);
        options.TryGetValue("build_property.AwAUIHoistStaticSubtrees", out var hoistStaticSubtrees);
        options.TryGetValue("build_property.Configuration", out var configuration);
        if (string.IsNullOrWhiteSpace(root)) root = assemblyName;
        bool minify = !string.Equals(minifyCss?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        bool direct = string.Equals(directBindings?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        bool hrHooks = !string.IsNullOrWhiteSpace(hotReloadHooks)
            ? string.Equals(hotReloadHooks!.Trim(), "true", StringComparison.OrdinalIgnoreCase)
            : string.Equals(configuration?.Trim(), "Debug", StringComparison.OrdinalIgnoreCase);
        bool hoistStatic = !string.Equals(hoistStaticSubtrees?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
        return new ProjectSettings(MarkupDeclarations.SanitizeNamespace(root!.Trim()), string.IsNullOrWhiteSpace(dir) ? null : dir,
            ParseNamespaces(namespaces), ParseBuiltInNamespaces(builtIns), minify, direct, hrHooks, hoistStatic);
    }

    /// <summary>
    /// <c>AwAUIMarkupBuiltInNamespaces</c>：替换框架内置标签命名空间（默认 <see cref="CSharpEmitter.SystemNamespaces"/>）。
    /// 未设置时返回 null（沿用默认值）；设为 <c>none</c> 时返回空列表（禁用内置查找）；否则按分号或逗号解析。
    /// </summary>
    internal static EquatableArray<string>? ParseBuiltInNamespaces(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string trimmed = value!.Trim();
        if (string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase)) return EquatableArray<string>.Empty;
        return ParseNamespaces(trimmed);
    }

    /// <summary><c>AwAUIMarkupNamespaces</c>：分号或逗号分隔的命名空间列表；空项与首尾空白被丢弃。</summary>
    internal static EquatableArray<string> ParseNamespaces(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return EquatableArray<string>.Empty;
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in value!.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string ns = part.Trim();
            if (ns.Length == 0 || !seen.Add(ns)) continue;
            list.Add(ns);
        }
        return new EquatableArray<string>(list);
    }

    // ------------------------------------------------------------ 生成阶段

    static void Produce(SourceProductionContext spc, ResolvedFile file)
    {
        var compilation = Compile(file);
        var decl = file.Declaration;
        var source = compilation.Analysis.Tree.Source;
        bool invalidClassName = false;
        foreach (var d in compilation.Diagnostics)
        {
            spc.CancellationToken.ThrowIfCancellationRequested();
            spc.ReportDiagnostic(ToRoslyn(d, source, decl.Input.Path));
            if (d.Code == Compiler.DiagnosticCodes.InvalidClassName) invalidClassName = true;
        }
        // 文件名不是合法类名（AW4011）：生成的类声明无法解析，只会带来一串指向生成文件的语法错误，所以只报告 AW4011
        if (!invalidClassName)
            spc.AddSource(file.HintName, RoslynSourceText.From(compilation.GeneratedCode, Encoding.UTF8));
    }

    internal static MarkupCompilation Compile(ResolvedFile file)
    {
        var decl = file.Declaration;
        var options = new CSharpEmitOptions
        {
            Namespace = decl.Input.DefaultNamespace,
            ClassName = decl.ClassName,
            LineDirectivePath = decl.Input.Path,
            ComponentSourcePath = decl.Input.RelativePath,
            Catalog = new ResolvedCatalog(file.Tags),
            ClassInfo = file.ClassInfo,
            Imports = decl.Input.GlobalUsings,
            EmitNullableRestore = file.NullableDirective,
            ScopedStyleSheet = decl.Input.ScopedCss,
            GlobalStyleSheet = decl.Input.GlobalCss,
            MinifyCss = decl.Input.MinifyCss,
            DirectBindings = decl.Input.DirectBindings,
            EmitHotReloadHooks = file.EmitHotReloadHooks,
            HoistStaticSubtrees = decl.Input.HoistStaticSubtrees,
        };
        return MarkupCompiler.Compile(decl.Input.Text, decl.Input.Path, options);
    }

    internal static Diagnostic ToRoslyn(MarkupDiagnostic d, Compiler.SourceText source, string path)
    {
        int start = Math.Min(d.Span.Start, source.Length);
        int end = Math.Min(d.Span.End, source.Length);
        var s = source.GetLinePosition(start);
        var e = source.GetLinePosition(end);
        var location = Location.Create(path, new RoslynTextSpan(start, end - start),
            new LinePositionSpan(new LinePosition(s.Line - 1, s.Column - 1), new LinePosition(e.Line - 1, e.Column - 1)));
        var descriptor = MarkupDiagnosticDescriptors.For(d.Code);
        var severity = d.Severity == MarkupSeverity.Error ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning;
        return Diagnostic.Create(descriptor, location, severity, additionalLocations: null, properties: null, d.Message);
    }
}

/// <summary>标记编译器诊断（AW4001–AW4013，design/17）对应的 Roslyn 描述符。</summary>
internal static class MarkupDiagnosticDescriptors
{
    const string Category = "AwAUI.Markup";

    static readonly DiagnosticDescriptor UnclosedTag = Create("AW4001", "标签未闭合或结束标签不匹配", DiagnosticSeverity.Error);
    static readonly DiagnosticDescriptor UnknownElement = Create("AW4002", "未知的内建元素", DiagnosticSeverity.Error);
    static readonly DiagnosticDescriptor UnknownAttribute = Create("AW4003", "内建元素上的未知属性", DiagnosticSeverity.Error);
    static readonly DiagnosticDescriptor InvalidAttributeValue = Create("AW4004", "属性值无法转换为目标类型", DiagnosticSeverity.Error);
    static readonly DiagnosticDescriptor DuplicateAttribute = Create("AW4005", "重复的属性", DiagnosticSeverity.Error);
    static readonly DiagnosticDescriptor UnbalancedDelimiter = Create("AW4006", "表达式或代码块定界符不配对", DiagnosticSeverity.Error);
    static readonly DiagnosticDescriptor InvalidDirective = Create("AW4007", "未知指令或指令位置错误", DiagnosticSeverity.Error);
    static readonly DiagnosticDescriptor MissingKeyInLoop = Create("AW4008", "循环内的元素或组件缺少 @key", DiagnosticSeverity.Warning);
    static readonly DiagnosticDescriptor InvalidBind = Create("AW4009", "@bind 目标不支持或与显式的值/事件属性冲突", DiagnosticSeverity.Error);
    static readonly DiagnosticDescriptor InvalidStyleBlock = Create("AW4010", "样式块问题", DiagnosticSeverity.Error);
    static readonly DiagnosticDescriptor InvalidClassName = Create("AW4011", "文件名不是合法的 C# 类名", DiagnosticSeverity.Error);
    static readonly DiagnosticDescriptor NotSupportedByRuntime = Create("AW4012", "运行时尚未支持", DiagnosticSeverity.Warning);
    static readonly DiagnosticDescriptor IncompleteMemberAccess = Create("AW4013", "不完整的成员访问", DiagnosticSeverity.Error);

    static DiagnosticDescriptor Create(string id, string title, DiagnosticSeverity severity) =>
        new(id, title, "{0}", Category, severity, isEnabledByDefault: true);

    public static DiagnosticDescriptor For(string code) => code switch
    {
        "AW4001" => UnclosedTag,
        "AW4002" => UnknownElement,
        "AW4003" => UnknownAttribute,
        "AW4004" => InvalidAttributeValue,
        "AW4005" => DuplicateAttribute,
        "AW4006" => UnbalancedDelimiter,
        "AW4007" => InvalidDirective,
        "AW4008" => MissingKeyInLoop,
        "AW4009" => InvalidBind,
        "AW4010" => InvalidStyleBlock,
        "AW4011" => InvalidClassName,
        "AW4013" => IncompleteMemberAccess,
        _ => NotSupportedByRuntime,
    };

    public static ImmutableArray<DiagnosticDescriptor> All => ImmutableArray.Create(
        UnclosedTag, UnknownElement, UnknownAttribute, InvalidAttributeValue, DuplicateAttribute, UnbalancedDelimiter,
        InvalidDirective, MissingKeyInLoop, InvalidBind, InvalidStyleBlock, InvalidClassName, NotSupportedByRuntime,
        IncompleteMemberAccess);
}
