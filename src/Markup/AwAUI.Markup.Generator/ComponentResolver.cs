using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using AwAUI.Markup.Compiler.Analysis;
using AwAUI.Markup.Compiler.CodeGen;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AwAUI.Markup.Generator;

/// <summary>
/// 解析阶段（design/17「组件信息从哪里来」）：把全部 <c>.awaui</c> 的类骨架加入一份临时编译，
/// 在其中解析组件标签、本组件的 Props 与胶水信息、<c>@bind</c> 目标的类型。只读取符号，不报告诊断（类型错误交给最终的 C# 编译）。
/// </summary>
internal static class ComponentResolver
{
    /// <summary>骨架类中的探针方法：在它的方法体内做 <c>@bind</c> 目标的推测绑定。</summary>
    public const string ProbeMethod = "__AwAUIMarkupBindProbe";

    static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    static readonly SymbolDisplayFormat NameFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithGenericsOptions(SymbolDisplayGenericsOptions.None)
        .WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted)
        .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    public static ImmutableArray<ResolvedFile> Resolve(ImmutableArray<FileDeclaration> files, Compilation compilation,
        CSharpParseOptions? parseOptions, CancellationToken ct)
    {
        if (files.IsDefaultOrEmpty) return ImmutableArray<ResolvedFile>.Empty;
        var options = parseOptions ?? CSharpParseOptions.Default;
        bool nullable = options.LanguageVersion >= LanguageVersion.CSharp8;
        bool supportsHotReloadHooks = HotReloadFeatureDetection.SupportsHotReloadHooks(compilation);

        var baseComponentSymbol = compilation.GetTypeByMetadataName("AwAUI.UI.Component");
        var hasCodeBehind = new bool[files.Length];
        var omitBaseType = new bool[files.Length];
        var trees = new SyntaxTree[files.Length];
        for (int i = 0; i < files.Length; i++)
        {
            var f = files[i];
            var existing = compilation.GetTypeByMetadataName(f.MetadataName);
            if (existing is not null && existing.DeclaringSyntaxReferences.Length > 0)
            {
                hasCodeBehind[i] = true;
                if (!f.HasInherits && baseComponentSymbol is not null && existing.BaseType is { } bt && DerivesFromOrIs(bt, baseComponentSymbol))
                    omitBaseType[i] = true;
            }
            string skeletonText = omitBaseType[i] ? StripDefaultBaseFromSkeleton(f.Skeleton) : f.Skeleton;
            trees[i] = CSharpSyntaxTree.ParseText(skeletonText, options, path: f.Input.Path + ".skeleton.cs", cancellationToken: ct);
        }
        var withSkeletons = compilation.AddSyntaxTrees(trees);
        var (globalUsings, globalStaticUsings) = GlobalUsingsOf(compilation);
        var known = new Known(withSkeletons, globalUsings, globalStaticUsings);
        var awauiTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in files) awauiTypes.Add(f.MetadataName);

        var result = ImmutableArray.CreateBuilder<ResolvedFile>(files.Length);
        // 提示名必须在生成器内唯一（重复时 AddSource 抛异常，整个生成器的输出都会丢失）：
        // 项目目录之外的同名链接文件、重复加入的 AdditionalFiles 都会得到相同的相对路径，这里按出现顺序加序号
        var hintNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < files.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var f = files[i];
            var ownerSymbol = withSkeletons.GetTypeByMetadataName(f.MetadataName);
            var tags = new List<ResolvedTag>(f.ComponentTags.Count);
            Dictionary<string, INamedTypeSymbol>? resolvedTagTypes = null;
            foreach (var tag in f.ComponentTags)
            {
                var type = ResolveTagType(tag, f, withSkeletons, known);
                if (type is not null)
                {
                    (resolvedTagTypes ??= new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal))[tag] = type;
                    tags.Add(new ResolvedTag(tag, Describe(type, known)));
                }
                else
                {
                    tags.Add(new ResolvedTag(tag, ResolveHelperMethod(tag, f, ownerSymbol, withSkeletons, known)));
                }
            }
            var classInfo = ClassInfo(f, trees[i], withSkeletons, known, awauiTypes, resolvedTagTypes, hasCodeBehind[i], omitBaseType[i], ct);
            string hint = MarkupSourceGenerator.HintName(f.Input.RelativePath);
            for (int n = 2; !hintNames.Add(hint); n++)
                hint = MarkupSourceGenerator.HintName(f.Input.RelativePath, n);
            bool emitHr = f.Input.HotReloadHooks && supportsHotReloadHooks;
            result.Add(new ResolvedFile(f, new EquatableArray<ResolvedTag>(tags), classInfo, nullable, hint, emitHr));
        }
        return result.MoveToImmutable();
    }

    /// <summary>运行时中用到的类型。</summary>
    sealed class Known
    {
        public Known(Compilation c, ImmutableArray<string> globalUsings, ImmutableArray<string> globalStaticUsings)
        {
            GlobalUsings = globalUsings;
            GlobalStaticUsings = globalStaticUsings;
            Node = c.GetTypeByMetadataName("AwAUI.UI.Node");
            Component = c.GetTypeByMetadataName("AwAUI.UI.Component");
            ElementNode = c.GetTypeByMetadataName("AwAUI.UI.ElementNode");
            NodeList = c.GetTypeByMetadataName("AwAUI.UI.NodeList");
            Fragment = c.GetTypeByMetadataName("AwAUI.UI.Fragment");
            ClassValue = c.GetTypeByMetadataName("AwAUI.UI.ClassValue");
            StyleValue = c.GetTypeByMetadataName("AwAUI.UI.StyleValue");
            State = c.GetTypeByMetadataName("AwAUI.UI.State`1");
            Computed = c.GetTypeByMetadataName("AwAUI.UI.Computed`1");
            Ref = c.GetTypeByMetadataName("AwAUI.UI.Ref`1");
            AttributeDictionary = c.GetTypeByMetadataName("AwAUI.UI.AttributeDictionary");
            CaptureUnmatched = c.GetTypeByMetadataName("AwAUI.UI.CaptureUnmatchedAttributesAttribute");
            IEnumerableT = c.GetTypeByMetadataName("System.Collections.Generic.IEnumerable`1");
            IReadOnlyListT = c.GetTypeByMetadataName("System.Collections.Generic.IReadOnlyList`1");
            IReadOnlyCollectionT = c.GetTypeByMetadataName("System.Collections.Generic.IReadOnlyCollection`1");
            ReadOnlySpanT = c.GetTypeByMetadataName("System.ReadOnlySpan`1");
        }

        public INamedTypeSymbol? Node { get; }
        public INamedTypeSymbol? Component { get; }
        public INamedTypeSymbol? ElementNode { get; }
        public INamedTypeSymbol? NodeList { get; }
        public INamedTypeSymbol? Fragment { get; }
        public INamedTypeSymbol? ClassValue { get; }
        public INamedTypeSymbol? StyleValue { get; }
        public INamedTypeSymbol? State { get; }
        public INamedTypeSymbol? Computed { get; }
        public INamedTypeSymbol? Ref { get; }
        public INamedTypeSymbol? AttributeDictionary { get; }
        public INamedTypeSymbol? CaptureUnmatched { get; }
        public INamedTypeSymbol? IEnumerableT { get; }
        public INamedTypeSymbol? IReadOnlyListT { get; }
        public INamedTypeSymbol? IReadOnlyCollectionT { get; }
        public INamedTypeSymbol? ReadOnlySpanT { get; }

        /// <summary>项目里的 <c>global using</c>（SDK 隐式 using 与手写的全局 using），按出现顺序。</summary>
        public ImmutableArray<string> GlobalUsings { get; }

        /// <summary>项目里的 <c>global using static</c> 类型名，按出现顺序。</summary>
        public ImmutableArray<string> GlobalStaticUsings { get; }
    }

    static readonly ConditionalWeakTable<Compilation, GlobalUsingsInfo> s_globalUsings = new();

    sealed class GlobalUsingsInfo
    {
        public GlobalUsingsInfo(ImmutableArray<string> names, ImmutableArray<string> staticNames)
        {
            Names = names;
            StaticNames = staticNames;
        }

        public ImmutableArray<string> Names { get; }
        public ImmutableArray<string> StaticNames { get; }
    }

    /// <summary>
    /// 收集项目级全局导入（<c>&lt;Using Include="..." /&gt;</c> 生成的 <c>global using</c> 或手写的全局 using 语句，含 <c>global using static</c>）。
    /// 生成的 C# 与项目在同一编译中，本来就能看到这些 using，这里只是把它们加入标签解析的候选。
    /// </summary>
    static (ImmutableArray<string> Names, ImmutableArray<string> StaticNames) GlobalUsingsOf(Compilation compilation)
    {
        var info = s_globalUsings.GetValue(compilation, static c => CollectGlobalUsings(c));
        return (info.Names, info.StaticNames);
    }

    static GlobalUsingsInfo CollectGlobalUsings(Compilation compilation)
    {
        const string GlobalPrefix = "global::";
        var usings = new List<string>();
        var staticUsings = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var seenStatic = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees)
        {
            // 只解析根节点：global using 不能出现在命名空间内
            if (tree.GetRoot() is not CompilationUnitSyntax root) continue;
            foreach (var directive in root.Usings)
            {
                if (!directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword)) continue;
                if (directive.Alias is not null) continue;
                string? name = directive.Name?.ToString();
                if (string.IsNullOrEmpty(name)) continue;
                if (name!.StartsWith(GlobalPrefix, StringComparison.Ordinal)) name = name.Substring(GlobalPrefix.Length);
                if (directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword))
                {
                    if (seenStatic.Add(name)) staticUsings.Add(name);
                }
                else
                {
                    if (seen.Add(name)) usings.Add(name);
                }
            }
        }
        return new GlobalUsingsInfo(
            usings.Count == 0 ? ImmutableArray<string>.Empty : usings.ToImmutableArray(),
            staticUsings.Count == 0 ? ImmutableArray<string>.Empty : staticUsings.ToImmutableArray());
    }

    // ------------------------------------------------------------ 组件标签

    /// <summary>
    /// 按 C# 的名称查找顺序解析标签：当前命名空间 → 文件与 <c>_Imports.awaui</c> 的 using → 项目级 <c>global using</c>
    /// → 项目配置的额外命名空间（<c>AwAUIMarkupNamespaces</c>）→ 框架内置命名空间（<c>AwAUIMarkupBuiltInNamespaces</c>，
    /// 默认为 <see cref="CSharpEmitter.SystemNamespaces"/>）
    /// → 默认导入 → 外层命名空间 → 全局；带点的标签另外按全名查找。
    /// 只接受派生自 <c>AwAUI.UI.Node</c> 的类型。
    /// 内置命名空间插在用户 using 之后：显式 <c>@using</c> 与项目级全局 using 优先，其次是 <c>AwAUI.Controls</c>，最后才默认导入的
    /// <c>AwAUI.UI</c>。编译中没有引用相应程序集时（如只引用 AwAUI.UI 的测试）这些候选自然落空。
    /// </summary>
    static INamedTypeSymbol? ResolveTagType(string tag, FileDeclaration f, Compilation c, Known known)
    {
        if (known.Node is null) return null;
        var candidates = new List<string>();
        if (tag.IndexOf('.') >= 0) candidates.Add(tag);
        string ns = f.Namespace;
        if (ns.Length > 0) candidates.Add(ns + "." + tag);
        int explicitCount = Math.Max(0, Math.Min(f.ExplicitUsingCount, f.Usings.Count));
        for (int i = 0; i <= f.Usings.Count; i++)
        {
            if (i == explicitCount && tag.IndexOf('.') < 0)
            {
                foreach (var global in known.GlobalUsings) candidates.Add(global + "." + tag);
                // 项目配置的额外命名空间（AwAUIMarkupNamespaces）优先于框架内置命名空间
                foreach (var configured in f.Input.TagNamespaces) candidates.Add(configured + "." + tag);
                foreach (var system in f.Input.BuiltInNamespaces) candidates.Add(system + "." + tag);
            }
            if (i < f.Usings.Count) candidates.Add(f.Usings[i] + "." + tag);
        }
        for (int dot = ns.LastIndexOf('.'); dot > 0; dot = ns.LastIndexOf('.', dot - 1))
            candidates.Add(ns.Substring(0, dot) + "." + tag);
        candidates.Add(tag);
        foreach (var name in candidates)
        {
            var type = c.GetTypeByMetadataName(name);
            if (type is null || !DerivesFrom(type, known.Node)) continue;
            return type;
        }
        return null;
    }

    /// <summary>
    /// 当标签未能解析为 <c>AwAUI.UI.Node</c> 派生类型时，按「本组件及基类方法 → <c>@using static</c> / <c>global using static</c>
    /// → 限定静态类方法（如 <c>&lt;Layout.Column&gt;</c>）」解析返回 <c>Node</c> 的辅助方法（Issue #309）。
    /// </summary>
    static ComponentInfo? ResolveHelperMethod(string tag, FileDeclaration f, INamedTypeSymbol? ownerSymbol, Compilation c, Known known)
    {
        if (known.Node is null) return null;
        int tick = tag.IndexOf('`');
        string rawName = tick >= 0 ? tag.Substring(0, tick) : tag;
        int arity = 0;
        if (tick >= 0 && !int.TryParse(tag.Substring(tick + 1), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out arity))
            return null;

        ISymbol within = (ISymbol?)ownerSymbol ?? c.Assembly;
        int lastDot = rawName.LastIndexOf('.');
        if (lastDot > 0)
        {
            string typePart = rawName.Substring(0, lastDot);
            string methodName = rawName.Substring(lastDot + 1);
            var targetType = ResolveAnyType(typePart, f, c, known);
            if (targetType is null) return null;
            var methods = CollectHelperOverloads(targetType, methodName, arity, staticOnly: true, within, c, known);
            if (methods.Count == 0) return null;
            string call = "global::" + targetType.ToDisplayString(NameFormat) + "." + methodName;
            return new ComponentInfo(call, Array.Empty<PropInfo>(), isElement: false, captureUnmatchedProp: null,
                helperMethod: new HelperMethodInfo(call, methods));
        }

        if (ownerSymbol is not null)
        {
            var own = CollectHelperOverloads(ownerSymbol, rawName, arity, staticOnly: false, within, c, known);
            if (own.Count > 0)
            {
                return new ComponentInfo(rawName, Array.Empty<PropInfo>(), isElement: false, captureUnmatchedProp: null,
                    helperMethod: new HelperMethodInfo(rawName, own));
            }
        }

        var staticCandidates = new List<string>(f.StaticUsings.Count + known.GlobalStaticUsings.Length);
        foreach (var s in f.StaticUsings) staticCandidates.Add(s);
        foreach (var s in known.GlobalStaticUsings) staticCandidates.Add(s);
        var seenTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var rawStatic in staticCandidates)
        {
            string typeName = CSharpEmitter.StripGlobalPrefix(rawStatic.Trim());
            var staticType = ResolveAnyType(typeName, f, c, known);
            if (staticType is null || !seenTypes.Add(staticType)) continue;
            var methods = CollectHelperOverloads(staticType, rawName, arity, staticOnly: true, within, c, known);
            if (methods.Count > 0)
            {
                string call = "global::" + staticType.ToDisplayString(NameFormat) + "." + rawName;
                return new ComponentInfo(call, Array.Empty<PropInfo>(), isElement: false, captureUnmatchedProp: null,
                    helperMethod: new HelperMethodInfo(call, methods));
            }
        }
        return null;
    }

    static INamedTypeSymbol? ResolveAnyType(string typeName, FileDeclaration f, Compilation c, Known known)
    {
        var candidates = new List<string>();
        if (typeName.IndexOf('.') >= 0) candidates.Add(typeName);
        string ns = f.Namespace;
        if (ns.Length > 0) candidates.Add(ns + "." + typeName);
        int explicitCount = Math.Max(0, Math.Min(f.ExplicitUsingCount, f.Usings.Count));
        for (int i = 0; i <= f.Usings.Count; i++)
        {
            if (i == explicitCount && typeName.IndexOf('.') < 0)
            {
                foreach (var global in known.GlobalUsings) candidates.Add(global + "." + typeName);
                foreach (var configured in f.Input.TagNamespaces) candidates.Add(configured + "." + typeName);
                foreach (var system in f.Input.BuiltInNamespaces) candidates.Add(system + "." + typeName);
            }
            if (i < f.Usings.Count) candidates.Add(f.Usings[i] + "." + typeName);
        }
        for (int dot = ns.LastIndexOf('.'); dot > 0; dot = ns.LastIndexOf('.', dot - 1))
            candidates.Add(ns.Substring(0, dot) + "." + typeName);
        candidates.Add(typeName);
        foreach (var name in candidates)
        {
            var type = c.GetTypeByMetadataName(name);
            if (type is not null) return type;
        }
        return null;
    }

    static List<HelperOverloadInfo> CollectHelperOverloads(
        INamedTypeSymbol type, string methodName, int arity, bool staticOnly, ISymbol within, Compilation c, Known known)
    {
        var overloads = new List<HelperOverloadInfo>();
        var seenSignatures = new HashSet<string>(StringComparer.Ordinal);
        for (var t = type; t is not null; t = t.BaseType)
        {
            foreach (var member in t.GetMembers(methodName))
            {
                if (member is not IMethodSymbol m || m.MethodKind != MethodKind.Ordinary) continue;
                if (staticOnly && !m.IsStatic) continue;
                if (m.TypeParameters.Length != arity) continue;
                if (!c.IsSymbolAccessibleWithin(m, within)) continue;
                if (m.ReturnType is not INamedTypeSymbol ret || !DerivesFromOrIs(ret, known.Node!)) continue;

                var sigKey = new System.Text.StringBuilder();
                var parameters = new List<HelperParamInfo>(m.Parameters.Length);
                bool unsupportedRefKind = false;
                foreach (var p in m.Parameters)
                {
                    if (p.RefKind is RefKind.Out or RefKind.Ref)
                    {
                        unsupportedRefKind = true;
                        break;
                    }
                    var childKind = HelperChildrenKindOf(p.Type, known);
                    var propKind = childKind is HelperChildrenKind.NodeList or HelperChildrenKind.NodeArray or HelperChildrenKind.NodeEnumerable or HelperChildrenKind.Fragment
                        ? PropKind.Slot
                        : KindOf(p.Type, known);
                    string paramType = p.Type.ToDisplayString(TypeFormat);
                    sigKey.Append(p.Name).Append(':').Append(paramType).Append(';');
                    parameters.Add(new HelperParamInfo(p.Name, propKind, paramType, p.HasExplicitDefaultValue, p.IsParams, childKind));
                }
                if (unsupportedRefKind) continue;
                if (!seenSignatures.Add(sigKey.ToString())) continue;

                bool returnsElement = known.ElementNode is not null && DerivesFromOrIs(ret, known.ElementNode);
                bool returnsNullable = m.ReturnNullableAnnotation == NullableAnnotation.Annotated;
                overloads.Add(new HelperOverloadInfo(parameters, returnsElement, returnsNullable));
            }
        }
        return overloads;
    }

    static HelperChildrenKind HelperChildrenKindOf(ITypeSymbol type, Known known)
    {
        if (known.Node is null) return HelperChildrenKind.None;
        if (Is(type, known.NodeList)) return HelperChildrenKind.NodeList;
        if (Is(type, known.Fragment)) return HelperChildrenKind.Fragment;
        if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, known.Node)) return HelperChildrenKind.Node;
        if (type is IArrayTypeSymbol arr && SymbolEqualityComparer.Default.Equals(arr.ElementType.OriginalDefinition, known.Node))
            return HelperChildrenKind.NodeArray;
        if (type is INamedTypeSymbol named && named.TypeArguments.Length == 1
            && SymbolEqualityComparer.Default.Equals(named.TypeArguments[0].OriginalDefinition, known.Node))
        {
            if (Is(named, known.ReadOnlySpanT)) return HelperChildrenKind.NodeArray;
            if (Is(named, known.IEnumerableT) || Is(named, known.IReadOnlyListT) || Is(named, known.IReadOnlyCollectionT))
                return HelperChildrenKind.NodeEnumerable;
        }
        return HelperChildrenKind.None;
    }

    static ComponentInfo Describe(INamedTypeSymbol type, Known known)
    {
        var props = new List<PropInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var t = type; t is not null && !SymbolEqualityComparer.Default.Equals(t, known.Node); t = t.BaseType)
        {
            foreach (var m in t.GetMembers())
            {
                if (m is not IPropertySymbol p || p.IsStatic || p.IsIndexer || p.DeclaredAccessibility != Accessibility.Public) continue;
                if (p.SetMethod is null || p.SetMethod.DeclaredAccessibility != Accessibility.Public) continue;
                if (!seen.Add(p.Name)) continue;
                props.Add(new PropInfo(p.Name, KindOf(p.Type, known), p.Type.ToDisplayString(TypeFormat)));
            }
        }
        bool isElement = known.ElementNode is not null && DerivesFrom(type, known.ElementNode);
        return new ComponentInfo(type.ToDisplayString(NameFormat), props, isElement, isElement ? null : CaptureProp(type, known));
    }

    /// <summary>
    /// 标了 <c>[CaptureUnmatchedAttributes]</c>、类型为 <c>AttributeDictionary</c> 的可写 Prop（相当于 Blazor 的 CaptureUnmatchedValues）：
    /// 最派生的类型优先，同一类型中按名称序数排序取第一个；特性按继承查找（重写的属性也算）。
    /// </summary>
    static string? CaptureProp(INamedTypeSymbol type, Known known)
    {
        if (known.CaptureUnmatched is null || known.AttributeDictionary is null) return null;
        for (var t = type; t is not null && !SymbolEqualityComparer.Default.Equals(t, known.Node); t = t.BaseType)
        {
            string? found = null;
            foreach (var m in t.GetMembers())
            {
                if (m is not IPropertySymbol p || p.IsStatic || p.IsIndexer || p.DeclaredAccessibility != Accessibility.Public) continue;
                if (p.SetMethod is null || p.SetMethod.DeclaredAccessibility != Accessibility.Public) continue;
                if (!Is(p.Type, known.AttributeDictionary) || !HasCaptureAttribute(p, known.CaptureUnmatched)) continue;
                if (found is null || string.CompareOrdinal(p.Name, found) < 0) found = p.Name;
            }
            if (found is not null) return found;
        }
        return null;
    }

    static bool HasCaptureAttribute(IPropertySymbol p, INamedTypeSymbol attribute)
    {
        for (var q = p; q is not null; q = q.OverriddenProperty)
            foreach (var a in q.GetAttributes())
                if (SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute)) return true;
        return false;
    }

    static PropKind KindOf(ITypeSymbol type, Known known)
    {
        if (type.SpecialType == SpecialType.System_String) return PropKind.String;
        if (type.SpecialType == SpecialType.System_Boolean) return PropKind.Bool;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n
            && n.TypeArguments[0].SpecialType == SpecialType.System_Boolean) return PropKind.Bool;
        if (Is(type, known.ClassValue) || Is(type, known.StyleValue)) return PropKind.String;
        if (Is(type, known.NodeList)) return PropKind.Slot;
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { } invoke })
        {
            if (invoke.Parameters.Length == 1 && known.Node is not null && invoke.ReturnType is INamedTypeSymbol r && DerivesFromOrIs(r, known.Node))
                return PropKind.Template;
            return PropKind.Delegate;
        }
        return PropKind.Other;
    }

    // ------------------------------------------------------------ 本组件

    static string StripDefaultBaseFromSkeleton(string skeleton)
    {
        string needle = " : " + CSharpEmitter.DefaultBase;
        int idx = skeleton.IndexOf(needle, StringComparison.Ordinal);
        if (idx < 0) return skeleton;
        int after = idx + needle.Length;
        if (after < skeleton.Length && skeleton[after] == ',')
            return skeleton.Substring(0, idx) + " :" + skeleton.Substring(after + 1);
        return skeleton.Substring(0, idx) + skeleton.Substring(after);
    }

    static ComponentClassInfo? ClassInfo(FileDeclaration f, SyntaxTree skeleton, Compilation c, Known known, HashSet<string> awauiTypes,
        Dictionary<string, INamedTypeSymbol>? resolvedTagTypes, bool omitAccessibility, bool omitBaseType, CancellationToken ct)
    {
        var symbol = c.GetTypeByMetadataName(f.MetadataName);
        if (symbol is null || known.Component is null) return null;

        var props = new List<ComponentPropDeclaration>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        bool alwaysRebuild = AwAUI.CodeGen.IComponentSymbolContract.HasAlwaysRebuildAttribute(symbol);
        AddProps(symbol, props, names);
        bool baseHasGlue = false;
        for (var b = symbol.BaseType; b is not null && !SymbolEqualityComparer.Default.Equals(b.OriginalDefinition, known.Component); b = b.BaseType)
        {
            if (HasGlue(b, awauiTypes, ct))
            {
                baseHasGlue = true;
                break;
            }
            if (AwAUI.CodeGen.IComponentSymbolContract.HasAlwaysRebuildAttribute(b)) alwaysRebuild = true;
            AddProps(b, props, names);
        }
        var declared = DeclaredGlue(symbol);

        // @bind 目标与组件实例 @ref 站点：在骨架的探针方法体内推测绑定
        var stateTargets = new List<string>();
        var componentRefTargets = new List<string>();
        bool needBindProbe = f.BindTargets.Count > 0 && known.State is not null;
        bool needRefProbe = f.ComponentRefTargets.Count > 0 && known.Ref is not null && resolvedTagTypes is not null;
        if (needBindProbe || needRefProbe)
        {
            var model = c.GetSemanticModel(skeleton);
            var probe = skeleton.GetRoot(ct).DescendantNodes().OfType<MethodDeclarationSyntax>()
                .FirstOrDefault(m => m.Identifier.ValueText == ProbeMethod);
            if (probe?.Body is { } body)
            {
                int position = body.OpenBraceToken.Span.End;
                if (needBindProbe)
                {
                    foreach (var target in f.BindTargets)
                    {
                        var expr = SyntaxFactory.ParseExpression(target);
                        var type = model.GetSpeculativeTypeInfo(position, expr, SpeculativeBindingOption.BindAsExpression).Type;
                        if (type is INamedTypeSymbol named && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, known.State))
                            stateTargets.Add(target);
                    }
                }
                if (needRefProbe)
                {
                    foreach (var site in f.ComponentRefTargets)
                    {
                        int sep = site.IndexOf('\0');
                        if (sep <= 0) continue;
                        string tagKey = site.Substring(0, sep);
                        string refExpr = site.Substring(sep + 1);
                        if (!resolvedTagTypes!.TryGetValue(tagKey, out var compType)) continue;
                        if (known.ElementNode is not null && DerivesFrom(compType, known.ElementNode)) continue;
                        var refProp = FindWritablePublicProp(compType, "Ref", known.Node!);
                        if (refProp is null) continue; // 无自带 Ref 属性的组件默认已走 Component.SetRef
                        var expr = SyntaxFactory.ParseExpression(refExpr);
                        var exprType = model.GetSpeculativeTypeInfo(position, expr, SpeculativeBindingOption.BindAsExpression).Type;
                        if (exprType is not INamedTypeSymbol named || !SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, known.Ref))
                            continue;
                        if (c.ClassifyCommonConversion(exprType, refProp.Type).IsImplicit) continue;
                        if (IsAssignableToComponentRef(compType, named.TypeArguments[0]))
                            componentRefTargets.Add(site);
                    }
                }
            }
        }

        return new ComponentClassInfo(props, baseHasGlue,
            (declared & 1) != 0, (declared & 2) != 0, (declared & 4) != 0, stateTargets, ReactiveMembers(symbol, known), alwaysRebuild, symbol.IsSealed, componentRefTargets,
            omitAccessibility, omitBaseType);
    }

    static IPropertySymbol? FindWritablePublicProp(INamedTypeSymbol type, string propName, INamedTypeSymbol stopAt)
    {
        for (var t = type; t is not null && !SymbolEqualityComparer.Default.Equals(t, stopAt); t = t.BaseType)
        {
            foreach (var m in t.GetMembers(propName))
            {
                if (m is IPropertySymbol p && !p.IsStatic && !p.IsIndexer
                    && p.DeclaredAccessibility == Accessibility.Public
                    && p.SetMethod is { DeclaredAccessibility: Accessibility.Public })
                    return p;
            }
        }
        return null;
    }

    /// <summary>组件类型 <paramref name="compType"/>（含开放泛型定义）的实例能否赋给 <c>Ref&lt;target&gt;</c>。</summary>
    static bool IsAssignableToComponentRef(INamedTypeSymbol compType, ITypeSymbol target)
    {
        if (target is not INamedTypeSymbol namedTarget) return false;
        var targetDef = namedTarget.OriginalDefinition;
        for (var t = compType; t is not null; t = t.BaseType)
            if (SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, targetDef)) return true;
        foreach (var iface in compType.AllInterfaces)
            if (SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, targetDef)) return true;
        return false;
    }

    /// <summary>本类及其组件基类链上类型为 State&lt;T&gt; / Computed&lt;T&gt; 的实例字段与属性（按名称排序，保证增量生成的缓存稳定）。</summary>
    static List<string> ReactiveMembers(INamedTypeSymbol symbol, Known known)
    {
        var result = new List<string>();
        if (known.State is null && known.Computed is null) return result;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var t = symbol; t is not null && !SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, known.Component); t = t.BaseType)
        {
            foreach (var m in t.GetMembers())
            {
                if (m.IsStatic || m.IsImplicitlyDeclared) continue;
                var type = m switch
                {
                    IFieldSymbol f => f.Type,
                    IPropertySymbol p when !p.IsIndexer => p.Type,
                    _ => null,
                };
                if (type is not INamedTypeSymbol named) continue;
                var def = named.OriginalDefinition;
                if (!SymbolEqualityComparer.Default.Equals(def, known.State) && !SymbolEqualityComparer.Default.Equals(def, known.Computed)) continue;
                if (seen.Add(m.Name)) result.Add(m.Name);
            }
        }
        result.Sort(StringComparer.Ordinal);
        return result;
    }

    /// <summary>与 C# 胶水生成器共享的 Props 规则（design/12，<see cref="AwAUI.CodeGen.IComponentSymbolContract"/>）。</summary>
    static void AddProps(INamedTypeSymbol type, List<ComponentPropDeclaration> props, HashSet<string> names)
    {
        foreach (var m in type.GetMembers())
        {
            if (!AwAUI.CodeGen.IComponentSymbolContract.TryGetComponentProp(m, out var p, out bool isInitOnly)) continue;
            if (!names.Add(p.Name)) continue;
            props.Add(new ComponentPropDeclaration(p.Name, p.Type.ToDisplayString(TypeFormat), isInitOnly, AwAUI.CodeGen.IComponentSymbolContract.HasPropIgnoreAttribute(p)));
        }
    }

    /// <summary>位标志：1 = PropsEqual、2 = AdoptProps、4 = CanAdoptProps。</summary>
    static int DeclaredGlue(INamedTypeSymbol t) => AwAUI.CodeGen.IComponentSymbolContract.GetDeclaredGlueBits(t);

    /// <summary>基类有胶水：手写了胶水方法、是本项目的 .awaui 组件，或是源码中的 partial 类（C# 胶水生成器会处理它）。</summary>
    static bool HasGlue(INamedTypeSymbol b, HashSet<string> awauiTypes, CancellationToken ct)
    {
        var def = b.OriginalDefinition;
        return DeclaredGlue(def) != 0
            || awauiTypes.Contains(MetadataName(def))
            || AwAUI.CodeGen.IComponentSymbolContract.IsSourcePartialClass(def, ct);
    }

    static string MetadataName(INamedTypeSymbol t)
    {
        var ns = t.ContainingNamespace;
        string prefix = ns is null || ns.IsGlobalNamespace ? "" : ns.ToDisplayString() + ".";
        return prefix + t.MetadataName;
    }

    static bool Is(ITypeSymbol type, INamedTypeSymbol? target) =>
        target is not null && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, target);

    static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol baseType)
    {
        for (var b = type.BaseType; b is not null; b = b.BaseType)
            if (SymbolEqualityComparer.Default.Equals(b.OriginalDefinition, baseType)) return true;
        return false;
    }

    static bool DerivesFromOrIs(INamedTypeSymbol type, INamedTypeSymbol baseType) =>
        SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, baseType) || DerivesFrom(type, baseType);
}
