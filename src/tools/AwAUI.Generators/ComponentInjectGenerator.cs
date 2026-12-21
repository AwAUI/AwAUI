using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using AwAUI.CodeGen;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace AwAUI.Generators;

/// <summary>
/// 纯 C# 依赖注入源生成器（Issue #54）：为派生自 <c>AwAUI.UI.Component</c> 的 partial 类上标记了 <c>[Inject]</c> 的
/// <b>只读 <c>partial</c> 属性</b>生成零反射、零 Props 载体字段、O(1) 代次校验内联访问器实现。
/// <para>
/// 严格仅支持 C# 13+ 只读 <c>partial</c> 属性（例如 <c>[Inject] protected partial ILogger Logger { get; }</c>）；
/// 任何非 <c>partial</c> 属性、含 <c>set</c>/<c>init</c> 访问器的属性、静态属性、索引器或非组件类型均报告 <c>AW1015</c> 编译错误。
/// </para>
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ComponentInjectGenerator : IIncrementalGenerator
{
    const string Category = "AwAUI.Components";

    internal static readonly DiagnosticDescriptor InvalidInjectTarget = new(
        "AW1015",
        "[Inject] 特性目标不受支持",
        "成员 '{0}.{1}' 上的 [Inject] 特性不受支持：{2}",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    static readonly SymbolDisplayFormat TypeFormat = IComponentSymbolContract.PropTypeFormat
        .WithMiscellaneousOptions(
            IComponentSymbolContract.PropTypeFormat.MiscellaneousOptions |
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var results = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax c && HasAnyAttributedProperty(c),
                static (ctx, ct) => Analyze((ClassDeclarationSyntax)ctx.Node, ctx.SemanticModel, ct))
            .Where(static r => r.HasValue);

        context.RegisterSourceOutput(results, static (spc, r) => Produce(spc, r));
    }

    static bool HasAnyAttributedProperty(ClassDeclarationSyntax cls)
    {
        foreach (var m in cls.Members)
        {
            if (m is PropertyDeclarationSyntax p && p.AttributeLists.Count > 0)
                return true;
        }
        return false;
    }

    static void Produce(SourceProductionContext spc, InjectOutcome outcome)
    {
        foreach (var d in outcome.Diagnostics) spc.ReportDiagnostic(d.ToDiagnostic());
        if (outcome.Model is not null && outcome.HintName is not null)
        {
            spc.AddSource(outcome.HintName, SourceText.From(EmitFile(outcome.Model), Encoding.UTF8));
        }
    }

    static InjectOutcome Analyze(ClassDeclarationSyntax decl, SemanticModel model, CancellationToken ct)
    {
        if (model.GetDeclaredSymbol(decl, ct) is not INamedTypeSymbol symbol) return default;

        // partial 类的多个声明只在第一个含特性属性的声明处处理（避免重复输出）
        var refs = symbol.DeclaringSyntaxReferences;
        SyntaxReference? firstOwner = null;
        foreach (var r in refs)
        {
            if (r.GetSyntax(ct) is ClassDeclarationSyntax part && HasAnyAttributedProperty(part))
            {
                firstOwner = r;
                break;
            }
        }
        if (firstOwner is not null && (firstOwner.SyntaxTree != decl.SyntaxTree || firstOwner.Span != decl.Span))
            return default;

        bool isAwauiCodeBehind = false;
        foreach (var r in refs)
        {
            if (r.SyntaxTree.FilePath.EndsWith(".awaui.cs", StringComparison.OrdinalIgnoreCase))
            {
                isAwauiCodeBehind = true;
                break;
            }
        }
        bool isComponent = isAwauiCodeBehind || DerivesFromComponent(symbol);

        var members = new List<InjectMember>();
        var diagnostics = new List<DiagnosticInfo>();
        bool sawAnyInject = false;

        foreach (var member in symbol.GetMembers())
        {
            if (member.IsImplicitlyDeclared) continue;
            if (!IComponentSymbolContract.HasInjectAttribute(member)) continue;
            sawAnyInject = true;

            var loc = member.Locations.FirstOrDefault() ?? decl.Identifier.GetLocation();

            if (!isComponent)
            {
                diagnostics.Add(DiagnosticInfo.Create(InvalidInjectTarget, loc,
                    symbol.Name, member.Name, "[Inject] 只能声明在派生自 AwAUI.UI.Component 的类中"));
                continue;
            }

            if (member is not IPropertySymbol prop)
            {
                diagnostics.Add(DiagnosticInfo.Create(InvalidInjectTarget, loc,
                    symbol.Name, member.Name, "[Inject] 仅支持只读 partial 属性（例如 '[Inject] protected partial IMyService Service { get; }'）"));
                continue;
            }

            if (prop.IsStatic)
            {
                diagnostics.Add(DiagnosticInfo.Create(InvalidInjectTarget, loc,
                    symbol.Name, prop.Name, "[Inject] 不能用于静态属性"));
                continue;
            }

            if (prop.IsIndexer)
            {
                diagnostics.Add(DiagnosticInfo.Create(InvalidInjectTarget, loc,
                    symbol.Name, prop.Name, "[Inject] 不能用于索引器属性"));
                continue;
            }

            if (prop.SetMethod is not null)
            {
                diagnostics.Add(DiagnosticInfo.Create(InvalidInjectTarget, loc,
                    symbol.Name, prop.Name, "[Inject] 仅支持只读 partial 属性，请移除 set/init 访问器（例如 '[Inject] protected partial IMyService Service { get; }'）"));
                continue;
            }

            if (prop.GetMethod is null || !TryGetPartialDefiningDeclaration(prop, ct, out var propDecl))
            {
                diagnostics.Add(DiagnosticInfo.Create(InvalidInjectTarget, loc,
                    symbol.Name, prop.Name, "[Inject] 仅支持只读 partial 属性定义声明（例如 '[Inject] protected partial IMyService Service { get; }'）"));
                continue;
            }

            if (prop.ReturnsByRef || prop.ReturnsByRefReadonly
                || prop.Type.IsRefLikeType
                || prop.Type.TypeKind == TypeKind.Pointer
                || prop.Type.TypeKind == TypeKind.FunctionPointer)
            {
                diagnostics.Add(DiagnosticInfo.Create(InvalidInjectTarget, loc,
                    symbol.Name, prop.Name, "[Inject] 不支持 ref / ref struct / 指针类型"));
                continue;
            }

            string returnType;
            string coreType;
            bool isOptional;
            bool isNullableValueType;

            if (prop.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableStruct)
            {
                isOptional = true;
                isNullableValueType = true;
                coreType = nullableStruct.TypeArguments[0].ToDisplayString(TypeFormat);
                returnType = coreType + "?";
            }
            else if (prop.Type.NullableAnnotation == NullableAnnotation.Annotated)
            {
                isOptional = true;
                isNullableValueType = false;
                coreType = prop.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(TypeFormat);
                returnType = prop.Type.ToDisplayString(TypeFormat);
            }
            else
            {
                isOptional = false;
                isNullableValueType = false;
                coreType = prop.Type.ToDisplayString(TypeFormat);
                returnType = coreType;
            }

            string modifiers = BuildModifiers(prop, propDecl!);
            members.Add(new InjectMember(prop.Name, modifiers, returnType, coreType, isOptional, isNullableValueType));
        }

        if (!sawAnyInject) return default;
        if (members.Count == 0)
            return new InjectOutcome(null, null, diagnostics.ToImmutableArray());

        if (!decl.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            diagnostics.Add(DiagnosticInfo.Create(InvalidInjectTarget, decl.Identifier.GetLocation(),
                symbol.Name, members[0].Name, $"包含 [Inject] 的组件类必须声明为 'partial class {symbol.Name}'"));
            return new InjectOutcome(null, null, diagnostics.ToImmutableArray());
        }

        if (IsInFileLocalType(symbol))
        {
            diagnostics.Add(DiagnosticInfo.Create(InvalidInjectTarget, decl.Identifier.GetLocation(),
                symbol.Name, members[0].Name, "file 局部组件类无法生成 [Inject] partial 属性实现"));
            return new InjectOutcome(null, null, diagnostics.ToImmutableArray());
        }

        var containers = new List<GlueContainingType>();
        for (var outer = symbol.ContainingType; outer is not null; outer = outer.ContainingType)
        {
            var outerDecl = outer.DeclaringSyntaxReferences.Length > 0 ? outer.DeclaringSyntaxReferences[0].GetSyntax(ct) as TypeDeclarationSyntax : null;
            if (outerDecl is null || !outerDecl.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                diagnostics.Add(DiagnosticInfo.Create(InvalidInjectTarget, decl.Identifier.GetLocation(),
                    symbol.Name, members[0].Name, $"嵌套组件的外层类型 '{outer.Name}' 必须声明为 partial"));
                return new InjectOutcome(null, null, diagnostics.ToImmutableArray());
            }
            containers.Insert(0, new GlueContainingType(KeywordOf(outerDecl), outer.Name + TypeParameterList(outer)));
        }

        string? ns = symbol.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() : null;
        var outModel = new InjectModel(ns, containers, symbol.Name, TypeParameterList(symbol), members);
        return new InjectOutcome(outModel, HintName(symbol), diagnostics.ToImmutableArray());
    }

    static bool TryGetPartialDefiningDeclaration(IPropertySymbol prop, CancellationToken ct, out PropertyDeclarationSyntax? defining)
    {
        defining = null;
        foreach (var r in prop.DeclaringSyntaxReferences)
        {
            if (r.GetSyntax(ct) is not PropertyDeclarationSyntax p) continue;
            if (!p.Modifiers.Any(SyntaxKind.PartialKeyword)) continue;
            if (p.ExpressionBody is not null) continue;
            if (p.AccessorList is null || p.AccessorList.Accessors.Count != 1) continue;
            var acc = p.AccessorList.Accessors[0];
            if (!acc.IsKind(SyntaxKind.GetAccessorDeclaration)) continue;
            if (acc.Body is not null || acc.ExpressionBody is not null) continue;
            defining = p;
            return true;
        }
        return false;
    }

    static string BuildModifiers(IPropertySymbol prop, PropertyDeclarationSyntax decl)
    {
        var sb = new StringBuilder();
        sb.Append(prop.DeclaredAccessibility switch
        {
            Accessibility.Public => "public",
            Accessibility.Protected => "protected",
            Accessibility.Internal => "internal",
            Accessibility.ProtectedOrInternal => "protected internal",
            Accessibility.ProtectedAndInternal => "private protected",
            _ => "private",
        });

        if (decl.Modifiers.Any(SyntaxKind.NewKeyword)) sb.Append(" new");
        if (decl.Modifiers.Any(SyntaxKind.SealedKeyword)) sb.Append(" sealed");
        if (decl.Modifiers.Any(SyntaxKind.OverrideKeyword)) sb.Append(" override");
        else if (decl.Modifiers.Any(SyntaxKind.VirtualKeyword)) sb.Append(" virtual");
        sb.Append(" partial");
        return sb.ToString();
    }

    static string EmitFile(InjectModel model)
    {
        var sb = new StringBuilder(512);
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#pragma warning disable 1591");
        sb.AppendLine("#nullable enable");
        if (model.Namespace is not null)
        {
            sb.Append("namespace ").AppendLine(model.Namespace);
            sb.AppendLine("{");
        }
        int indent = model.Namespace is not null ? 1 : 0;
        foreach (var outer in model.ContainingTypes)
        {
            Indent(sb, indent).Append("partial ").Append(outer.Keyword).Append(' ').AppendLine(outer.NameWithTypeParameters);
            Indent(sb, indent).AppendLine("{");
            indent++;
        }
        Indent(sb, indent).Append("partial class ").Append(model.ClassName).AppendLine(model.TypeParameters ?? "");
        Indent(sb, indent).AppendLine("{");
        indent++;

        int count = model.Members.Count;
        for (int i = 0; i < count; i++)
        {
            var m = model.Members[i];
            if (i > 0) sb.AppendLine();
            Indent(sb, indent).Append(m.Modifiers).Append(' ').Append(m.ReturnType).Append(' ').AppendLine(m.Name);
            Indent(sb, indent).AppendLine("{");
            Indent(sb, indent + 1).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
            string call;
            if (count == 1)
            {
                call = m.IsOptional
                    ? (m.IsNullableValueType
                        ? $"this.__GetInjectedSingleOptionalStruct<{m.CoreType}>()"
                        : $"this.__GetInjectedSingleOptional<{m.CoreType}>()")
                    : $"this.__GetInjectedSingleRequired<{m.CoreType}>()";
            }
            else
            {
                call = m.IsOptional
                    ? (m.IsNullableValueType
                        ? $"this.__GetInjectedOptionalStruct<{m.CoreType}>({i}, {count})"
                        : $"this.__GetInjectedOptional<{m.CoreType}>({i}, {count})")
                    : $"this.__GetInjectedRequired<{m.CoreType}>({i}, {count})";
            }
            Indent(sb, indent + 1).Append("get => ").Append(call).AppendLine(";");
            Indent(sb, indent).AppendLine("}");
        }

        indent--;
        Indent(sb, indent).AppendLine("}");
        for (int i = 0; i < model.ContainingTypes.Count; i++)
        {
            indent--;
            Indent(sb, indent).AppendLine("}");
        }
        if (model.Namespace is not null)
            sb.AppendLine("}");
        return sb.ToString();
    }

    static StringBuilder Indent(StringBuilder sb, int level)
    {
        for (int i = 0; i < level; i++) sb.Append("    ");
        return sb;
    }

    static bool IsInFileLocalType(INamedTypeSymbol symbol)
    {
        for (var t = symbol; t is not null; t = t.ContainingType)
            if (t.IsFileLocal) return true;
        return false;
    }

    static bool IsComponent(INamedTypeSymbol t) =>
        t.Name == "Component" && t.ContainingNamespace is { } ns && ns.ToDisplayString() == "AwAUI.UI" && t.TypeArguments.Length == 0;

    static bool DerivesFromComponent(INamedTypeSymbol symbol)
    {
        for (var b = symbol.BaseType; b is not null; b = b.BaseType)
            if (IsComponent(b)) return true;
        return false;
    }

    static string KeywordOf(TypeDeclarationSyntax t) => t switch
    {
        RecordDeclarationSyntax r => r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) ? "record struct" : "record",
        StructDeclarationSyntax => "struct",
        InterfaceDeclarationSyntax => "interface",
        _ => "class",
    };

    static string? TypeParameterList(INamedTypeSymbol t) =>
        t.TypeParameters.Length == 0 ? null : "<" + string.Join(", ", t.TypeParameters.Select(p => p.Name)) + ">";

    static string HintName(INamedTypeSymbol symbol)
    {
        var sb = new StringBuilder();
        var stack = new Stack<INamedTypeSymbol>();
        for (var t = symbol; t is not null; t = t.ContainingType) stack.Push(t);
        if (symbol.ContainingNamespace is { IsGlobalNamespace: false } ns)
            sb.Append(ns.ToDisplayString()).Append('.');
        while (stack.Count > 0)
        {
            var t = stack.Pop();
            sb.Append(t.Name);
            if (t.Arity > 0) sb.Append('_').Append(t.Arity);
            if (stack.Count > 0) sb.Append('.');
        }
        sb.Append(".AwAUIInject.g.cs");
        return sb.ToString();
    }

    sealed class InjectMember : IEquatable<InjectMember>
    {
        public InjectMember(string name, string modifiers, string returnType, string coreType, bool isOptional, bool isNullableValueType)
        {
            Name = name;
            Modifiers = modifiers;
            ReturnType = returnType;
            CoreType = coreType;
            IsOptional = isOptional;
            IsNullableValueType = isNullableValueType;
        }

        public string Name { get; }
        public string Modifiers { get; }
        public string ReturnType { get; }
        public string CoreType { get; }
        public bool IsOptional { get; }
        public bool IsNullableValueType { get; }

        public bool Equals(InjectMember? other) =>
            other is not null
            && Name == other.Name
            && Modifiers == other.Modifiers
            && ReturnType == other.ReturnType
            && CoreType == other.CoreType
            && IsOptional == other.IsOptional
            && IsNullableValueType == other.IsNullableValueType;

        public override bool Equals(object? obj) => Equals(obj as InjectMember);

        public override int GetHashCode() => (Name.GetHashCode() * 31 + ReturnType.GetHashCode()) * 31 + (IsOptional ? 1 : 0);
    }

    sealed class InjectModel : IEquatable<InjectModel>
    {
        public InjectModel(
            string? ns,
            IReadOnlyList<GlueContainingType> containingTypes,
            string className,
            string? typeParameters,
            IReadOnlyList<InjectMember> members)
        {
            Namespace = ns;
            ContainingTypes = containingTypes;
            ClassName = className;
            TypeParameters = typeParameters;
            Members = members;
        }

        public string? Namespace { get; }
        public IReadOnlyList<GlueContainingType> ContainingTypes { get; }
        public string ClassName { get; }
        public string? TypeParameters { get; }
        public IReadOnlyList<InjectMember> Members { get; }

        public bool Equals(InjectModel? other)
        {
            if (other is null) return false;
            if (Namespace != other.Namespace || ClassName != other.ClassName || TypeParameters != other.TypeParameters) return false;
            if (ContainingTypes.Count != other.ContainingTypes.Count || Members.Count != other.Members.Count) return false;
            for (int i = 0; i < ContainingTypes.Count; i++)
                if (!ContainingTypes[i].Equals(other.ContainingTypes[i])) return false;
            for (int i = 0; i < Members.Count; i++)
                if (!Members[i].Equals(other.Members[i])) return false;
            return true;
        }

        public override bool Equals(object? obj) => Equals(obj as InjectModel);
        public override int GetHashCode() => (ClassName.GetHashCode() * 31 + Members.Count) * 31 + ContainingTypes.Count;
    }

    readonly struct InjectOutcome : IEquatable<InjectOutcome>
    {
        public InjectOutcome(InjectModel? model, string? hintName, ImmutableArray<DiagnosticInfo> diagnostics)
        {
            Model = model;
            HintName = hintName;
            Diagnostics = diagnostics;
            HasValue = true;
        }

        public bool HasValue { get; }
        public InjectModel? Model { get; }
        public string? HintName { get; }
        public ImmutableArray<DiagnosticInfo> Diagnostics { get; }

        public bool Equals(InjectOutcome other)
        {
            if (HasValue != other.HasValue) return false;
            if (!HasValue) return true;
            if (HintName != other.HintName || !Equals(Model, other.Model)) return false;
            if (Diagnostics.Length != other.Diagnostics.Length) return false;
            for (int i = 0; i < Diagnostics.Length; i++)
                if (!Diagnostics[i].Equals(other.Diagnostics[i])) return false;
            return true;
        }

        public override bool Equals(object? obj) => obj is InjectOutcome o && Equals(o);
        public override int GetHashCode() => (HintName?.GetHashCode() ?? 0) * 31 + (Model?.GetHashCode() ?? 0);
    }
}
