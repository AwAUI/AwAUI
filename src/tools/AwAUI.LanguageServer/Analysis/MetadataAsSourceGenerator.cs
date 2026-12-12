using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;

namespace AwAUI.LanguageServer.Analysis;

/// <summary>
/// Generates cached, readable C# metadata-as-source stub files on disk for external NuGet/framework
/// symbols (e.g., <c>AwAUI.Shadcn</c>, <c>AwAUI.Controls</c>, <c>AwAUI.UI</c>, BCL types) so
/// Go-to-Definition works seamlessly across Rider, Visual Studio, and VS Code even when source files
/// are not in the local workspace.
/// </summary>
internal static class MetadataAsSourceGenerator
{
    static readonly object s_writeLock = new();

    static readonly SymbolDisplayFormat s_memberFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters | SymbolDisplayGenericsOptions.IncludeVariance,
        memberOptions: SymbolDisplayMemberOptions.IncludeAccessibility
            | SymbolDisplayMemberOptions.IncludeModifiers
            | SymbolDisplayMemberOptions.IncludeType
            | SymbolDisplayMemberOptions.IncludeParameters
            | SymbolDisplayMemberOptions.IncludeConstantValue,
        parameterOptions: SymbolDisplayParameterOptions.IncludeParamsRefOut
            | SymbolDisplayParameterOptions.IncludeType
            | SymbolDisplayParameterOptions.IncludeName
            | SymbolDisplayParameterOptions.IncludeDefaultValue,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    static readonly SymbolDisplayFormat s_typeNameFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters | SymbolDisplayGenericsOptions.IncludeVariance,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    static readonly SymbolDisplayFormat s_baseTypeFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public static LspLocation? TryGetLocation(ISymbol? symbol)
    {
        if (symbol is null) return null;

        // Unwrap property/event accessors to their owning property/event
        if (symbol is IMethodSymbol accessor && accessor.AssociatedSymbol is not null)
            symbol = accessor.AssociatedSymbol;

        ISymbol original = symbol.OriginalDefinition;
        INamedTypeSymbol? targetType = original as INamedTypeSymbol ?? original.ContainingType?.OriginalDefinition;
        if (targetType is null || targetType.TypeKind == TypeKind.Error)
            return null;

        // Walk out to the top-level containing type if nested
        INamedTypeSymbol fileType = targetType;
        while (fileType.ContainingType is not null)
            fileType = fileType.ContainingType.OriginalDefinition;

        string asmName = fileType.ContainingAssembly?.Name ?? "UnknownAssembly";
        string asmVersion = fileType.ContainingAssembly?.Identity.Version?.ToString() ?? "0.0.0.0";
        string fullMetadataName = BuildMetadataFileName(fileType);

        var memberLines = new Dictionary<ISymbol, (int Line, int Col, int Len)>(SymbolEqualityComparer.Default);
        string source = RenderTypeFile(fileType, asmName, asmVersion, memberLines);

        string? filePath = WriteStubFile(asmName, fullMetadataName, source);
        if (string.IsNullOrEmpty(filePath))
            return null;

        if (!memberLines.TryGetValue(original, out var pos))
        {
            // Fallback to the declaring type header line
            if (!memberLines.TryGetValue(targetType, out pos) && !memberLines.TryGetValue(fileType, out pos))
                pos = (0, 0, 0);
        }

        return new LspLocation(
            RoslynIntelliSense.PathToUri(filePath!),
            new LspRange(
                new LspPosition(pos.Line, pos.Col),
                new LspPosition(pos.Line, pos.Col + pos.Len)));
    }

    static string RenderTypeFile(
        INamedTypeSymbol type,
        string assemblyName,
        string assemblyVersion,
        Dictionary<ISymbol, (int Line, int Col, int Len)> symbolPositions)
    {
        var sb = new StringBuilder(4096);
        int line = 0;

        void AppendLine(string text = "")
        {
            sb.Append(text).Append('\n');
            line++;
        }

        AppendLine("// <auto-generated>");
        AppendLine("//   Metadata as source generated by AwAUI Language Server (read-only)");
        AppendLine($"//   Assembly: {assemblyName}, Version={assemblyVersion}");
        AppendLine("// </auto-generated>");
        AppendLine();

        string ns = type.ContainingNamespace is { IsGlobalNamespace: false }
            ? type.ContainingNamespace.ToDisplayString()
            : string.Empty;
        if (!string.IsNullOrEmpty(ns))
        {
            AppendLine($"namespace {ns};");
            AppendLine();
        }

        RenderTypeBody(type, indent: "", AppendLine, () => line, symbolPositions);
        return sb.ToString();
    }

    static void RenderTypeBody(
        INamedTypeSymbol type,
        string indent,
        Action<string> appendLine,
        Func<int> getLine,
        Dictionary<ISymbol, (int Line, int Col, int Len)> symbolPositions)
    {
        AppendXmlSummary(type, indent, appendLine);

        string header = BuildTypeHeader(type);
        int headerLine = getLine();
        int nameIdx = header.IndexOf(type.Name, StringComparison.Ordinal);
        symbolPositions[type.OriginalDefinition] = (headerLine, indent.Length + Math.Max(0, nameIdx), type.Name.Length);

        if (type.TypeKind == TypeKind.Delegate)
        {
            appendLine($"{indent}{header};");
            return;
        }

        appendLine($"{indent}{header}");
        appendLine($"{indent}{{");
        string memberIndent = indent + "    ";

        if (type.TypeKind == TypeKind.Enum)
        {
            var fields = type.GetMembers().OfType<IFieldSymbol>()
                .Where(f => f.HasConstantValue && !f.IsImplicitlyDeclared)
                .ToList();
            for (int i = 0; i < fields.Count; i++)
            {
                IFieldSymbol f = fields[i];
                AppendXmlSummary(f, memberIndent, appendLine);
                int l = getLine();
                symbolPositions[f.OriginalDefinition] = (l, memberIndent.Length, f.Name.Length);
                string comma = i < fields.Count - 1 ? "," : "";
                string val = f.ConstantValue is not null ? $" = {f.ConstantValue}" : "";
                appendLine($"{memberIndent}{f.Name}{val}{comma}");
            }
            appendLine($"{indent}}}");
            return;
        }

        var members = type.GetMembers()
            .Where(m => !m.IsImplicitlyDeclared && IsVisibleMember(m))
            .ToList();

        // 1. Constructors
        var ctors = members.OfType<IMethodSymbol>()
            .Where(m => m.MethodKind == MethodKind.Constructor)
            .ToList();
        foreach (IMethodSymbol ctor in ctors)
        {
            AppendXmlSummary(ctor, memberIndent, appendLine);
            string sig = ctor.ToDisplayString(s_memberFormat);
            int l = getLine();
            int idx = sig.IndexOf(type.Name, StringComparison.Ordinal);
            symbolPositions[ctor.OriginalDefinition] = (l, memberIndent.Length + Math.Max(0, idx), type.Name.Length);
            appendLine($"{memberIndent}{sig};");
        }

        // 2. Constants & Fields
        var fieldsList = members.OfType<IFieldSymbol>().ToList();
        if (fieldsList.Count > 0 && ctors.Count > 0) appendLine("");
        foreach (IFieldSymbol f in fieldsList)
        {
            AppendXmlSummary(f, memberIndent, appendLine);
            string sig = f.ToDisplayString(s_memberFormat);
            int l = getLine();
            int idx = sig.LastIndexOf(f.Name, StringComparison.Ordinal);
            symbolPositions[f.OriginalDefinition] = (l, memberIndent.Length + Math.Max(0, idx), f.Name.Length);
            appendLine($"{memberIndent}{sig};");
        }

        // 3. Properties
        var props = members.OfType<IPropertySymbol>().ToList();
        if (props.Count > 0 && (ctors.Count > 0 || fieldsList.Count > 0)) appendLine("");
        foreach (IPropertySymbol p in props)
        {
            AppendXmlSummary(p, memberIndent, appendLine);
            string sig = FormatProperty(p);
            int l = getLine();
            int idx = sig.IndexOf(p.Name, StringComparison.Ordinal);
            symbolPositions[p.OriginalDefinition] = (l, memberIndent.Length + Math.Max(0, idx), p.Name.Length);
            appendLine($"{memberIndent}{sig}");
        }

        // 4. Events
        var events = members.OfType<IEventSymbol>().ToList();
        if (events.Count > 0 && (ctors.Count > 0 || fieldsList.Count > 0 || props.Count > 0)) appendLine("");
        foreach (IEventSymbol ev in events)
        {
            AppendXmlSummary(ev, memberIndent, appendLine);
            string sig = ev.ToDisplayString(s_memberFormat);
            int l = getLine();
            int idx = sig.LastIndexOf(ev.Name, StringComparison.Ordinal);
            symbolPositions[ev.OriginalDefinition] = (l, memberIndent.Length + Math.Max(0, idx), ev.Name.Length);
            appendLine($"{memberIndent}{sig};");
        }

        // 5. Methods
        var methods = members.OfType<IMethodSymbol>()
            .Where(m => m.MethodKind == MethodKind.Ordinary)
            .ToList();
        if (methods.Count > 0 && (ctors.Count > 0 || fieldsList.Count > 0 || props.Count > 0 || events.Count > 0)) appendLine("");
        foreach (IMethodSymbol m in methods)
        {
            AppendXmlSummary(m, memberIndent, appendLine);
            string sig = m.ToDisplayString(s_memberFormat);
            int l = getLine();
            int idx = sig.IndexOf(m.Name, StringComparison.Ordinal);
            symbolPositions[m.OriginalDefinition] = (l, memberIndent.Length + Math.Max(0, idx), m.Name.Length);
            appendLine($"{memberIndent}{sig};");
        }

        // 6. Nested types
        var nested = members.OfType<INamedTypeSymbol>().ToList();
        foreach (INamedTypeSymbol nt in nested)
        {
            appendLine("");
            RenderTypeBody(nt, memberIndent, appendLine, getLine, symbolPositions);
        }

        appendLine($"{indent}}}");
    }

    static string BuildTypeHeader(INamedTypeSymbol type)
    {
        var sb = new StringBuilder();
        sb.Append(FormatAccessibility(type.DeclaredAccessibility));
        if (type.IsStatic) sb.Append("static ");
        else if (type.IsAbstract && type.TypeKind == TypeKind.Class) sb.Append("abstract ");
        else if (type.IsSealed && type.TypeKind == TypeKind.Class) sb.Append("sealed ");
        if (type.IsReadOnly && type.TypeKind == TypeKind.Struct) sb.Append("readonly ");
        if (type.IsRefLikeType) sb.Append("ref ");

        if (type.TypeKind == TypeKind.Delegate && type.DelegateInvokeMethod is { } invoke)
        {
            sb.Append("delegate ");
            sb.Append(invoke.ReturnType.ToDisplayString(s_typeNameFormat));
            sb.Append(' ');
            sb.Append(type.ToDisplayString(s_typeNameFormat));
            sb.Append('(');
            sb.Append(string.Join(", ", invoke.Parameters.Select(p => p.ToDisplayString(s_memberFormat))));
            sb.Append(')');
            return sb.ToString();
        }

        sb.Append(type.TypeKind switch
        {
            TypeKind.Interface => "interface ",
            TypeKind.Struct => type.IsRecord ? "record struct " : "struct ",
            TypeKind.Enum => "enum ",
            _ => type.IsRecord ? "record " : "class ",
        });
        sb.Append(type.ToDisplayString(s_typeNameFormat));

        var bases = new List<string>();
        if (type.TypeKind == TypeKind.Class && type.BaseType is { SpecialType: not SpecialType.System_Object })
            bases.Add(type.BaseType.ToDisplayString(s_baseTypeFormat));
        foreach (INamedTypeSymbol iface in type.Interfaces)
            bases.Add(iface.ToDisplayString(s_baseTypeFormat));
        if (bases.Count > 0)
        {
            sb.Append(" : ");
            sb.Append(string.Join(", ", bases));
        }

        return sb.ToString();
    }

    static string FormatProperty(IPropertySymbol p)
    {
        var sb = new StringBuilder();
        sb.Append(FormatAccessibility(p.DeclaredAccessibility));
        if (p.IsStatic) sb.Append("static ");
        else if (p.IsAbstract && p.ContainingType.TypeKind != TypeKind.Interface) sb.Append("abstract ");
        else if (p.IsOverride) sb.Append("override ");
        else if (p.IsVirtual) sb.Append("virtual ");
        if (p.IsRequired) sb.Append("required ");

        sb.Append(p.Type.ToDisplayString(s_typeNameFormat));
        sb.Append(' ');
        if (p.IsIndexer)
        {
            sb.Append("this[");
            sb.Append(string.Join(", ", p.Parameters.Select(param => param.ToDisplayString(s_memberFormat))));
            sb.Append(']');
        }
        else
        {
            sb.Append(p.Name);
        }

        sb.Append(" { ");
        if (p.GetMethod is { DeclaredAccessibility: Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal })
            sb.Append("get; ");
        if (p.SetMethod is { DeclaredAccessibility: Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal } setM)
            sb.Append(setM.IsInitOnly ? "init; " : "set; ");
        sb.Append('}');
        return sb.ToString();
    }

    static string FormatAccessibility(Accessibility a) => a switch
    {
        Accessibility.Public => "public ",
        Accessibility.Protected => "protected ",
        Accessibility.ProtectedOrInternal => "protected ",
        Accessibility.Internal => "internal ",
        _ => string.Empty,
    };

    static bool IsVisibleMember(ISymbol m) =>
        m.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal;

    static void AppendXmlSummary(ISymbol symbol, string indent, Action<string> appendLine)
    {
        string? xml = symbol.GetDocumentationCommentXml();
        if (string.IsNullOrWhiteSpace(xml)) return;
        try
        {
            var doc = XDocument.Parse($"<root>{xml}</root>");
            string? summary = doc.Descendants("summary").FirstOrDefault()?.Value;
            if (string.IsNullOrWhiteSpace(summary)) return;
            string cleaned = string.Join(" ", summary!.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
            if (cleaned.Length == 0) return;
            if (cleaned.Length > 240) cleaned = cleaned.Substring(0, 237) + "...";
            appendLine($"{indent}/// <summary>{cleaned}</summary>");
        }
        catch { }
    }

    static string BuildMetadataFileName(INamedTypeSymbol type)
    {
        string ns = type.ContainingNamespace is { IsGlobalNamespace: false }
            ? type.ContainingNamespace.ToDisplayString()
            : "Global";
        string suffix = type.Arity > 0 ? $"`{type.Arity}" : string.Empty;
        return $"{ns}.{type.Name}{suffix}";
    }

    static string SanitizePathSegment(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (char.IsLetterOrDigit(c) || c is '.' or '_' or '-')
                sb.Append(c);
            else
                sb.Append('_');
        }
        return sb.Length > 0 ? sb.ToString() : "Symbol";
    }

    static string? WriteStubFile(string assemblyName, string metadataName, string content)
    {
        try
        {
            string dir = Path.Combine(Path.GetTempPath(), "awaui-lsp-metadata", SanitizePathSegment(assemblyName));
            string filePath = Path.Combine(dir, SanitizePathSegment(metadataName) + ".cs");
            lock (s_writeLock)
            {
                Directory.CreateDirectory(dir);
                if (File.Exists(filePath))
                {
                    try
                    {
                        string existing = File.ReadAllText(filePath, Encoding.UTF8);
                        if (string.Equals(existing, content, StringComparison.Ordinal))
                            return filePath;
                        File.SetAttributes(filePath, FileAttributes.Normal);
                    }
                    catch { }
                }
                File.WriteAllText(filePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                try { File.SetAttributes(filePath, FileAttributes.ReadOnly); } catch { }
            }
            return filePath;
        }
        catch
        {
            return null;
        }
    }
}
