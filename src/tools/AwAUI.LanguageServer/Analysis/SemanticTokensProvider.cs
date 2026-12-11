using System;
using System.Collections.Generic;
using AwAUI.LanguageServer.Workspace;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.CodeGen;
using AwAUI.Markup.Compiler.Syntax;
using Microsoft.CodeAnalysis;
using MarkupSyntaxNode = AwAUI.Markup.Compiler.Syntax.SyntaxNode;
using RoslynSyntaxNode = Microsoft.CodeAnalysis.SyntaxNode;

namespace AwAUI.LanguageServer.Analysis;

/// <summary>
/// Produces LSP delta-encoded semantic tokens (<c>textDocument/semanticTokens/full</c>)
/// distinguishing components vs intrinsic elements, directive attributes, control flow,
/// C# reactive <c>State&lt;T&gt;</c> members, and Tailwind variants.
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
        "modification",  // bit 3 (8) - used to highlight reactive State<T>/Computed<T>
    };

    readonly record struct RawToken(int Line, int StartChar, int Length, int Type, int Modifiers);

    public static int[] Encode(ProjectedDocument doc)
    {
        var tokens = new List<RawToken>(128);
        SourceText source = doc.Mapper.AwauiSource;
        DocumentSyntax root = doc.Compilation.Analysis.Tree.Root;

        Walk(root.Items, source, tokens);

        // Enrich mapped C# expressions with Roslyn symbol semantic types (e.g. reactive State<T> highlighting)
        SemanticModel? model = doc.GetSemanticModel();
        if (model is not null && doc.SyntaxTree is not null)
        {
            RoslynSyntaxNode csRoot = doc.SyntaxTree.GetRoot();
            foreach (SourceMapping m in doc.Mapper.Mappings)
            {
                if (m.Kind is not (SourceMappingKind.Expression or SourceMappingKind.AttributeValueExpression))
                    continue;
                if (m.AwauiSpan.Length <= 0 || m.AwauiSpan.Length > 80)
                    continue;

                ISymbol? sym = RoslynIntelliSense.ResolveSymbolAtGeneratedOffset(model, csRoot, m.GeneratedSpan.Start, out _);
                if (sym is null) continue;

                int? tokType = sym switch
                {
                    ILocalSymbol => 9,
                    IParameterSymbol => 10,
                    IPropertySymbol => 7,
                    IFieldSymbol => 9,
                    IMethodSymbol => 8,
                    INamedTypeSymbol => 2,
                    _ => null,
                };
                if (tokType is null) continue;

                int mods = 0;
                ITypeSymbol? valType = sym switch
                {
                    IFieldSymbol f => f.Type,
                    IPropertySymbol p => p.Type,
                    ILocalSymbol l => l.Type,
                    _ => null,
                };
                if (valType is INamedTypeSymbol nt && nt.Name is "State" or "Computed")
                    mods |= 8; // modification -> reactive highlight

                AddSpan(source, m.AwauiSpan, tokType.Value, mods, tokens);
            }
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

    static void Walk(IReadOnlyList<MarkupSyntaxNode> nodes, SourceText source, List<RawToken> tokens)
    {
        foreach (MarkupSyntaxNode node in nodes)
        {
            switch (node)
            {
                case DirectiveSyntax d:
                    // @using / @namespace / etc.
                    AddSpan(source, new TextSpan(d.Span.Start, Math.Min(d.Name.Length + 1, d.Span.Length)), 11, 0, tokens);
                    break;

                case ElementSyntax elem:
                    int tagTokenType = elem.ElementKind == ElementKind.Component ? 2 : 11; // class vs keyword
                    AddSpan(source, elem.OpenTagNameSpan, tagTokenType, 0, tokens);
                    if (elem.TypeArgumentsSpan is TextSpan ta)
                        AddSpan(source, ta, 6, 0, tokens); // typeParameter
                    if (elem.EndTagNameSpan is TextSpan endName)
                        AddSpan(source, endName, tagTokenType, 0, tokens);

                    foreach (AttributeSyntax attr in elem.Attributes)
                    {
                        if (attr.IsDirective)
                        {
                            AddSpan(source, attr.NameSpan, 13, 0, tokens); // decorator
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
