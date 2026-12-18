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
/// 组件诊断源生成器：为 <c>AwAUI.UI.Component</c> 的 <c>partial</c> 子类生成零反射的
/// <c>CollectDiagnosticProps</c> 与 <c>CollectDiagnosticState</c>，供 DevTools <c>Components</c> 域在 NativeAOT 下
/// 实时展示 Props 与 <c>State&lt;T&gt;</c> / <c>Computed&lt;T&gt;</c> / <c>[State]</c> 值。
/// <para>
/// 生成体受 <c>UIDevToolsOptions.IsDiagnosticsEnabled</c> 特性开关守卫，Release 关闭诊断时会被裁剪器完全消除。
/// </para>
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ComponentDiagnosticsGenerator : IIncrementalGenerator
{
    const string ComponentMetadataName = "AwAUI.UI.Component";
    const string StateMetadataName = "AwAUI.UI.State`1";
    const string ComputedMetadataName = "AwAUI.UI.Computed`1";
    const string StateAttrMetadataName = "AwAUI.UI.StateAttribute";
    const string ComputedAttrMetadataName = "AwAUI.UI.ComputedAttribute";

    static readonly SymbolDisplayFormat ShortTypeFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var results = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax c && c.Modifiers.Any(SyntaxKind.PartialKeyword),
                static (ctx, ct) => Analyze((ClassDeclarationSyntax)ctx.Node, ctx.SemanticModel, ct))
            .Where(static m => m is not null);

        context.RegisterSourceOutput(results, static (spc, model) =>
        {
            if (model is null) return;
            spc.AddSource(model.HintName, SourceText.From(Emit(model), Encoding.UTF8));
        });
    }

    static DiagModel? Analyze(ClassDeclarationSyntax decl, SemanticModel model, CancellationToken ct)
    {
        if (model.GetDeclaredSymbol(decl, ct) is not INamedTypeSymbol symbol) return null;
        if (!DerivesFromComponent(symbol)) return null;

        // partial 类只对第一个语法声明产出一次
        var refs = symbol.DeclaringSyntaxReferences;
        if (refs.Length > 1 && (refs[0].SyntaxTree != decl.SyntaxTree || refs[0].Span != decl.Span)) return null;

        // file 局部类型或外层类型非 partial 时跳过
        if (IsInFileLocalType(symbol)) return null;
        var containers = new List<GlueContainingType>();
        for (var outer = symbol.ContainingType; outer is not null; outer = outer.ContainingType)
        {
            var outerDecl = outer.DeclaringSyntaxReferences.Length > 0 ? outer.DeclaringSyntaxReferences[0].GetSyntax(ct) as TypeDeclarationSyntax : null;
            if (outerDecl is null || !outerDecl.Modifiers.Any(SyntaxKind.PartialKeyword)) return null;
            containers.Insert(0, new GlueContainingType(KeywordOf(outerDecl), outer.Name + TypeParameterList(outer)));
        }

        // 已手写覆盖时跳过对应方法
        bool hasManualProps = HasExplicitOverride(symbol, "CollectDiagnosticProps");
        bool hasManualState = HasExplicitOverride(symbol, "CollectDiagnosticState");
        if (hasManualProps && hasManualState) return null;

        var props = new List<DiagMember>();
        var states = new List<DiagMember>();
        var seenProps = new HashSet<string>(StringComparer.Ordinal);
        var seenStates = new HashSet<string>(StringComparer.Ordinal);

        foreach (var member in symbol.GetMembers())
        {
            if (member.IsStatic || member.IsImplicitlyDeclared) continue;

            if (member is IPropertySymbol prop)
            {
                if (prop.IsIndexer || prop.GetMethod is null) continue;
                bool isStateHolder = IsStateOrComputed(prop.Type, out bool isComputed);
                bool hasReactiveAttr = HasAttribute(prop, StateAttrMetadataName) || HasAttribute(prop, ComputedAttrMetadataName);

                if (isStateHolder)
                {
                    if (!hasManualState && seenStates.Add(prop.Name))
                    {
                        states.Add(new DiagMember(prop.Name, prop.Name, prop.Type.ToDisplayString(ShortTypeFormat), isComputed ? DiagMemberKind.ComputedHolder : DiagMemberKind.StateHolder));
                    }
                    continue;
                }

                if (hasReactiveAttr)
                {
                    // [State]/[Computed] partial 属性：读取生成的属性值不会触发无限循环（外层仅在协议调用时快照）
                    if (!hasManualState && seenStates.Add(prop.Name))
                    {
                        states.Add(new DiagMember(prop.Name, prop.Name, prop.Type.ToDisplayString(ShortTypeFormat), DiagMemberKind.DirectValue));
                    }
                    continue;
                }

                // 普通公共可写实例属性（Prop）
                if (!hasManualProps
                    && prop.DeclaredAccessibility == Accessibility.Public
                    && prop.SetMethod is { DeclaredAccessibility: Accessibility.Public }
                    && !IsIgnoredProp(prop)
                    && seenProps.Add(prop.Name))
                {
                    props.Add(new DiagMember(prop.Name, prop.Name, prop.Type.ToDisplayString(ShortTypeFormat), DiagMemberKind.DirectValue));
                }
            }
            else if (member is IFieldSymbol field)
            {
                if (hasManualState || field.IsConst) continue;
                if (IsStateOrComputed(field.Type, out bool isComputed))
                {
                    if (seenStates.Add(field.Name))
                    {
                        states.Add(new DiagMember(field.Name, field.Name, field.Type.ToDisplayString(ShortTypeFormat), isComputed ? DiagMemberKind.ComputedHolder : DiagMemberKind.StateHolder));
                    }
                }
                else if (HasAttribute(field, StateAttrMetadataName))
                {
                    string display = StripLeadingUnderscore(field.Name);
                    if (seenStates.Add(display))
                    {
                        states.Add(new DiagMember(field.Name, display, field.Type.ToDisplayString(ShortTypeFormat), DiagMemberKind.DirectValue));
                    }
                }
            }
        }

        if (props.Count == 0 && states.Count == 0) return null;

        string? ns = symbol.ContainingNamespace.IsGlobalNamespace ? null : symbol.ContainingNamespace.ToDisplayString();
        string? typeParams = TypeParameterList(symbol);
        string hintName = BuildHintName(symbol);
        return new DiagModel(
            hintName,
            ns,
            containers.ToImmutableArray(),
            symbol.Name,
            string.IsNullOrEmpty(typeParams) ? null : typeParams,
            props.ToImmutableArray(),
            states.ToImmutableArray());
    }

    static string Emit(DiagModel model)
    {
        var sb = new StringBuilder();
        sb.Append("// <auto-generated/>\n");
        sb.Append("#pragma warning disable\n");
        string indent = "";
        if (model.Namespace is not null)
        {
            sb.Append("namespace ").Append(model.Namespace).Append("\n{\n");
            indent = "    ";
        }
        foreach (var c in model.ContainingTypes)
        {
            sb.Append(indent).Append("partial ").Append(c.Keyword).Append(' ').Append(c.NameWithTypeParameters).Append("\n");
            sb.Append(indent).Append("{\n");
            indent += "    ";
        }
        sb.Append(indent).Append("partial class ").Append(model.ClassName).Append(model.TypeParameters ?? "").Append("\n");
        sb.Append(indent).Append("{\n");
        string m = indent + "    ";
        string b = m + "    ";

        if (model.Props.Length > 0)
        {
            sb.Append(m).Append("protected override void CollectDiagnosticProps(global::System.Collections.Generic.IList<global::AwAUI.UI.ComponentDiagnosticEntry> entries)\n");
            sb.Append(m).Append("{\n");
            sb.Append(b).Append("if (!global::AwAUI.UI.UIDevToolsOptions.IsDiagnosticsEnabled) return;\n");
            sb.Append(b).Append("base.CollectDiagnosticProps(entries);\n");
            foreach (var p in model.Props)
            {
                string expr = "this." + ComponentGlueEmitter.Escape(p.MemberName);
                sb.Append(b).Append("entries.Add(new global::AwAUI.UI.ComponentDiagnosticEntry(")
                    .Append(Literal(p.DisplayName)).Append(", ")
                    .Append(Literal(p.TypeName)).Append(", ")
                    .Append("FormatDiagnosticValue(").Append(expr).Append(")));\n");
            }
            sb.Append(m).Append("}\n");
        }

        if (model.States.Length > 0)
        {
            if (model.Props.Length > 0) sb.Append('\n');
            sb.Append(m).Append("protected override void CollectDiagnosticState(global::System.Collections.Generic.IList<global::AwAUI.UI.ComponentDiagnosticEntry> entries)\n");
            sb.Append(m).Append("{\n");
            sb.Append(b).Append("if (!global::AwAUI.UI.UIDevToolsOptions.IsDiagnosticsEnabled) return;\n");
            sb.Append(b).Append("base.CollectDiagnosticState(entries);\n");
            for (int i = 0; i < model.States.Length; i++)
            {
                var s = model.States[i];
                string access = "this." + ComponentGlueEmitter.Escape(s.MemberName);
                if (s.Kind is DiagMemberKind.StateHolder or DiagMemberKind.ComputedHolder)
                {
                    string v = "__s" + i;
                    sb.Append(b).Append("var ").Append(v).Append(" = ").Append(access).Append(";\n");
                    sb.Append(b).Append("entries.Add(new global::AwAUI.UI.ComponentDiagnosticEntry(")
                        .Append(Literal(s.DisplayName)).Append(", ")
                        .Append(Literal(s.TypeName)).Append(", ")
                        .Append(v).Append(" != null ? FormatDiagnosticValue(").Append(v).Append(".Peek()) : \"null\"));\n");
                }
                else
                {
                    sb.Append(b).Append("entries.Add(new global::AwAUI.UI.ComponentDiagnosticEntry(")
                        .Append(Literal(s.DisplayName)).Append(", ")
                        .Append(Literal(s.TypeName)).Append(", ")
                        .Append("FormatDiagnosticValue(").Append(access).Append(")));\n");
                }
            }
            sb.Append(m).Append("}\n");
        }

        sb.Append(indent).Append("}\n");
        for (int i = 0; i < model.ContainingTypes.Length; i++)
        {
            indent = indent.Substring(4);
            sb.Append(indent).Append("}\n");
        }
        if (model.Namespace is not null) sb.Append("}\n");
        return sb.ToString();
    }

    static bool DerivesFromComponent(INamedTypeSymbol symbol)
    {
        for (var b = symbol.BaseType; b is not null; b = b.BaseType)
            if (b.ToDisplayString() == ComponentMetadataName) return true;
        return false;
    }

    static bool IsStateOrComputed(ITypeSymbol type, out bool isComputed)
    {
        isComputed = false;
        if (type is not INamedTypeSymbol named || !named.IsGenericType) return false;
        var orig = named.OriginalDefinition;
        string full = (orig.ContainingNamespace.IsGlobalNamespace ? "" : orig.ContainingNamespace.ToDisplayString() + ".") + orig.MetadataName;
        if (full == StateMetadataName) return true;
        if (full == ComputedMetadataName)
        {
            isComputed = true;
            return true;
        }
        return false;
    }

    static bool HasAttribute(ISymbol symbol, string metadataName)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass is { } cls)
            {
                string full = (cls.ContainingNamespace.IsGlobalNamespace ? "" : cls.ContainingNamespace.ToDisplayString() + ".") + cls.MetadataName;
                if (full == metadataName) return true;
            }
        }
        return false;
    }

    static bool HasExplicitOverride(INamedTypeSymbol symbol, string methodName)
    {
        foreach (var m in symbol.GetMembers(methodName))
            if (m is IMethodSymbol { Parameters.Length: 1 }) return true;
        return false;
    }

    static bool IsIgnoredProp(IPropertySymbol prop) => prop.Name == "Key";

    static bool IsInFileLocalType(INamedTypeSymbol symbol)
    {
        for (var t = symbol; t is not null; t = t.ContainingType)
            if (t.IsFileLocal) return true;
        return false;
    }

    static string StripLeadingUnderscore(string name)
    {
        if (name.Length > 1 && name[0] == '_')
            return char.ToUpperInvariant(name[1]) + name.Substring(2);
        return name;
    }

    static string KeywordOf(TypeDeclarationSyntax decl) => decl switch
    {
        RecordDeclarationSyntax r when r.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) => "record struct",
        RecordDeclarationSyntax => "record",
        StructDeclarationSyntax => "struct",
        InterfaceDeclarationSyntax => "interface",
        _ => "class",
    };

    static string TypeParameterList(INamedTypeSymbol symbol)
    {
        if (symbol.TypeParameters.Length == 0) return "";
        return "<" + string.Join(", ", symbol.TypeParameters.Select(p => p.Name)) + ">";
    }

    static string BuildHintName(INamedTypeSymbol symbol)
    {
        var parts = new List<string>();
        for (var t = symbol; t is not null; t = t.ContainingType)
            parts.Insert(0, t.TypeParameters.Length > 0 ? t.Name + "_" + t.TypeParameters.Length : t.Name);
        if (!symbol.ContainingNamespace.IsGlobalNamespace)
            parts.Insert(0, symbol.ContainingNamespace.ToDisplayString());
        return string.Join(".", parts) + ".Diagnostics.g.cs";
    }

    static string Literal(string value) =>
        "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    enum DiagMemberKind : byte { DirectValue, StateHolder, ComputedHolder }

    sealed record DiagMember(string MemberName, string DisplayName, string TypeName, DiagMemberKind Kind);

    sealed class DiagModel : IEquatable<DiagModel>
    {
        public DiagModel(
            string hintName,
            string? @namespace,
            ImmutableArray<GlueContainingType> containingTypes,
            string className,
            string? typeParameters,
            ImmutableArray<DiagMember> props,
            ImmutableArray<DiagMember> states)
        {
            HintName = hintName;
            Namespace = @namespace;
            ContainingTypes = containingTypes;
            ClassName = className;
            TypeParameters = typeParameters;
            Props = props;
            States = states;
        }

        public string HintName { get; }
        public string? Namespace { get; }
        public ImmutableArray<GlueContainingType> ContainingTypes { get; }
        public string ClassName { get; }
        public string? TypeParameters { get; }
        public ImmutableArray<DiagMember> Props { get; }
        public ImmutableArray<DiagMember> States { get; }

        public bool Equals(DiagModel? other)
        {
            if (other is null) return false;
            if (HintName != other.HintName || Namespace != other.Namespace || ClassName != other.ClassName || TypeParameters != other.TypeParameters)
                return false;
            return SeqEquals(ContainingTypes, other.ContainingTypes)
                && SeqEquals(Props, other.Props)
                && SeqEquals(States, other.States);
        }

        public override bool Equals(object? obj) => Equals(obj as DiagModel);

        public override int GetHashCode() => HintName.GetHashCode();

        static bool SeqEquals<T>(ImmutableArray<T> a, ImmutableArray<T> b) where T : IEquatable<T>
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (!a[i].Equals(b[i])) return false;
            return true;
        }
    }
}
