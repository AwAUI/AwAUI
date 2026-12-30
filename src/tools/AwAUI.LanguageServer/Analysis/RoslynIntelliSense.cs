using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AwAUI.LanguageServer.Workspace;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.CodeGen;
using AwAUI.Markup.Compiler.Syntax;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynSyntaxNode = Microsoft.CodeAnalysis.SyntaxNode;
using RoslynExpressionSyntax = Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax;
using RoslynDiagnosticSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace AwAUI.LanguageServer.Analysis;

/// <summary>
/// Roslyn-backed semantic intelligence for embedded C# inside <c>.awaui</c> files:
/// member and lexical completions, hover with XML docs, go-to-definition, find references,
/// cross-file rename, and mapped Roslyn diagnostics.
/// </summary>
internal static class RoslynIntelliSense
{
    static readonly SymbolDisplayFormat HoverFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters | SymbolDisplayGenericsOptions.IncludeVariance,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters
            | SymbolDisplayMemberOptions.IncludeType
            | SymbolDisplayMemberOptions.IncludeContainingType
            | SymbolDisplayMemberOptions.IncludeModifiers
            | SymbolDisplayMemberOptions.IncludeRef,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType
            | SymbolDisplayParameterOptions.IncludeName
            | SymbolDisplayParameterOptions.IncludeDefaultValue
            | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    static readonly SymbolDisplayFormat ShortDetailFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeType,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    // ------------------------------------------------------------------
    // 1. C# Completions (Member Access + Lexical Scope)
    // ------------------------------------------------------------------

    public static IReadOnlyList<LspCompletionItem> GetCSharpCompletions(
        ProjectedDocument doc,
        int awauiOffset,
        string? explicitReceiverOverride = null,
        bool allowBuildScopeFallback = false)
    {
        SemanticModel? model = doc.GetSemanticModel();
        if (model is null || doc.SyntaxTree is null)
            return Array.Empty<LspCompletionItem>();

        if (!doc.Mapper.TryAwauiToGenerated(awauiOffset, out int genOffset, out SourceMapping mapping))
        {
            if (!allowBuildScopeFallback)
                return Array.Empty<LspCompletionItem>();

            MethodDeclarationSyntax? buildMethod = doc.SyntaxTree.GetRoot()
                .DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .FirstOrDefault(m => m.Identifier.ValueText == "Build" && m.Body is not null);
            if (buildMethod?.Body is null)
                return Array.Empty<LspCompletionItem>();

            var fallbackSymbols = model.LookupSymbols(buildMethod.Body.OpenBraceToken.Span.End);
            return FormatSymbolCompletions(fallbackSymbols, prefix: string.Empty, includeStaticOnly: false);
        }

        string genText = doc.Compilation.GeneratedCode;
        RoslynSyntaxNode root = doc.SyntaxTree.GetRoot();

        // Check for member access: either via explicit receiver (e.g. `@item.` where `.` is in TextSyntax)
        // or by scanning backwards before `genOffset` in generated C#.
        ITypeSymbol? receiverType = null;
        string prefix = string.Empty;

        if (!string.IsNullOrEmpty(explicitReceiverOverride))
        {
            RoslynExpressionSyntax parsed = SyntaxFactory.ParseExpression(explicitReceiverOverride);
            TypeInfo ti = model.GetSpeculativeTypeInfo(genOffset, parsed, SpeculativeBindingOption.BindAsExpression);
            receiverType = ti.Type ?? ti.ConvertedType;
            if (receiverType is null)
            {
                SymbolInfo si = model.GetSpeculativeSymbolInfo(genOffset, parsed, SpeculativeBindingOption.BindAsExpression);
                if (si.Symbol is ITypeSymbol ts) receiverType = ts;
                else if (si.Symbol is INamespaceSymbol ns)
                    return FormatSymbolCompletions(ns.GetMembers(), prefix, includeStaticOnly: false);
            }
        }
        else if (TryExtractMemberAccessBefore(genText, genOffset, out string receiverExpr, out string memberPrefix))
        {
            prefix = memberPrefix;
            RoslynExpressionSyntax parsed = SyntaxFactory.ParseExpression(receiverExpr);
            SymbolInfo si = model.GetSpeculativeSymbolInfo(genOffset, parsed, SpeculativeBindingOption.BindAsExpression);
            if (si.Symbol is INamespaceSymbol ns)
            {
                return FormatSymbolCompletions(ns.GetMembers(), prefix, includeStaticOnly: false);
            }
            if (si.Symbol is ITypeSymbol staticType)
            {
                var staticSymbols = model.LookupStaticMembers(genOffset, staticType);
                return FormatSymbolCompletions(staticSymbols, prefix, includeStaticOnly: true);
            }

            TypeInfo ti = model.GetSpeculativeTypeInfo(genOffset, parsed, SpeculativeBindingOption.BindAsExpression);
            receiverType = ti.Type ?? ti.ConvertedType;
        }
        else
        {
            prefix = ExtractTrailingIdentifier(genText, genOffset);
        }

        if (receiverType is not null)
        {
            // Look up instance members + reduced extension methods
            var members = model.LookupSymbols(genOffset, container: receiverType, includeReducedExtensionMethods: true);
            return FormatSymbolCompletions(members, prefix, includeStaticOnly: false);
        }

        // Lexical completion in scope (locals, component fields/props/methods, State<T>, types, namespaces)
        var inScope = model.LookupSymbols(genOffset);
        return FormatSymbolCompletions(inScope, prefix, includeStaticOnly: false);
    }

    // ------------------------------------------------------------------
    // 2. C# Hover
    // ------------------------------------------------------------------

    public static LspHover? GetCSharpHover(ProjectedDocument doc, int awauiOffset)
    {
        SemanticModel? model = doc.GetSemanticModel();
        if (model is null || doc.SyntaxTree is null)
            return null;

        if (!doc.Mapper.TryAwauiToGenerated(awauiOffset, out int genOffset, out _))
            return null;

        RoslynSyntaxNode root = doc.SyntaxTree.GetRoot();
        ISymbol? symbol = ResolveSymbolAtGeneratedOffset(model, root, genOffset, out Microsoft.CodeAnalysis.Text.TextSpan tokenSpan);
        if (symbol is null || IsSyntheticSymbol(symbol))
            return null;

        string sig = symbol.ToDisplayString(HoverFormat);
        string? xmlDoc = ProjectContext.ExtractXmlSummary(symbol.GetDocumentationCommentXml());
        if (string.IsNullOrEmpty(xmlDoc)
            && symbol.Locations.Any(l => l.IsInSource && ReactiveMemberProjection.IsGeneratedReactiveTree(l.SourceTree)))
        {
            ISymbol? sourceMember = ReactiveMemberProjection.TryFindReactiveSourceMember(symbol);
            if (sourceMember is not null)
                xmlDoc = ProjectContext.ExtractXmlSummary(sourceMember.GetDocumentationCommentXml());
        }

        var sb = new StringBuilder();
        sb.AppendLine("```csharp");
        sb.AppendLine(sig);
        sb.Append("```");
        if (!string.IsNullOrEmpty(xmlDoc))
        {
            sb.AppendLine();
            sb.AppendLine();
            sb.Append(xmlDoc);
        }

        LspRange? range = null;
        if (doc.Mapper.TryGeneratedToAwaui(new TextSpan(tokenSpan.Start, tokenSpan.Length), out TextSpan awauiSpan, out _))
        {
            range = SourceMapper.SpanToRange(doc.Mapper.AwauiSource, awauiSpan);
        }

        return new LspHover(sb.ToString(), range);
    }

    // ------------------------------------------------------------------
    // 3. Go to Definition (`.awaui` <-> `.cs` <-> `.awaui`)
    // ------------------------------------------------------------------

    public static IReadOnlyList<LspLocation> GetDefinitions(ProjectedDocument doc, int awauiOffset)
    {
        SemanticModel? model = doc.GetSemanticModel();
        if (model is null || doc.SyntaxTree is null)
            return Array.Empty<LspLocation>();

        if (!doc.Mapper.TryAwauiToGenerated(awauiOffset, out int genOffset, out _))
            return Array.Empty<LspLocation>();

        RoslynSyntaxNode root = doc.SyntaxTree.GetRoot();
        ISymbol? symbol = ResolveSymbolAtGeneratedOffset(model, root, genOffset, out _);
        if (symbol is null || IsSyntheticSymbol(symbol))
            return Array.Empty<LspLocation>();

        return MapSymbolDeclarationLocations(doc, symbol, mapSyntheticReactiveToSource: true);
    }

    // ------------------------------------------------------------------
    // 4. Find References & Cross-File Rename
    // ------------------------------------------------------------------

    public static IReadOnlyList<LspLocation> GetReferences(ProjectedDocument doc, int awauiOffset, bool includeDeclaration)
    {
        SemanticModel? model = doc.GetSemanticModel();
        if (model is null || doc.SyntaxTree is null || doc.RoslynCompilation is null)
            return Array.Empty<LspLocation>();

        if (!doc.Mapper.TryAwauiToGenerated(awauiOffset, out int genOffset, out _))
            return Array.Empty<LspLocation>();

        ISymbol? target = ResolveSymbolAtGeneratedOffset(model, doc.SyntaxTree.GetRoot(), genOffset, out _);
        if (target is null || IsSyntheticSymbol(target))
            return Array.Empty<LspLocation>();

        target = target.OriginalDefinition;
        var results = new List<LspLocation>();
        var seen = new HashSet<(string Uri, int Line, int Char)>();

        void AddLocation(LspLocation loc)
        {
            if (seen.Add((loc.Uri, loc.Range.Start.Line, loc.Range.Start.Character)))
                results.Add(loc);
        }

        if (includeDeclaration)
        {
            foreach (LspLocation decl in MapSymbolDeclarationLocations(doc, target, mapSyntheticReactiveToSource: false))
                AddLocation(decl);
        }

        // Scan active projected tree and all real .cs trees in the compilation
        foreach (SyntaxTree tree in doc.RoslynCompilation.SyntaxTrees)
        {
            bool isActiveProjected = tree == doc.SyntaxTree;
            if (!isActiveProjected && (tree.FilePath.EndsWith(".skeleton.g.cs", StringComparison.OrdinalIgnoreCase)
                || tree.FilePath.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            SemanticModel treeModel = doc.RoslynCompilation.GetSemanticModel(tree);
            foreach (IdentifierNameSyntax id in tree.GetRoot().DescendantNodes().OfType<IdentifierNameSyntax>())
            {
                if (!string.Equals(id.Identifier.ValueText, target.Name, StringComparison.Ordinal))
                    continue;

                ISymbol? sym = treeModel.GetSymbolInfo(id).Symbol?.OriginalDefinition;
                if (sym is null || !SymbolEqualityComparer.Default.Equals(sym, target))
                    continue;

                if (isActiveProjected)
                {
                    if (doc.Mapper.TryGeneratedToAwaui(new TextSpan(id.Span.Start, id.Span.Length), out TextSpan awauiSpan, out _))
                    {
                        AddLocation(new LspLocation(doc.Uri, SourceMapper.SpanToRange(doc.Mapper.AwauiSource, awauiSpan)));
                    }
                }
                else if (!string.IsNullOrEmpty(tree.FilePath))
                {
                    FileLinePositionSpan ls = id.GetLocation().GetLineSpan();
                    AddLocation(new LspLocation(
                        PathToUri(tree.FilePath),
                        new LspRange(
                            new LspPosition(ls.StartLinePosition.Line, ls.StartLinePosition.Character),
                            new LspPosition(ls.EndLinePosition.Line, ls.EndLinePosition.Character))));
                }
            }
        }

        return results;
    }

    public static LspPrepareRenameResult? PrepareRename(ProjectedDocument doc, int awauiOffset)
    {
        SemanticModel? model = doc.GetSemanticModel();
        if (model is null || doc.SyntaxTree is null)
            return null;

        if (!doc.Mapper.TryAwauiToGenerated(awauiOffset, out int genOffset, out _))
            return null;

        ISymbol? symbol = ResolveSymbolAtGeneratedOffset(model, doc.SyntaxTree.GetRoot(), genOffset, out Microsoft.CodeAnalysis.Text.TextSpan tokenSpan);
        if (symbol is null || IsSyntheticSymbol(symbol))
            return null;

        // Only rename symbols with a real source declaration (not external metadata or synthetic reactive-only properties)
        if (!symbol.Locations.Any(l => l.IsInSource && !ReactiveMemberProjection.IsGeneratedReactiveTree(l.SourceTree)))
            return null;

        if (!doc.Mapper.TryGeneratedToAwaui(new TextSpan(tokenSpan.Start, tokenSpan.Length), out TextSpan awauiSpan, out _))
            return null;

        return new LspPrepareRenameResult(SourceMapper.SpanToRange(doc.Mapper.AwauiSource, awauiSpan), symbol.Name);
    }

    public static LspWorkspaceEdit? Rename(ProjectedDocument doc, int awauiOffset, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName) || !SyntaxFacts.IsValidIdentifier(newName))
            return null;

        IReadOnlyList<LspLocation> refs = GetReferences(doc, awauiOffset, includeDeclaration: true);
        if (refs.Count == 0)
            return null;

        var changes = new Dictionary<string, List<LspTextEdit>>(StringComparer.Ordinal);
        foreach (LspLocation loc in refs)
        {
            // Never emit a zero-width (0,0)-(0,0) sentinel edit (e.g., component file-level jump target),
            // which would otherwise prepend newName at offset 0 of a .awaui file and corrupt it.
            if (loc.Range.Start.Line == loc.Range.End.Line && loc.Range.Start.Character == loc.Range.End.Character)
                continue;

            if (!changes.TryGetValue(loc.Uri, out List<LspTextEdit>? list))
            {
                list = new List<LspTextEdit>();
                changes[loc.Uri] = list;
            }
            list.Add(new LspTextEdit(loc.Range, newName));
        }

        if (changes.Count == 0)
            return null;

        var readonlyChanges = new Dictionary<string, IReadOnlyList<LspTextEdit>>(changes.Count, StringComparer.Ordinal);
        foreach (var kv in changes)
            readonlyChanges[kv.Key] = kv.Value;

        return new LspWorkspaceEdit(readonlyChanges);
    }

    // ------------------------------------------------------------------
    // 5. Mapped Roslyn Diagnostics (`CSxxxx`)
    // ------------------------------------------------------------------

    public static void CollectRoslynDiagnostics(ProjectedDocument doc, List<LspDiagnostic> output)
    {
        SemanticModel? model = doc.GetSemanticModel();
        if (model is null || doc.SyntaxTree is null || doc.Project is null)
            return;

        // Skip Roslyn diagnostics if the project has no AwAUI.UI reference (e.g., unrestored fallback)
        if (doc.RoslynCompilation?.GetTypeByMetadataName("AwAUI.UI.Node") is null)
            return;

        // If markup has severe syntax errors or mid-typing incomplete expressions, avoid cascading noise
        if (doc.Compilation.Diagnostics.Any(d => d.Code is "AW4001" or "AW4013"))
            return;

        foreach (Diagnostic d in model.GetDiagnostics())
        {
            if (d.Severity == RoslynDiagnosticSeverity.Hidden)
                continue;
            if (d.Id is "CS1591" or "CS8019" or "CS0168" or "CS0219" or "CS8618")
                continue;
            if (!d.Location.IsInSource || d.Location.SourceTree != doc.SyntaxTree)
                continue;

            var genSpan = new TextSpan(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length);
            if (!doc.Mapper.TryGeneratedToAwaui(genSpan, out TextSpan awauiSpan, out _))
                continue;

            string msg = d.GetMessage();
            if (msg.Contains("__AwAUI", StringComparison.Ordinal)
                || msg.Contains("__n", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.IsMatch(msg, @"\b__n\d+\b")
                || msg.Contains("__hs", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.IsMatch(msg, @"\b__hs\d+\b"))
                continue;

            int severity = d.Severity switch
            {
                RoslynDiagnosticSeverity.Error => 1,
                RoslynDiagnosticSeverity.Warning => 2,
                _ => 3,
            };

            output.Add(new LspDiagnostic(
                SourceMapper.SpanToRange(doc.Mapper.AwauiSource, awauiSpan),
                severity,
                d.Id,
                "awaui-csharp",
                msg));
        }
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    internal static ISymbol? ResolveSymbolAtGeneratedOffset(
        SemanticModel model,
        RoslynSyntaxNode root,
        int genOffset,
        out Microsoft.CodeAnalysis.Text.TextSpan tokenSpan)
    {
        tokenSpan = default;
        if (root.FullSpan.Length == 0) return null;

        int clamped = Math.Clamp(genOffset, 0, Math.Max(0, root.FullSpan.End - 1));
        SyntaxToken token = root.FindToken(clamped);
        if (!token.Span.Contains(clamped) && clamped > 0)
        {
            SyntaxToken prev = root.FindToken(clamped - 1);
            if (prev.IsKind(SyntaxKind.IdentifierToken))
                token = prev;
        }

        if (token.Parent is null)
            return null;

        tokenSpan = token.Span;

        // Declared symbol (e.g., inside @code { int Foo() {} })
        ISymbol? declared = model.GetDeclaredSymbol(token.Parent);
        if (declared is not null)
            return declared;

        // Referenced symbol
        SymbolInfo info = model.GetSymbolInfo(token.Parent);
        if (info.Symbol is not null)
            return info.Symbol;
        if (info.CandidateSymbols.Length > 0)
            return info.CandidateSymbols[0];

        // Member access parent
        if (token.Parent.Parent is MemberAccessExpressionSyntax ma && ma.Name == token.Parent)
        {
            SymbolInfo maInfo = model.GetSymbolInfo(ma);
            if (maInfo.Symbol is not null) return maInfo.Symbol;
            if (maInfo.CandidateSymbols.Length > 0) return maInfo.CandidateSymbols[0];
        }

        // Invocation expression fallback (e.g. overloaded method call inside @onclick lambda)
        if (token.Parent.Parent is InvocationExpressionSyntax inv)
        {
            SymbolInfo invInfo = model.GetSymbolInfo(inv);
            if (invInfo.Symbol is not null) return invInfo.Symbol;
            if (invInfo.CandidateSymbols.Length > 0) return invInfo.CandidateSymbols[0];
        }

        return null;
    }

    static IReadOnlyList<LspLocation> MapSymbolDeclarationLocations(
        ProjectedDocument doc,
        ISymbol symbol,
        bool mapSyntheticReactiveToSource = false)
    {
        var locations = new List<LspLocation>();

        // If it's a component type backed by a .awaui file, jump directly to that .awaui file!
        if (symbol is INamedTypeSymbol named && doc.Project is not null)
        {
            string? awauiPath = doc.Project.TryResolveComponentSourceFile(named);
            if (!string.IsNullOrEmpty(awauiPath) && awauiPath.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
            {
                locations.Add(new LspLocation(
                    PathToUri(awauiPath),
                    new LspRange(new LspPosition(0, 0), new LspPosition(0, 0))));
                return locations;
            }
        }

        foreach (Location loc in symbol.Locations)
        {
            if (!loc.IsInSource || loc.SourceTree is null) continue;
            if (ReactiveMemberProjection.IsGeneratedReactiveTree(loc.SourceTree)) continue;

            if (loc.SourceTree == doc.SyntaxTree)
            {
                var span = new TextSpan(loc.SourceSpan.Start, loc.SourceSpan.Length);
                if (doc.Mapper.TryGeneratedToAwaui(span, out TextSpan awauiSpan, out _))
                {
                    locations.Add(new LspLocation(doc.Uri, SourceMapper.SpanToRange(doc.Mapper.AwauiSource, awauiSpan)));
                }
                continue;
            }

            FileLinePositionSpan mapped = loc.GetMappedLineSpan();
            string path = mapped.Path;
            if (string.IsNullOrEmpty(path)) path = loc.SourceTree.FilePath;
            if (string.IsNullOrEmpty(path))
                continue;

            // Member declared inside another .awaui file's @code block (backed by a synthetic .skeleton.g.cs tree)
            if (path.EndsWith(".skeleton.g.cs", StringComparison.OrdinalIgnoreCase))
            {
                string awauiPath = path.Substring(0, path.Length - ".skeleton.g.cs".Length);
                if (File.Exists(awauiPath))
                {
                    LspRange targetRange = FindSymbolRangeInAwauiFile(awauiPath, symbol.Name);
                    locations.Add(new LspLocation(PathToUri(awauiPath), targetRange));
                }
                continue;
            }

            locations.Add(new LspLocation(
                PathToUri(path),
                new LspRange(
                    new LspPosition(mapped.StartLinePosition.Line, mapped.StartLinePosition.Character),
                    new LspPosition(mapped.EndLinePosition.Line, mapped.EndLinePosition.Character))));
        }

        if (locations.Count == 0
            && mapSyntheticReactiveToSource
            && symbol.Locations.Any(l => l.IsInSource && ReactiveMemberProjection.IsGeneratedReactiveTree(l.SourceTree)))
        {
            ISymbol? sourceMember = ReactiveMemberProjection.TryFindReactiveSourceMember(symbol);
            if (sourceMember is not null)
                return MapSymbolDeclarationLocations(doc, sourceMember, mapSyntheticReactiveToSource: false);
        }

        if (locations.Count == 0)
        {
            LspLocation? metadataLoc = MetadataAsSourceGenerator.TryGetLocation(symbol);
            if (metadataLoc is LspLocation mloc)
                locations.Add(mloc);
        }

        return locations;
    }

    static IReadOnlyList<LspCompletionItem> FormatSymbolCompletions(
        IEnumerable<ISymbol> symbols,
        string prefix,
        bool includeStaticOnly)
    {
        var items = new List<LspCompletionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (ISymbol sym in symbols)
        {
            if (IsSyntheticSymbol(sym)) continue;
            if (includeStaticOnly && !sym.IsStatic) continue;
            if (sym is IMethodSymbol m && m.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet
                or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.Constructor or MethodKind.StaticConstructor
                or MethodKind.UserDefinedOperator or MethodKind.Conversion)
            {
                continue;
            }

            string name = sym.Name;
            if (string.IsNullOrEmpty(name)) continue;
            if (prefix.Length > 0 && !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!seen.Add(name)) continue;

            int kind = sym switch
            {
                ILocalSymbol or IParameterSymbol => LspCompletionKind.Variable,
                IFieldSymbol f => f.IsConst ? LspCompletionKind.Constant : LspCompletionKind.Field,
                IPropertySymbol => LspCompletionKind.Property,
                IMethodSymbol => LspCompletionKind.Method,
                IEventSymbol => LspCompletionKind.Event,
                INamedTypeSymbol nt => nt.TypeKind switch
                {
                    TypeKind.Interface => LspCompletionKind.Interface,
                    TypeKind.Enum => LspCompletionKind.Enum,
                    TypeKind.Struct => LspCompletionKind.Struct,
                    _ => LspCompletionKind.Class,
                },
                INamespaceSymbol => LspCompletionKind.Module,
                ITypeParameterSymbol => LspCompletionKind.TypeParameter,
                _ => LspCompletionKind.Text,
            };

            string detail = sym.ToDisplayString(ShortDetailFormat);
            string? doc = ProjectContext.ExtractXmlSummary(sym.GetDocumentationCommentXml());
            int sortBucket = sym switch
            {
                ILocalSymbol or IParameterSymbol => 0,
                IPropertySymbol or IFieldSymbol => 1,
                IMethodSymbol => 2,
                INamedTypeSymbol => 3,
                _ => 4,
            };

            items.Add(new LspCompletionItem(
                Label: name,
                Kind: kind,
                Detail: detail,
                InsertText: name,
                InsertTextFormat: 1,
                Documentation: doc,
                SortText: $"{sortBucket}_{name}"));
        }

        items.Sort((a, b) => string.CompareOrdinal(a.SortText ?? a.Label, b.SortText ?? b.Label));
        if (items.Count > 150)
            items.RemoveRange(150, items.Count - 150);

        return items;
    }

    static bool TryExtractMemberAccessBefore(string text, int offset, out string receiver, out string memberPrefix)
    {
        receiver = string.Empty;
        memberPrefix = string.Empty;
        int i = Math.Clamp(offset, 0, text.Length);

        // Scan trailing partial member identifier
        int idStart = i;
        while (idStart > 0 && (char.IsLetterOrDigit(text[idStart - 1]) || text[idStart - 1] == '_'))
            idStart--;
        memberPrefix = text.Substring(idStart, i - idStart);

        int dotPos = idStart - 1;
        while (dotPos >= 0 && char.IsWhiteSpace(text[dotPos])) dotPos--;
        if (dotPos < 0 || text[dotPos] != '.')
            return false;

        int exprEnd = dotPos;
        if (exprEnd > 0 && (text[exprEnd - 1] == '?' || text[exprEnd - 1] == '!'))
            exprEnd--;

        // Walk back through balanced receiver expression: identifiers, dots, (), [], <>
        int pos = exprEnd - 1;
        int parenDepth = 0;
        int bracketDepth = 0;
        int angleDepth = 0;
        while (pos >= 0)
        {
            char c = text[pos];
            if (c == ')') { parenDepth++; pos--; continue; }
            if (c == '(')
            {
                if (parenDepth == 0) break;
                parenDepth--; pos--; continue;
            }
            if (c == ']') { bracketDepth++; pos--; continue; }
            if (c == '[')
            {
                if (bracketDepth == 0) break;
                bracketDepth--; pos--; continue;
            }
            if (c == '>') { angleDepth++; pos--; continue; }
            if (c == '<')
            {
                if (angleDepth == 0) break;
                angleDepth--; pos--; continue;
            }
            if (parenDepth > 0 || bracketDepth > 0 || angleDepth > 0) { pos--; continue; }
            if (char.IsLetterOrDigit(c) || c is '_' or '.' or '?' or '!') { pos--; continue; }
            break;
        }

        int exprStart = pos + 1;
        if (exprStart >= exprEnd)
            return false;

        receiver = text.Substring(exprStart, exprEnd - exprStart).Trim();
        return receiver.Length > 0;
    }

    static string ExtractTrailingIdentifier(string text, int offset)
    {
        int i = Math.Clamp(offset, 0, text.Length);
        int start = i;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
            start--;
        return text.Substring(start, i - start);
    }

    static bool IsSyntheticSymbol(ISymbol symbol)
    {
        string name = symbol.Name;
        return name.StartsWith("__", StringComparison.Ordinal)
            || name.StartsWith("<", StringComparison.Ordinal)
            || name is "PropsEqual" or "AdoptProps" or "CanAdoptProps" or "ScopedStyleSheet" or "GlobalStyleSheet"
                or "StyleSheetSource" or "GlobalStyleSheetSource";
    }

    static LspRange FindSymbolRangeInAwauiFile(string awauiPath, string symbolName)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(symbolName))
            {
                string[] lines = File.ReadAllLines(awauiPath);
                for (int i = 0; i < lines.Length; i++)
                {
                    int col = lines[i].IndexOf(symbolName, StringComparison.Ordinal);
                    while (col >= 0)
                    {
                        bool leftOk = col == 0 || !(char.IsLetterOrDigit(lines[i][col - 1]) || lines[i][col - 1] == '_');
                        int end = col + symbolName.Length;
                        bool rightOk = end >= lines[i].Length || !(char.IsLetterOrDigit(lines[i][end]) || lines[i][end] == '_');
                        if (leftOk && rightOk)
                            return new LspRange(new LspPosition(i, col), new LspPosition(i, end));
                        col = lines[i].IndexOf(symbolName, col + 1, StringComparison.Ordinal);
                    }
                }
            }
        }
        catch { }
        return new LspRange(new LspPosition(0, 0), new LspPosition(0, 0));
    }

    internal static string PathToUri(string filePath)
    {
        try
        {
            string full = Path.GetFullPath(filePath);
            if (full.Length >= 2 && full[1] == ':' && char.IsLower(full[0]))
                full = char.ToUpperInvariant(full[0]) + full.Substring(1);
            return new Uri(full).AbsoluteUri;
        }
        catch { return "file:///" + filePath.Replace('\\', '/').TrimStart('/'); }
    }
}
