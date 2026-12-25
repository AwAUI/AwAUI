using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AwAUI.LanguageServer.Preview;

/// <summary>Result of inspecting a C# source file for an AwAUI previewable type.</summary>
public sealed record CSharpPreviewCandidate(string FullTypeName, bool HasPreviewAttribute);

/// <summary>
/// Syntax-level discovery for pure C# files containing <c>[AwAuiPreview]</c> attributes
/// (on a <c>Component</c> class, a non-<c>Component</c> static preview host class, or a
/// static <c>Node</c>-returning factory method) or a fallback <c>Component</c> subclass.
/// </summary>
public static class CSharpPreviewDiscovery
{
    static readonly CSharpParseOptions s_parseOptions =
        CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

    /// <summary>
    /// Fast syntax-verified check for whether <paramref name="csharpText"/> declares at least one
    /// <c>[AwAuiPreview]</c> attribute on a type or method.
    /// </summary>
    public static bool HasPreviewAttribute(string? csharpText)
    {
        if (string.IsNullOrEmpty(csharpText)
            || !csharpText.Contains("AwAuiPreview", StringComparison.Ordinal))
        {
            return false;
        }

        return FindPreviewType(csharpText, filePath: null)?.HasPreviewAttribute == true;
    }

    /// <summary>
    /// Finds the primary previewable CLR metadata type name in a C# source file.
    /// Prefers types decorated with <c>[AwAuiPreview]</c> (directly or on a static factory method),
    /// then falls back to non-abstract <c>Component</c> subclasses when explicitly requested.
    /// </summary>
    public static CSharpPreviewCandidate? FindPreviewType(string? csharpText, string? filePath = null)
    {
        if (string.IsNullOrWhiteSpace(csharpText))
            return null;

        SyntaxTree tree = CSharpSyntaxTree.ParseText(csharpText, s_parseOptions, path: filePath ?? string.Empty);
        CompilationUnitSyntax root = tree.GetCompilationUnitRoot();

        string? preferredSimpleName = !string.IsNullOrWhiteSpace(filePath)
            ? Path.GetFileNameWithoutExtension(filePath)
            : null;

        var withAttr = new List<(string SimpleName, string FullName)>();
        var componentSubclasses = new List<(string SimpleName, string FullName)>();
        var concreteClasses = new List<(string SimpleName, string FullName)>();

        foreach (TypeDeclarationSyntax typeDecl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (typeDecl is InterfaceDeclarationSyntax)
                continue;

            string fullName = BuildClrMetadataName(typeDecl);
            if (string.IsNullOrEmpty(fullName))
                continue;

            string simpleName = typeDecl.Identifier.ValueText;
            bool hasAttr = HasAwAuiPreviewAttribute(typeDecl.AttributeLists)
                || typeDecl.Members
                    .OfType<MethodDeclarationSyntax>()
                    .Any(m => HasAwAuiPreviewAttribute(m.AttributeLists));

            if (hasAttr)
            {
                withAttr.Add((simpleName, fullName));
                continue;
            }

            if (typeDecl is ClassDeclarationSyntax classDecl && !IsAbstractOrStatic(classDecl))
            {
                if (InheritsComponent(classDecl))
                    componentSubclasses.Add((simpleName, fullName));
                else
                    concreteClasses.Add((simpleName, fullName));
            }
        }

        if (withAttr.Count > 0)
        {
            string chosen = PickPreferred(withAttr, preferredSimpleName);
            return new CSharpPreviewCandidate(chosen, HasPreviewAttribute: true);
        }

        if (componentSubclasses.Count > 0)
        {
            string chosen = PickPreferred(componentSubclasses, preferredSimpleName);
            return new CSharpPreviewCandidate(chosen, HasPreviewAttribute: false);
        }

        if (!string.IsNullOrEmpty(preferredSimpleName))
        {
            var matched = concreteClasses.FirstOrDefault(c =>
                string.Equals(c.SimpleName, preferredSimpleName, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(matched.FullName))
                return new CSharpPreviewCandidate(matched.FullName, HasPreviewAttribute: false);
        }

        return null;
    }

    static string PickPreferred(List<(string SimpleName, string FullName)> candidates, string? preferredSimpleName)
    {
        if (!string.IsNullOrEmpty(preferredSimpleName))
        {
            foreach (var c in candidates)
            {
                if (string.Equals(c.SimpleName, preferredSimpleName, StringComparison.OrdinalIgnoreCase))
                    return c.FullName;
            }
        }
        return candidates[0].FullName;
    }

    static bool HasAwAuiPreviewAttribute(SyntaxList<AttributeListSyntax> attributeLists)
    {
        foreach (AttributeListSyntax list in attributeLists)
        {
            foreach (AttributeSyntax attr in list.Attributes)
            {
                string name = ExtractSimpleAttributeName(attr.Name);
                if (string.Equals(name, "AwAuiPreview", StringComparison.Ordinal)
                    || string.Equals(name, "AwAuiPreviewAttribute", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }

    static string ExtractSimpleAttributeName(NameSyntax name) => name switch
    {
        IdentifierNameSyntax id => id.Identifier.ValueText,
        QualifiedNameSyntax q => q.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax aq => aq.Name.Identifier.ValueText,
        _ => name.ToString(),
    };

    static bool IsAbstractOrStatic(ClassDeclarationSyntax classDecl)
    {
        foreach (SyntaxToken mod in classDecl.Modifiers)
        {
            if (mod.IsKind(SyntaxKind.AbstractKeyword) || mod.IsKind(SyntaxKind.StaticKeyword))
                return true;
        }
        return false;
    }

    static bool InheritsComponent(ClassDeclarationSyntax classDecl)
    {
        if (classDecl.BaseList is null)
            return false;

        foreach (BaseTypeSyntax baseType in classDecl.BaseList.Types)
        {
            string raw = baseType.Type.ToString().Trim();
            if (string.Equals(raw, "Component", StringComparison.Ordinal)
                || raw.EndsWith(".Component", StringComparison.Ordinal)
                || raw.EndsWith("::Component", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    static string BuildClrMetadataName(TypeDeclarationSyntax typeDecl)
    {
        var typeChain = new Stack<string>();
        var nsChain = new Stack<string>();

        SyntaxNode? current = typeDecl;
        while (current is not null)
        {
            if (current is TypeDeclarationSyntax td)
            {
                string name = td.Identifier.ValueText;
                if (td.TypeParameterList is { Parameters.Count: > 0 } tpl)
                    name += "`" + tpl.Parameters.Count;
                typeChain.Push(name);
            }
            else if (current is BaseNamespaceDeclarationSyntax ns)
            {
                string nsName = ns.Name.ToString().Trim();
                if (!string.IsNullOrEmpty(nsName))
                    nsChain.Push(nsName);
            }
            current = current.Parent;
        }

        string nestedType = string.Join("+", typeChain);
        if (nsChain.Count == 0)
            return nestedType;

        return $"{string.Join(".", nsChain)}.{nestedType}";
    }
}
