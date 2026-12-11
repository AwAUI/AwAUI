using System;
using System.Collections.Generic;
using AwAUI.LanguageServer.Workspace;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.CodeGen;
using AwAUI.Markup.Compiler.Syntax;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using MarkupSyntaxNode = AwAUI.Markup.Compiler.Syntax.SyntaxNode;
using RoslynSyntaxNode = Microsoft.CodeAnalysis.SyntaxNode;
using RoslynTextSpan = Microsoft.CodeAnalysis.Text.TextSpan;

namespace AwAUI.LanguageServer.Analysis;

/// <summary>
/// Produces LSP delta-encoded semantic tokens (<c>textDocument/semanticTokens/full</c>)
/// combining AwAUI markup AST (components, directive attributes, control flow, Tailwind variants)
/// with full Roslyn symbol classification across every mapped C# region (<c>@code</c>, <c>@{}</c>,
/// <c>@()</c>, <c>@if</c>/<c>@foreach</c>, <c>@onclick</c>, <c>@bind</c>, <c>@using</c>, and reactive <c>State&lt;T&gt;</c>).
/// </summary>
internal static class SemanticTokensProvider
{
    public static readonly string[] TokenTypes =
    {
        "namespace",     // 0
        "type",          // 1
        "class",         // 2
        "interface",     // 3
        "enum",          // 4
        "struct",        // 5
        "typeParameter", // 6
        "property",      // 7
        "method",        // 8
        "variable",      // 9
        "parameter",     // 10
        "keyword",       // 11
        "string",        // 12
        "decorator",     // 13
    };

    public static readonly string[] TokenModifiers =
    {
        "declaration",   // bit 0 (1)
        "readonly",      // bit 1 (2)
        "static",        // bit 2 (4)
        "modification",  // bit 3 (8) - reactive State<T> / Computed<T>
    };

    readonly record struct RawToken(int Line, int StartChar, int Length, int Type, int Modifiers);

    public static int[] Encode(ProjectedDocument doc)
    {
        var tokens = new List<RawToken>(256);
        SourceText source = doc.Mapper.AwauiSource;
        DocumentSyntax root = doc.Compilation.Analysis.Tree.Root;

        Walk(root.Items, source, tokens);

        // Full Roslyn semantic classification across all mapped C# regions
        SemanticModel? model = doc.GetSemanticModel();
        if (model is not null && doc.SyntaxTree is not null)
        {
            RoslynSyntaxNode csRoot = doc.SyntaxTree.GetRoot();
            EmitRoslynTokens(doc, source, model, csRoot, tokens);
        }

        if (tokens.Count == 0)
            return Array.Empty<int>();

        tokens.Sort((a, b) =>
        {
            int c = a.Line.CompareTo(b.Line);
            if (c != 0) return c;
            c = a.StartChar.CompareTo(b.StartChar);
            return c != 0 ? c : a.Length.CompareTo(b.Length);
        });

        // Deduplicate overlapping tokens (keep first/most specific)
        var encoded = new List<int>(tokens.Count * 5);
        int prevLine = 0;
        int prevChar = 0;
        int lastLine = -1;
        int lastEnd = -1;

        foreach (RawToken t in tokens)
        {
            if (t.Length <= 0) continue;
            if (t.Line == lastLine && t.StartChar < lastEnd) continue;

            int deltaLine = t.Line - prevLine;
            int deltaStart = deltaLine == 0 ? t.StartChar - prevChar : t.StartChar;
            encoded.Add(deltaLine);
            encoded.Add(deltaStart);
            encoded.Add(t.Length);
            encoded.Add(t.Type);
            encoded.Add(t.Modifiers);

            prevLine = t.Line;
            prevChar = t.StartChar;
            lastLine = t.Line;
            lastEnd = t.StartChar + t.Length;
        }

        return encoded.ToArray();
    }

    static void EmitRoslynTokens(
        ProjectedDocument doc,
        SourceText source,
        SemanticModel model,
        RoslynSyntaxNode csRoot,
        List<RawToken> tokens)
    {
        string rawSource = source.Text;
        int csLength = csRoot.FullSpan.End;

        foreach (SourceMapping m in doc.Mapper.Mappings)
        {
            if (m.AwauiSpan.Length <= 0 || m.GeneratedSpan.Length <= 0)
                continue;
            if (m.GeneratedSpan.Start < 0 || m.GeneratedSpan.End > csLength)
                continue;

            var genSpan = new RoslynTextSpan(m.GeneratedSpan.Start, m.GeneratedSpan.Length);
            foreach (SyntaxToken tok in csRoot.DescendantTokens(genSpan))
            {
                if (!tok.IsKind(SyntaxKind.IdentifierToken))
                    continue;
                if (tok.Span.Start < genSpan.Start || tok.Span.End > genSpan.End)
                    continue;

                int relOffset = tok.Span.Start - m.GeneratedSpan.Start;
                int awauiStart = m.AwauiSpan.Start + relOffset;
                int awauiLen = tok.Span.Length;
                if (awauiStart < 0 || awauiStart + awauiLen > rawSource.Length)
                    continue;

                // Verify the mapped slice actually matches the C# token (guards against synthetic wrapper tokens)
                if (!rawSource.AsSpan(awauiStart, awauiLen).Equals(tok.Text.AsSpan(), StringComparison.Ordinal))
                    continue;

                RoslynSyntaxNode? parent = tok.Parent;
                if (parent is null) continue;

                bool isDeclaration = false;
                ISymbol? sym = model.GetDeclaredSymbol(parent);
                if (sym is not null)
                {
                    isDeclaration = true;
                }
                else
                {
                    SymbolInfo info = model.GetSymbolInfo(parent);
                    sym = info.Symbol ?? (info.CandidateSymbols.Length > 0 ? info.CandidateSymbols[0] : null);
                }

                if (sym is null) continue;

                int? tokType = sym switch
                {
                    INamespaceSymbol => 0,
                    INamedTypeSymbol nt => nt.TypeKind switch
                    {
                        TypeKind.Interface => 3,
                        TypeKind.Enum => 4,
                        TypeKind.Struct => 5,
                        _ => 2,
                    },
                    ITypeParameterSymbol => 6,
                    IPropertySymbol => 7,
                    IEventSymbol => 7,
                    IMethodSymbol => 8,
                    IFieldSymbol => 9,
                    ILocalSymbol => 9,
                    IParameterSymbol => 10,
                    _ => null,
                };

                if (tokType is null) continue;

                int mods = 0;
                if (isDeclaration) mods |= 1;
                if (sym.IsStatic) mods |= 4;

                bool isReadOnly = sym switch
                {
                    IFieldSymbol f => f.IsReadOnly || f.IsConst,
                    IPropertySymbol p => p.IsReadOnly,
                    _ => false,
                };
                if (isReadOnly) mods |= 2;

                ITypeSymbol? valType = sym switch
                {
                    IFieldSymbol f => f.Type,
                    IPropertySymbol p => p.Type,
                    ILocalSymbol l => l.Type,
                    IParameterSymbol pr => pr.Type,
                    _ => null,
                };
                if (valType is INamedTypeSymbol valNamed && valNamed.Name is "State" or "Computed")
                    mods |= 8; // modification -> reactive highlight

                AddSpan(source, new TextSpan(awauiStart, awauiLen), tokType.Value, mods, tokens);
            }
        }
    }

    static void Walk(IReadOnlyList<MarkupSyntaxNode> nodes, SourceText source, List<RawToken> tokens)
    {
        foreach (MarkupSyntaxNode node in nodes)
        {
            switch (node)
            {
                case DirectiveSyntax d:
                    // @using / @namespace / @inherits / @implements / @typeparam / @attribute
                    AddSpan(source, new TextSpan(d.Span.Start, Math.Min(d.Name.Length + 1, d.Span.Length)), 11, 0, tokens);
                    break;

                case CodeBlockSyntax cb:
                    // @code keyword
                    if (cb.Span.Length >= 5 && source.Text.AsSpan(cb.Span.Start, 5).Equals("@code".AsSpan(), StringComparison.Ordinal))
                        AddSpan(source, new TextSpan(cb.Span.Start, 5), 11, 0, tokens);
                    break;

                case ElementSyntax elem:
                    // Only emit semantic `class` for Component tags (<Button>, <TodoRow>).
                    // Leave intrinsic HTML tags (<div>, <text>, <style>) to TextMate / native HTML Element Name
                    // so they keep the theme's authentic HTML tag color instead of C# keyword color!
                    if (elem.ElementKind == ElementKind.Component)
                    {
                        AddSpan(source, elem.OpenTagNameSpan, 2, 0, tokens); // class
                        if (elem.TypeArgumentsSpan is TextSpan ta)
                            AddSpan(source, ta, 6, 0, tokens); // typeParameter
                        if (elem.EndTagNameSpan is TextSpan endName)
                            AddSpan(source, endName, 2, 0, tokens);
                    }

                    foreach (AttributeSyntax attr in elem.Attributes)
                    {
                        if (attr.IsDirective)
                        {
                            AddSpan(source, attr.NameSpan, 13, 0, tokens); // decorator (@onclick, @bind, @key, @ref)
                        }
                        else
                        {
                            AddSpan(source, attr.NameSpan, 7, 0, tokens); // property
                            if (string.Equals(attr.Name, "class", StringComparison.OrdinalIgnoreCase)
                                && attr.Value is { Parts.Count: 1 }
                                && attr.Value.Parts[0] is AttributeLiteralSyntax lit && !string.IsNullOrEmpty(lit.Value))
                            {
                                EmitTailwindVariantTokens(source, lit, tokens);
                            }
                        }
                    }

                    Walk(elem.Children, source, tokens);
                    break;

                case FragmentSyntax frag:
                    Walk(frag.Children, source, tokens);
                    break;

                case IfSyntax ifs:
                    foreach (IfBranchSyntax br in ifs.Branches)
                    {
                        if (br.KeywordSpan is TextSpan kwSpan)
                            AddSpan(source, kwSpan, 11, 0, tokens);
                        Walk(br.Body.Nodes, source, tokens);
                    }
                    break;

                case LoopSyntax loop:
                    if (loop.KeywordSpan is TextSpan lKw)
                        AddSpan(source, lKw, 11, 0, tokens);
                    Walk(loop.Body.Nodes, source, tokens);
                    break;

                case SwitchSyntax sw:
                    if (sw.KeywordSpan is TextSpan swKw)
                        AddSpan(source, swKw, 11, 0, tokens);
                    foreach (SwitchSectionSyntax sec in sw.Sections)
                    {
                        foreach (SwitchLabelSyntax lbl in sec.Labels)
                        {
                            int kwLen = lbl.IsDefault ? 7 : 4;
                            AddSpan(source, new TextSpan(lbl.Span.Start, Math.Min(kwLen, lbl.Span.Length)), 11, 0, tokens);
                        }
                        Walk(sec.Nodes, source, tokens);
                    }
                    break;

                case CodeBodySyntax body:
                    Walk(body.Nodes, source, tokens);
                    break;
            }
        }
    }

    static void EmitTailwindVariantTokens(SourceText source, AttributeLiteralSyntax lit, List<RawToken> tokens)
    {
        int contentStart = CssAndTailwindIntelligence.GetLiteralInnerStart(source, lit);
        foreach (var tok in CssAndTailwindIntelligence.TokenizeClasses(lit.Value))
        {
            int lastColon = tok.Token.LastIndexOf(':');
            if (lastColon > 0)
            {
                // Highlight variant prefix (e.g. `dark:hover:`) as decorator
                AddSpan(source, new TextSpan(contentStart + tok.Start, lastColon + 1), 13, 0, tokens);
            }
        }
    }

    static void AddSpan(SourceText source, TextSpan span, int type, int modifiers, List<RawToken> tokens)
    {
        if (span.Length <= 0 || span.Start < 0 || span.End > source.Length)
            return;

        LspPosition start = SourceMapper.OffsetToPosition(source, span.Start);
        LspPosition end = SourceMapper.OffsetToPosition(source, span.End);
        if (start.Line != end.Line) return; // LSP semantic tokens must be single-line

        int len = end.Character - start.Character;
        if (len > 0)
            tokens.Add(new RawToken(start.Line, start.Character, len, type, modifiers));
    }
}
