using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using AwAUI.CodeGen;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AwAUI.LanguageServer.Workspace;

/// <summary>
/// Design-time projection of <c>[State]</c>, <c>[Motion]</c>, and <c>[Computed]</c> reactive members
/// declared in project <c>.cs</c> files (including <c>.awaui.cs</c> code-behind files, base components,
/// and <c>ReactiveStore</c> classes).
/// <para>
/// Mirrors <c>AwAUI.Generators.ReactiveMembersGenerator</c> using the shared <see cref="ReactiveMemberEmitter"/>,
/// while strictly filtering to declarations residing in real <c>.cs</c> syntax trees so members declared in
/// <c>.awaui</c> <c>@code</c> blocks (which <c>CSharpEmitter</c> already emits) are never duplicated.
/// </para>
/// </summary>
internal static class ReactiveMemberProjection
{
    public const string GeneratedFileSuffix = ".AwAUIReactive.g.cs";

    static readonly SymbolDisplayFormat TypeFormat = IComponentSymbolContract.PropTypeFormat;

    public static bool IsGeneratedReactiveTree(SyntaxTree? tree) =>
        tree is not null && IsGeneratedReactivePath(tree.FilePath);

    public static bool IsGeneratedReactivePath(string? path) =>
        !string.IsNullOrEmpty(path) && path.EndsWith(GeneratedFileSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Scans real <c>.cs</c> trees in <paramref name="analysisCompilation"/> and emits synthetic
    /// <c>*.AwAUIReactive.g.cs</c> sources keyed by synthetic file path.
    /// </summary>
    public static Dictionary<string, string> BuildReactiveSources(
        CSharpCompilation analysisCompilation,
        IReadOnlyCollection<SyntaxTree> csTrees)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (csTrees.Count == 0)
            return result;

        // If AwAUI.UI is not referenced in this compilation, [State]/[Motion]/[Computed] cannot resolve.
        if (analysisCompilation.GetTypeByMetadataName(IComponentSymbolContract.StateAttributeMetadataName) is null
            && analysisCompilation.GetTypeByMetadataName(IComponentSymbolContract.MotionAttributeMetadataName) is null
            && analysisCompilation.GetTypeByMetadataName(IComponentSymbolContract.ComputedAttributeMetadataName) is null)
        {
            return result;
        }

        var csTreeSet = new HashSet<SyntaxTree>(csTrees);
        var processedTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

        foreach (SyntaxTree tree in csTrees)
        {
            SyntaxNode root = tree.GetRoot();
            SemanticModel? model = null;

            foreach (ClassDeclarationSyntax cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (!HasAnyAttributedMember(cls))
                    continue;

                model ??= analysisCompilation.GetSemanticModel(tree);
                if (model.GetDeclaredSymbol(cls) is not INamedTypeSymbol symbol)
                    continue;

                if (!processedTypes.Add(symbol))
                    continue;

                if (TryBuildModel(symbol, csTreeSet, out ReactiveMembersModel? reactiveModel, out string? hintName)
                    && reactiveModel is not null
                    && !string.IsNullOrEmpty(hintName))
                {
                    result[hintName] = ReactiveMemberEmitter.EmitFile(reactiveModel);
                }
            }
        }

        return result;
    }

    // F7 starts on the backing field, whereas markup normally uses the generated property.
    public static string? ProjectedName(CSharpCompilation? compilation, string path, int offset, string identifier)
    {
        var tree = compilation?.SyntaxTrees.FirstOrDefault(t =>
            string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (tree is null || offset >= tree.Length) return null;
        var token = tree.GetRoot().FindToken(offset);
        if (token.ValueText != identifier || token.Parent is not { } node) return null;
        var member = compilation!.GetSemanticModel(tree).GetDeclaredSymbol(node);
        if (member is IFieldSymbol && (TryFindAttribute(member, "StateAttribute") is not null
            || TryFindAttribute(member, "MotionAttribute") is not null))
            return ReactiveMemberEmitter.DerivePropertyName(identifier);
        if (member is IMethodSymbol && TryFindAttribute(member, "ComputedAttribute") is { } attr)
            return ReactiveMemberEmitter.DeriveComputedPropertyName(identifier, GetNamedString(attr, "Name"));
        return null;
    }

    /// <summary>
    /// Maps a synthesized reactive property (declared in a <c>*.AwAUIReactive.g.cs</c> tree) back to its
    /// source <c>[State]</c>/<c>[Motion]</c>/<c>[Computed]</c> field, property, or method in C# source.
    /// </summary>
    public static ISymbol? TryFindReactiveSourceMember(ISymbol symbol)
    {
        if (symbol is not IPropertySymbol prop || prop.ContainingType is null)
            return null;

        string targetName = prop.Name;
        foreach (ISymbol member in prop.ContainingType.GetMembers())
        {
            if (member.IsStatic || member.IsImplicitlyDeclared)
                continue;

            if (TryFindAttribute(member, "StateAttribute") is not null)
            {
                if (member is IFieldSymbol field
                    && string.Equals(ReactiveMemberEmitter.DerivePropertyName(field.Name), targetName, StringComparison.Ordinal))
                {
                    return field;
                }
            }
            else if (TryFindAttribute(member, "MotionAttribute") is not null)
            {
                if (member is IFieldSymbol field)
                {
                    string derived = ReactiveMemberEmitter.DerivePropertyName(field.Name);
                    if (string.Equals(derived, targetName, StringComparison.Ordinal)
                        || string.Equals(derived + "Motion", targetName, StringComparison.Ordinal))
                    {
                        return field;
                    }
                }
                else if (member is IPropertySymbol motionProp
                    && string.Equals(motionProp.Name + "Motion", targetName, StringComparison.Ordinal))
                {
                    return motionProp;
                }
            }
            else if (TryFindAttribute(member, "ComputedAttribute") is { } compAttr)
            {
                if (member is IMethodSymbol method && method.Parameters.Length == 0 && !method.ReturnsVoid)
                {
                    string? explicitName = GetNamedString(compAttr, "Name");
                    string derived = ReactiveMemberEmitter.DeriveComputedPropertyName(method.Name, explicitName);
                    if (string.Equals(derived, targetName, StringComparison.Ordinal))
                        return method;
                }
            }
        }

        return null;
    }

    static bool TryBuildModel(
        INamedTypeSymbol symbol,
        HashSet<SyntaxTree> csTreeSet,
        out ReactiveMembersModel? outModel,
        out string? hintName)
    {
        outModel = null;
        hintName = null;

        if (IsInFileLocalType(symbol))
            return false;

        // Every declaring C# part of the type must be partial (matches ReactiveMembersGenerator AW1013).
        bool hasAnyPartialDecl = false;
        foreach (SyntaxReference r in symbol.DeclaringSyntaxReferences)
        {
            if (r.GetSyntax() is ClassDeclarationSyntax part)
            {
                if (!part.Modifiers.Any(SyntaxKind.PartialKeyword))
                    return false;
                hasAnyPartialDecl = true;
            }
        }
        if (!hasAnyPartialDecl)
            return false;

        bool isComponent = DerivesFromComponent(symbol);
        bool isReactiveStore = !isComponent && DerivesFromReactiveStore(symbol);

        var states = new List<ReactiveStateMember>();
        var motions = new List<ReactiveMotionMember>();
        var computeds = new List<ReactiveComputedMember>();
        var emittedPropNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (ISymbol member in symbol.GetMembers())
        {
            if (member.IsStatic || member.IsImplicitlyDeclared)
                continue;

            // Only emit members declared in real .cs files (never re-emit @code members from .skeleton.g.cs).
            if (!IsDeclaredInCSharpSource(member, csTreeSet))
                continue;

            if (TryFindAttribute(member, "StateAttribute") is { } stateAttr)
            {
                if (member is IFieldSymbol field)
                {
                    string propName = ReactiveMemberEmitter.DerivePropertyName(field.Name);
                    string typeName = field.Type.ToDisplayString(TypeFormat);
                    if (!IsValidGeneratedSignature(propName, field.Type, typeName) || !emittedPropNames.Add(propName))
                        continue;

                    string acc = AccessibilityText(field.DeclaredAccessibility);
                    string? factory = GetNamedString(stateAttr, "Factory");
                    string? comparer = GetNamedString(stateAttr, "Comparer");
                    states.Add(new ReactiveStateMember(
                        propName, field.Name, typeName, acc,
                        isPartialProperty: false, initialValueCode: null, factory, comparer, states.Count));
                }
                else if (member is IPropertySymbol prop && IsPartialPropertyDefinition(prop, csTreeSet))
                {
                    string typeName = prop.Type.ToDisplayString(TypeFormat);
                    if (!IsValidGeneratedSignature(prop.Name, prop.Type, typeName) || !emittedPropNames.Add(prop.Name))
                        continue;

                    string backing = "__aw_s_" + prop.Name;
                    string acc = AccessibilityText(prop.DeclaredAccessibility);
                    string? initCode = GetInitialValueLiteral(stateAttr, prop.Type);
                    string? factory = GetNamedString(stateAttr, "Factory");
                    string? comparer = GetNamedString(stateAttr, "Comparer");
                    states.Add(new ReactiveStateMember(
                        prop.Name, backing, typeName, acc,
                        isPartialProperty: true, initCode, factory, comparer, states.Count));
                }
            }
            else if (TryFindAttribute(member, "MotionAttribute") is { } motionAttr)
            {
                if (!isComponent)
                    continue;

                if (member is IFieldSymbol field)
                {
                    if (field.Type.SpecialType != SpecialType.System_Single)
                        continue;
                    string propName = ReactiveMemberEmitter.DerivePropertyName(field.Name);
                    if (!SyntaxFacts.IsValidIdentifier(propName) || !emittedPropNames.Add(propName))
                        continue;

                    string acc = AccessibilityText(field.DeclaredAccessibility);
                    motions.Add(new ReactiveMotionMember(
                        propName, field.Name, propName + "Motion", acc,
                        isPartialProperty: false, initialValue: 0f, motions.Count));
                }
                else if (member is IPropertySymbol prop && IsPartialPropertyDefinition(prop, csTreeSet))
                {
                    if (prop.Type.SpecialType != SpecialType.System_Single)
                        continue;
                    if (!SyntaxFacts.IsValidIdentifier(prop.Name) || !emittedPropNames.Add(prop.Name))
                        continue;

                    string backing = "__aw_m_" + prop.Name;
                    string acc = AccessibilityText(prop.DeclaredAccessibility);
                    float initVal = GetMotionInitialValue(motionAttr);
                    motions.Add(new ReactiveMotionMember(
                        prop.Name, backing, prop.Name + "Motion", acc,
                        isPartialProperty: true, initialValue: initVal, motions.Count));
                }
            }
            else if (TryFindAttribute(member, "ComputedAttribute") is { } compAttr)
            {
                if (member is IMethodSymbol method && method.Parameters.Length == 0 && !method.ReturnsVoid)
                {
                    string? explicitName = GetNamedString(compAttr, "Name");
                    string propName = ReactiveMemberEmitter.DeriveComputedPropertyName(method.Name, explicitName);
                    string retType = method.ReturnType.ToDisplayString(TypeFormat);
                    if (!IsValidGeneratedSignature(propName, method.ReturnType, retType) || !emittedPropNames.Add(propName))
                        continue;

                    string acc = AccessibilityText(method.DeclaredAccessibility);
                    computeds.Add(new ReactiveComputedMember(
                        propName, method.Name, retType, acc, computeds.Count));
                }
            }
        }

        if (states.Count == 0 && motions.Count == 0 && computeds.Count == 0)
            return false;

        var containers = new List<GlueContainingType>();
        for (INamedTypeSymbol? outer = symbol.ContainingType; outer is not null; outer = outer.ContainingType)
        {
            TypeDeclarationSyntax? outerDecl = outer.DeclaringSyntaxReferences.Length > 0
                ? outer.DeclaringSyntaxReferences[0].GetSyntax() as TypeDeclarationSyntax
                : null;
            if (outerDecl is null || !outerDecl.Modifiers.Any(SyntaxKind.PartialKeyword))
                return false;
            containers.Insert(0, new GlueContainingType(KeywordOf(outerDecl), outer.Name + TypeParameterList(outer)));
        }

        bool baseHasMotion = false;
        for (INamedTypeSymbol? b = symbol.BaseType; b is not null && !IsComponent(b); b = b.BaseType)
        {
            foreach (ISymbol bm in b.GetMembers())
            {
                if (TryFindAttribute(bm, "MotionAttribute") is not null)
                {
                    baseHasMotion = true;
                    break;
                }
            }
            if (baseHasMotion) break;
        }

        bool emitStoreSnapshot = isReactiveStore
            && (states.Count > 0 || computeds.Count > 0)
            && !HasManualCollectSnapshot(symbol);

        string? ns = symbol.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() : null;
        outModel = new ReactiveMembersModel(
            ns,
            containers,
            symbol.Name,
            TypeParameterList(symbol),
            isComponent,
            states,
            motions,
            computeds,
            baseHasMotion,
            isReactiveStore,
            emitStoreSnapshot);
        hintName = HintName(symbol);
        return true;
    }

    static bool HasAnyAttributedMember(ClassDeclarationSyntax cls)
    {
        foreach (MemberDeclarationSyntax m in cls.Members)
        {
            if (m.AttributeLists.Count > 0)
                return true;
        }
        return false;
    }

    static bool IsDeclaredInCSharpSource(ISymbol member, HashSet<SyntaxTree> csTreeSet)
    {
        foreach (SyntaxReference r in member.DeclaringSyntaxReferences)
        {
            if (csTreeSet.Contains(r.SyntaxTree))
                return true;
        }
        return false;
    }

    static bool IsPartialPropertyDefinition(IPropertySymbol prop, HashSet<SyntaxTree> csTreeSet)
    {
        foreach (SyntaxReference r in prop.DeclaringSyntaxReferences)
        {
            if (csTreeSet.Contains(r.SyntaxTree)
                && r.GetSyntax() is PropertyDeclarationSyntax p
                && p.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                return true;
            }
        }
        return false;
    }

    static bool IsValidGeneratedSignature(string propName, ITypeSymbol type, string typeName) =>
        !string.IsNullOrWhiteSpace(propName)
        && SyntaxFacts.IsValidIdentifier(propName)
        && !(type is IErrorTypeSymbol err && string.IsNullOrWhiteSpace(err.Name))
        && !string.IsNullOrWhiteSpace(typeName)
        && typeName != "?"
        && !typeName.Contains("<error>", StringComparison.Ordinal);

    static bool IsInFileLocalType(INamedTypeSymbol symbol)
    {
        for (INamedTypeSymbol? t = symbol; t is not null; t = t.ContainingType)
            if (t.IsFileLocal) return true;
        return false;
    }

    static AttributeData? TryFindAttribute(ISymbol member, string shortName)
    {
        foreach (AttributeData attr in member.GetAttributes())
        {
            INamedTypeSymbol? cls = attr.AttributeClass;
            if (cls is null || cls.Name != shortName) continue;
            string? ns = cls.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() : null;
            if (ns == "AwAUI.UI") return attr;
        }
        return null;
    }

    static string? GetNamedString(AttributeData attr, string name)
    {
        foreach (KeyValuePair<string, TypedConstant> kv in attr.NamedArguments)
            if (kv.Key == name && kv.Value.Value is string s && !string.IsNullOrWhiteSpace(s))
                return s;
        return null;
    }

    static float GetMotionInitialValue(AttributeData attr)
    {
        if (attr.ConstructorArguments.Length > 0 && attr.ConstructorArguments[0].Value is float cf) return cf;
        foreach (KeyValuePair<string, TypedConstant> kv in attr.NamedArguments)
            if (kv.Key == "InitialValue" && kv.Value.Value is float nf) return nf;
        return 0f;
    }

    static string? GetInitialValueLiteral(AttributeData attr, ITypeSymbol targetType)
    {
        TypedConstant tc = default;
        bool found = false;
        if (attr.ConstructorArguments.Length > 0)
        {
            tc = attr.ConstructorArguments[0];
            found = true;
        }
        else
        {
            foreach (KeyValuePair<string, TypedConstant> kv in attr.NamedArguments)
            {
                if (kv.Key == "InitialValue") { tc = kv.Value; found = true; break; }
            }
        }
        if (!found || tc.IsNull) return null;
        return FormatConstant(tc, targetType);
    }

    static string? FormatConstant(TypedConstant tc, ITypeSymbol targetType)
    {
        if (tc.Value is null) return "null";
        if (tc.Type?.TypeKind == TypeKind.Enum)
            return "(" + targetType.ToDisplayString(TypeFormat) + ")" + Convert.ToString(tc.Value, CultureInfo.InvariantCulture);
        return tc.Value switch
        {
            bool b => b ? "true" : "false",
            string s => SymbolDisplay.FormatLiteral(s, quote: true),
            char c => SymbolDisplay.FormatLiteral(c, quote: true),
            float f => f.ToString("R", CultureInfo.InvariantCulture) + "f",
            double d => d.ToString("R", CultureInfo.InvariantCulture) + "d",
            decimal m => m.ToString(CultureInfo.InvariantCulture) + "m",
            long l => l.ToString(CultureInfo.InvariantCulture) + "L",
            ulong ul => ul.ToString(CultureInfo.InvariantCulture) + "UL",
            uint ui => ui.ToString(CultureInfo.InvariantCulture) + "U",
            int i => i.ToString(CultureInfo.InvariantCulture),
            short sh => "(short)" + sh.ToString(CultureInfo.InvariantCulture),
            ushort us => "(ushort)" + us.ToString(CultureInfo.InvariantCulture),
            byte by => "(byte)" + by.ToString(CultureInfo.InvariantCulture),
            sbyte sb => "(sbyte)" + sb.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
    }

    static string AccessibilityText(Accessibility a) => a switch
    {
        Accessibility.Public => "public",
        Accessibility.Protected => "protected",
        Accessibility.Internal => "internal",
        Accessibility.ProtectedOrInternal => "protected internal",
        Accessibility.ProtectedAndInternal => "private protected",
        _ => "private",
    };

    static bool IsComponent(INamedTypeSymbol t) =>
        t.Name == "Component" && t.ContainingNamespace is { } ns && ns.ToDisplayString() == "AwAUI.UI" && t.TypeArguments.Length == 0;

    static bool DerivesFromComponent(INamedTypeSymbol symbol)
    {
        for (INamedTypeSymbol? b = symbol.BaseType; b is not null; b = b.BaseType)
            if (IsComponent(b)) return true;
        return false;
    }

    static bool IsReactiveStoreType(INamedTypeSymbol t) =>
        t.Name == "ReactiveStore" && t.ContainingNamespace is { } ns && ns.ToDisplayString() == "AwAUI.UI" && t.TypeArguments.Length == 0;

    static bool DerivesFromReactiveStore(INamedTypeSymbol symbol)
    {
        for (INamedTypeSymbol? b = symbol.BaseType; b is not null; b = b.BaseType)
            if (IsReactiveStoreType(b)) return true;
        return false;
    }

    static bool HasManualCollectSnapshot(INamedTypeSymbol symbol)
    {
        foreach (ISymbol member in symbol.GetMembers("CollectSnapshot"))
        {
            if (member is IMethodSymbol m && !m.IsImplicitlyDeclared && m.Parameters.Length == 1)
                return true;
        }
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
        for (INamedTypeSymbol? t = symbol; t is not null; t = t.ContainingType) stack.Push(t);
        if (symbol.ContainingNamespace is { IsGlobalNamespace: false } ns)
            sb.Append(ns.ToDisplayString()).Append('.');
        while (stack.Count > 0)
        {
            INamedTypeSymbol t = stack.Pop();
            sb.Append(t.Name);
            if (t.Arity > 0) sb.Append('_').Append(t.Arity);
            if (stack.Count > 0) sb.Append('.');
        }
        sb.Append(GeneratedFileSuffix);
        return sb.ToString();
    }
}
