using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using AwAUI.Markup.Compiler.Analysis;
using AwAUI.Markup.Compiler.CodeGen;

namespace AwAUI.Markup.Generator;

/// <summary>按元素值比较的只读数组（增量管线的缓存键需要值相等）。</summary>
internal readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, IReadOnlyList<T> where T : IEquatable<T>
{
    readonly T[]? _items;

    public EquatableArray(T[] items) => _items = items;

    public EquatableArray(IEnumerable<T> items) => _items = new List<T>(items).ToArray();

    public static EquatableArray<T> Empty => new(Array.Empty<T>());

    public int Count => _items?.Length ?? 0;

    public T this[int index] => _items![index];

    public bool Equals(EquatableArray<T> other)
    {
        int n = Count;
        if (n != other.Count) return false;
        for (int i = 0; i < n; i++)
            if (!_items![i].Equals(other._items![i])) return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is EquatableArray<T> o && Equals(o);

    public override int GetHashCode()
    {
        int h = Count;
        if (_items is null) return h;
        foreach (var item in _items) h = h * 31 + (item?.GetHashCode() ?? 0);
        return h;
    }

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)(_items ?? Array.Empty<T>())).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>项目级设置（MSBuild 属性）。</summary>
/// <param name="ProjectDir">项目目录（以分隔符结尾）；未知时为 null。</param>
/// <param name="TagNamespaces">额外的标签命名空间（<c>AwAUIMarkupNamespaces</c>，分号或逗号分隔）：与框架内置命名空间一起在 <c>_Imports.awaui</c> 与项目级 <c>global using</c> 之后解析，用于项目自己的组件库。</param>
/// <param name="BuiltInNamespaces">替换框架内置标签命名空间（<c>AwAUIMarkupBuiltInNamespaces</c>）；null 表示沿用默认的 <see cref="CSharpEmitter.SystemNamespaces"/>，空列表表示禁用内置查找。</param>
/// <param name="MinifyCss">构建期是否自动压缩组件样式（<c>AwAUICssMinify</c>，默认 true）。</param>
/// <param name="DirectBindings">是否生成细粒度直绑（<c>AwAUIDirectBindings</c>，默认 false）。</param>
internal sealed record ProjectSettings(
    string RootNamespace,
    string? ProjectDir,
    EquatableArray<string> TagNamespaces = default,
    EquatableArray<string>? BuiltInNamespaces = null,
    bool MinifyCss = true,
    bool DirectBindings = false,
    bool HotReloadHooks = false,
    bool HoistStaticSubtrees = true);

/// <summary>一个 <c>.awaui</c> 文件的输入：路径、文本与按目录推出的默认命名空间。</summary>
internal sealed record FileInput
{
    public FileInput(string path, string text, string relativePath, string defaultNamespace,
        EquatableArray<string> globalUsings = default, EquatableArray<string> tagNamespaces = default,
        EquatableArray<string>? builtInNamespaces = null, string? scopedCss = null, string? globalCss = null,
        bool minifyCss = true, bool directBindings = false, bool hotReloadHooks = false, bool hoistStaticSubtrees = true)
    {
        Path = path;
        Text = text;
        RelativePath = relativePath;
        DefaultNamespace = defaultNamespace;
        GlobalUsings = globalUsings;
        TagNamespaces = tagNamespaces;
        BuiltInNamespaces = builtInNamespaces ?? new EquatableArray<string>(CSharpEmitter.SystemNamespaces);
        ScopedCss = scopedCss;
        GlobalCss = globalCss;
        MinifyCss = minifyCss;
        DirectBindings = directBindings;
        HotReloadHooks = hotReloadHooks;
        HoistStaticSubtrees = hoistStaticSubtrees;
    }

    /// <summary>完整路径（写入 <c>#line</c>，诊断位置用它）。</summary>
    public string Path { get; }

    public string Text { get; }

    /// <summary>相对项目目录的路径，分隔符为 <c>/</c>（写入 <c>[ComponentSource]</c>）。</summary>
    public string RelativePath { get; }

    /// <summary>项目根命名空间 + 目录（没有 <c>@namespace</c> 时使用）。</summary>
    public string DefaultNamespace { get; }

    /// <summary>
    /// 目录级 <c>_Imports.awaui</c> 提供的 <c>@using</c>（由外向内累积）；写在文件自身的 <c>@using</c> 之后，
    /// 因此文件里的显式 using 优先。相当于 Blazor 的 <c>_Imports.razor</c>。
    /// </summary>
    public EquatableArray<string> GlobalUsings { get; }

    /// <summary>项目级额外的标签命名空间（<c>AwAUIMarkupNamespaces</c>）；排在框架内置命名空间之前。</summary>
    public EquatableArray<string> TagNamespaces { get; }

    /// <summary>框架内置标签命名空间（未配置时为 <see cref="CSharpEmitter.SystemNamespaces"/>；可被项目替换或禁用）。</summary>
    public EquatableArray<string> BuiltInNamespaces { get; }

    /// <summary>同名的 <c>X.awaui.css</c> 的内容（组件唯一的作用域样式）；没有文件时为 null。</summary>
    public string? ScopedCss { get; }

    /// <summary>组件旁的 <c>X.awaui.global.css</c> 的内容（随组件注册的全局样式）；没有文件时为 null。</summary>
    public string? GlobalCss { get; }

    /// <summary>是否在代码生成时压缩本组件的 CSS 文本（<c>AwAUICssMinify</c>，默认 true）。</summary>
    public bool MinifyCss { get; }

    /// <summary>是否生成细粒度直绑（<c>AwAUIDirectBindings</c>，默认 false）。</summary>
    public bool DirectBindings { get; }

    /// <summary>是否生成调试期热替换钩子（<c>AwAUIHotReloadHooks</c>，默认 Debug 配置为 true）。</summary>
    public bool HotReloadHooks { get; }

    /// <summary>是否将纯静态内建子树提升为 <c>static readonly</c> 节点（<c>AwAUIHoistStaticSubtrees</c>，默认 true）。</summary>
    public bool HoistStaticSubtrees { get; }

    public static FileInput Create(string path, string text, ProjectSettings settings,
        EquatableArray<string> globalUsings = default, string? scopedCss = null, string? globalCss = null,
        string? sourceDir = null, string? sourceRootNamespace = null)
    {
        string normalized = GlobalImports.CanonicalizePath(path);
        // 项目目录之外的文件（链接文件）默认只取文件名；若通过 AwAUIMarkupSourceDir 引入则按源目录计算相对路径与子命名空间
        string relative = normalized.Substring(normalized.LastIndexOf('/') + 1);
        string effectiveRoot = settings.RootNamespace;
        bool matchedSourceDir = false;
        if (!string.IsNullOrWhiteSpace(sourceDir))
        {
            string sd = GlobalImports.CanonicalizePath(sourceDir!);
            if (!sd.EndsWith("/", StringComparison.Ordinal)) sd += "/";
            if (normalized.StartsWith(sd, StringComparison.OrdinalIgnoreCase))
            {
                relative = normalized.Substring(sd.Length);
                matchedSourceDir = true;
                if (!string.IsNullOrWhiteSpace(sourceRootNamespace))
                    effectiveRoot = MarkupSourceGenerator.SanitizeNamespace(sourceRootNamespace!.Trim());
            }
        }
        if (!matchedSourceDir && settings.ProjectDir is { Length: > 0 } dir)
        {
            string d = GlobalImports.CanonicalizePath(dir);
            if (!d.EndsWith("/", StringComparison.Ordinal)) d += "/";
            if (normalized.StartsWith(d, StringComparison.OrdinalIgnoreCase)) relative = normalized.Substring(d.Length);
        }
        var ns = new StringBuilder(effectiveRoot);
        string[] segments = relative.Split('/');
        for (int i = 0; i < segments.Length - 1; i++)
        {
            string seg = SanitizeIdentifier(segments[i]);
            if (seg.Length == 0) continue;
            if (ns.Length > 0) ns.Append('.');
            ns.Append(seg);
        }
        return new FileInput(path, text, relative, ns.Length > 0 ? ns.ToString() : "AwAUI.Generated", globalUsings,
            settings.TagNamespaces, settings.BuiltInNamespaces, scopedCss, globalCss, settings.MinifyCss, settings.DirectBindings, settings.HotReloadHooks, settings.HoistStaticSubtrees);
    }

    /// <summary>目录名 → 命名空间段：非法字符替换为 <c>_</c>，数字开头加 <c>_</c>（与 Razor 相同）。</summary>
    internal static string SanitizeIdentifier(string s)
    {
        var sb = new StringBuilder(s.Length + 1);
        foreach (char c in s)
            sb.Append(c == '_' || char.IsLetterOrDigit(c) ? c : '_');
        if (sb.Length > 0 && char.IsDigit(sb[0])) sb.Insert(0, '_');
        return sb.ToString();
    }
}

/// <summary>声明阶段（design/17）：一个文件的类骨架与需要语义解析的内容。只依赖文件文本，按值缓存。</summary>
/// <param name="Namespace">实际命名空间（<c>@namespace</c> 优先）。</param>
/// <param name="Arity"><c>@typeparam</c> 的个数。</param>
/// <param name="Skeleton">只含指令与 <c>@code</c> 成员的类骨架（C#），加入临时编译以便其他文件解析本组件的 Props。</param>
/// <param name="Usings">解析标签时的 using（文件的 @using 与 _Imports.awaui 在前，默认导入在后）。</param>
/// <param name="ExplicitUsingCount"><see cref="Usings"/> 中属于用户的前缀长度（文件的 @using + <c>_Imports.awaui</c>）：框架内置命名空间插在它之后。</param>
internal sealed record FileDeclaration(
    FileInput Input,
    string Namespace,
    string ClassName,
    int Arity,
    string Skeleton,
    EquatableArray<string> Usings,
    int ExplicitUsingCount,
    EquatableArray<string> ComponentTags,
    EquatableArray<string> BindTargets,
    EquatableArray<string> ComponentRefTargets = default,
    bool HasInherits = false,
    EquatableArray<string> StaticUsings = default)
{
    /// <summary>类的元数据名（命名空间 + 类名 + 泛型元数）。</summary>
    public string MetadataName => (Namespace.Length > 0 ? Namespace + "." : "") + ClassName + (Arity > 0 ? "`" + Arity : "");
}

/// <summary>标签 → 组件信息（解析结果；null 表示未找到）。</summary>
internal sealed record ResolvedTag(string Tag, ComponentInfo? Info);

/// <summary>生成阶段的输入：声明 + 语义解析的结果。按值缓存，没有变化的文件不会重新生成。</summary>
/// <param name="NullableDirective">项目语言版本 ≥ C# 8：生成 <c>#nullable restore</c>。</param>
/// <param name="HintName">生成文件的提示名（在本次生成中唯一）。</param>
internal sealed record ResolvedFile(
    FileDeclaration Declaration,
    EquatableArray<ResolvedTag> Tags,
    ComponentClassInfo? ClassInfo,
    bool NullableDirective,
    string HintName,
    bool EmitHotReloadHooks = false);

/// <summary>预先解析好的组件目录：代码生成阶段不再接触 Roslyn。</summary>
internal sealed class ResolvedCatalog : ComponentCatalog
{
    readonly Dictionary<string, ComponentInfo?> _tags = new(StringComparer.Ordinal);

    public ResolvedCatalog(IEnumerable<ResolvedTag> tags)
    {
        foreach (var t in tags) _tags[t.Tag] = t.Info;
    }

    public override ComponentInfo? Resolve(string tagName, ImportScope scope) => _tags.TryGetValue(tagName, out var info) ? info : null;
}
