using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.CodeGen;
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
        "number",        // 14
        "comment",       // 15
        "tag",           // 16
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

        // Full Roslyn semantic classification across all mapped C# regions.
        // Fall back to syntactic C# parsing when no Roslyn compilation exists yet (standalone files / pre-build),
        // so C# keywords, strings, numbers and comments always highlight immediately.
        SemanticModel? model = doc.GetSemanticModel();
        SyntaxTree? csTree = doc.SyntaxTree
            ?? (!string.IsNullOrEmpty(doc.Compilation.GeneratedCode)
                ? CSharpSyntaxTree.ParseText(doc.Compilation.GeneratedCode)
                : null);
        if (csTree is not null)
        {
            RoslynSyntaxNode csRoot = csTree.GetRoot();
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
        SemanticModel? model,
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
            EmitTriviaComments(csRoot.DescendantTrivia(genSpan), genSpan, m, source, rawSource, tokens);

            foreach (SyntaxToken tok in csRoot.DescendantTokens(genSpan))
            {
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

                if (tok.IsKeyword())
                {
                    AddSpan(source, new TextSpan(awauiStart, awauiLen), 11, 0, tokens); // keyword
                    continue;
                }

                if (tok.Kind() is SyntaxKind.StringLiteralToken
                    or SyntaxKind.CharacterLiteralToken
                    or SyntaxKind.InterpolatedStringStartToken
                    or SyntaxKind.InterpolatedVerbatimStringStartToken
                    or SyntaxKind.InterpolatedSingleLineRawStringStartToken
                    or SyntaxKind.InterpolatedMultiLineRawStringStartToken
                    or SyntaxKind.InterpolatedStringTextToken
                    or SyntaxKind.InterpolatedStringEndToken
                    or SyntaxKind.InterpolatedRawStringEndToken
                    or SyntaxKind.SingleLineRawStringLiteralToken
                    or SyntaxKind.MultiLineRawStringLiteralToken
                    or SyntaxKind.Utf8StringLiteralToken)
                {
                    AddMultilineSpan(source, new TextSpan(awauiStart, awauiLen), 12, 0, tokens); // string
                    continue;
                }

                if (tok.IsKind(SyntaxKind.NumericLiteralToken))
                {
                    AddSpan(source, new TextSpan(awauiStart, awauiLen), 14, 0, tokens); // number
                    continue;
                }

                if (!tok.IsKind(SyntaxKind.IdentifierToken))
                    continue;

                RoslynSyntaxNode? parent = tok.Parent;
                if (parent is null) continue;

                // Contextual keywords (`var`, `async`, `await`, etc.) when parsed as identifiers in syntactic positions.
                if (tok.Text == "var" && parent is Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax idName && idName.IsVar)
                {
                    AddSpan(source, new TextSpan(awauiStart, awauiLen), 11, 0, tokens); // keyword
                    continue;
                }

                if (model is null)
                    continue;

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
                else if (sym is IPropertySymbol && (IComponentSymbolContract.HasReactiveAttribute(sym)
                    || sym.Locations.Any(l => l.IsInSource && ReactiveMemberProjection.IsGeneratedReactiveTree(l.SourceTree))))
                    mods |= 8; // modification -> [State]/[Motion]/[Computed] reactive highlight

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

                case CommentSyntax comment:
                    AddMultilineSpan(source, comment.Span, 15, 0, tokens); // comment
                    break;

                case StyleBlockSyntax style:
                    EmitStyleBlockTokens(style, source, tokens);
                    break;

                case ExpressionSyntax expr:
                    if (expr.Span.Length >= 1 && source.Text[expr.Span.Start] == '@')
                        AddSpan(source, new TextSpan(expr.Span.Start, 1), 11, 0, tokens); // @ transition keyword
                    break;

                case StatementBlockSyntax stmt:
                    if (stmt.Span.Length >= 1 && source.Text[stmt.Span.Start] == '@')
                        AddSpan(source, new TextSpan(stmt.Span.Start, 1), 11, 0, tokens); // @ transition keyword
                    Walk(stmt.Body.Nodes, source, tokens);
                    break;

                case ElementSyntax elem:
                    if (elem.ElementKind == ElementKind.Component)
                    {
                        AddSpan(source, elem.OpenTagNameSpan, 2, 0, tokens); // class
                        if (elem.TypeArgumentsSpan is TextSpan ta)
                            AddSpan(source, ta, 6, 0, tokens); // typeParameter
                        if (elem.EndTagNameSpan is TextSpan endName)
                            AddSpan(source, endName, 2, 0, tokens);
                    }
                    else
                    {
                        AddSpan(source, elem.OpenTagNameSpan, 16, 0, tokens); // tag (<div>, <text>, ...)
                        if (elem.EndTagNameSpan is TextSpan endName)
                            AddSpan(source, endName, 16, 0, tokens);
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
                            if (attr.Value is { } attrVal)
                                EmitAttributeValueTokens(attr, attrVal, source, tokens);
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

    static void EmitTriviaComments(
        IEnumerable<SyntaxTrivia> triviaList,
        RoslynTextSpan genSpan,
        SourceMapping mapping,
        SourceText source,
        string rawSource,
        List<RawToken> tokens)
    {
        foreach (SyntaxTrivia trivia in triviaList)
        {
            if (trivia.Kind() is not (SyntaxKind.SingleLineCommentTrivia
                or SyntaxKind.MultiLineCommentTrivia
                or SyntaxKind.SingleLineDocumentationCommentTrivia
                or SyntaxKind.MultiLineDocumentationCommentTrivia))
            {
                continue;
            }
            if (trivia.Span.Start < genSpan.Start || trivia.Span.End > genSpan.End)
                continue;
            int relOffset = trivia.Span.Start - mapping.GeneratedSpan.Start;
            int awauiStart = mapping.AwauiSpan.Start + relOffset;
            int awauiLen = trivia.Span.Length;
            if (awauiStart < 0 || awauiStart + awauiLen > rawSource.Length)
                continue;
            if (!rawSource.AsSpan(awauiStart, awauiLen).Equals(trivia.ToString().AsSpan(), StringComparison.Ordinal))
                continue;
            AddMultilineSpan(source, new TextSpan(awauiStart, awauiLen), 15, 0, tokens);
        }
    }

    static void EmitAttributeValueTokens(AttributeSyntax attr, AttributeValueSyntax attrVal, SourceText source, List<RawToken> tokens)
    {
        bool isClass = string.Equals(attr.Name, "class", StringComparison.OrdinalIgnoreCase);
        // For quoted pure-literal attributes, color the full quoted string (or split around Tailwind variant prefixes).
        if (attrVal.Parts.Count == 1 && attrVal.Parts[0] is AttributeLiteralSyntax lit)
        {
            if (isClass && !string.IsNullOrEmpty(lit.Value))
            {
                int contentStart = CssAndTailwindIntelligence.GetLiteralInnerStart(source, lit);
                int cursor = attrVal.Span.Start;
                int end = attrVal.Span.End;
                foreach (var tok in CssAndTailwindIntelligence.TokenizeClasses(lit.Value))
                {
                    int lastColon = tok.Token.LastIndexOf(':');
                    if (lastColon <= 0) continue;
                    int varStart = contentStart + tok.Start;
                    int varLen = lastColon + 1;
                    if (varStart > cursor)
                        AddMultilineSpan(source, new TextSpan(cursor, varStart - cursor), 12, 0, tokens);
                    AddSpan(source, new TextSpan(varStart, varLen), 13, 0, tokens); // decorator
                    cursor = varStart + varLen;
                }
                if (end > cursor)
                    AddMultilineSpan(source, new TextSpan(cursor, end - cursor), 12, 0, tokens);
                return;
            }
            AddMultilineSpan(source, attrVal.Span, 12, 0, tokens); // string
            return;
        }

        // Mixed literal + @expr attribute values: highlight literal chunks as strings and @ markers as keywords.
        foreach (MarkupSyntaxNode part in attrVal.Parts)
        {
            if (part is AttributeLiteralSyntax literalPart)
                AddMultilineSpan(source, literalPart.Span, 12, 0, tokens);
            else if (part is ExpressionSyntax exprPart && exprPart.Span.Length >= 1 && source.Text[exprPart.Span.Start] == '@')
                AddSpan(source, new TextSpan(exprPart.Span.Start, 1), 11, 0, tokens);
        }
    }

    static void EmitStyleBlockTokens(StyleBlockSyntax style, SourceText source, List<RawToken> tokens)
    {
        string text = source.Text;
        // Highlight <style ...> open tag name and </style> close tag name as tag (16).
        int openStart = style.Span.Start;
        if (openStart + 6 <= text.Length && text[openStart] == '<')
            AddSpan(source, new TextSpan(openStart + 1, 5), 16, 0, tokens);
        if (style.IsClosed && style.Span.End >= 8)
        {
            int closeTag = text.LastIndexOf("</style", style.Span.End - 1, Math.Min(16, style.Span.End - style.Span.Start), StringComparison.OrdinalIgnoreCase);
            if (closeTag >= style.Span.Start)
                AddSpan(source, new TextSpan(closeTag + 2, 5), 16, 0, tokens);
        }
        foreach (AttributeSyntax attr in style.Attributes)
        {
            AddSpan(source, attr.NameSpan, attr.IsDirective ? 13 : 7, 0, tokens);
            if (attr.Value is { } v)
                EmitAttributeValueTokens(attr, v, source, tokens);
        }

        // Lightweight CSS tokenizer for <style> body: comments, at-rules, nested selectors (@media, &:hover, ::before),
        // properties, strings, numbers/colors and functions.
        int pos = style.ContentSpan.Start;
        int end = style.ContentSpan.End;
        int braceDepth = 0;
        bool inValue = false;
        bool statementIsRuleHeader = IsCssRuleHeader(text, pos, end);
        while (pos < end)
        {
            char ch = text[pos];
            if (char.IsWhiteSpace(ch)) { pos++; continue; }

            if (ch == '/' && pos + 1 < end && text[pos + 1] == '*')
            {
                int close = text.IndexOf("*/", pos + 2, StringComparison.Ordinal);
                int cEnd = close >= 0 && close + 2 <= end ? close + 2 : end;
                AddMultilineSpan(source, new TextSpan(pos, cEnd - pos), 15, 0, tokens); // comment
                pos = cEnd;
                continue;
            }
            if (ch is '"' or '\'')
            {
                int sStart = pos++;
                while (pos < end && text[pos] != ch)
                {
                    if (text[pos] == '\\' && pos + 1 < end) pos++;
                    pos++;
                }
                if (pos < end) pos++;
                AddMultilineSpan(source, new TextSpan(sStart, pos - sStart), 12, 0, tokens); // string
                continue;
            }
            if (ch == '{')
            {
                braceDepth++;
                inValue = false;
                pos++;
                statementIsRuleHeader = IsCssRuleHeader(text, pos, end);
                continue;
            }
            if (ch == '}')
            {
                if (braceDepth > 0) braceDepth--;
                inValue = false;
                pos++;
                statementIsRuleHeader = IsCssRuleHeader(text, pos, end);
                continue;
            }
            if (ch == ';')
            {
                inValue = false;
                pos++;
                statementIsRuleHeader = IsCssRuleHeader(text, pos, end);
                continue;
            }
            if (ch == ':' && braceDepth > 0 && !statementIsRuleHeader && !inValue)
            {
                inValue = true;
                pos++;
                continue;
            }

            if (ch == '@')
            {
                int kStart = pos++;
                while (pos < end && (char.IsLetterOrDigit(text[pos]) || text[pos] == '-')) pos++;
                AddSpan(source, new TextSpan(kStart, pos - kStart), 11, 0, tokens); // keyword (@media, @keyframes)
                continue;
            }

            if (braceDepth == 0 || statementIsRuleHeader)
            {
                // Selector token: class `.foo`, id `#bar`, tag `div`, pseudo `:hover` / `::before`.
                int selStart = pos;
                if (ch == ':')
                {
                    pos++;
                    if (pos < end && text[pos] == ':') pos++;
                }
                else if (ch is '.' or '#')
                {
                    pos++;
                }
                while (pos < end && (char.IsLetterOrDigit(text[pos]) || text[pos] is '-' or '_')) pos++;
                if (pos > selStart)
                {
                    int tokType = ch is '.' or '#' ? 2 : ch == ':' ? 13 : 16;
                    AddSpan(source, new TextSpan(selStart, pos - selStart), tokType, 0, tokens);
                }
                else pos++;
                continue;
            }

            if (!inValue)
            {
                // CSS property name (`background-color`, `--custom-var`).
                int pStart = pos;
                while (pos < end && (char.IsLetterOrDigit(text[pos]) || text[pos] is '-' or '_')) pos++;
                if (pos > pStart)
                    AddSpan(source, new TextSpan(pStart, pos - pStart), 7, 0, tokens); // property
                else pos++;
                continue;
            }

            // Inside CSS property value: hex colors / numbers with units / identifiers.
            if (ch == '#' || char.IsDigit(ch) || (ch == '-' && pos + 1 < end && char.IsDigit(text[pos + 1])))
            {
                int nStart = pos++;
                while (pos < end && (char.IsLetterOrDigit(text[pos]) || text[pos] is '.' or '%')) pos++;
                AddSpan(source, new TextSpan(nStart, pos - nStart), 14, 0, tokens); // number
                continue;
            }
            if (char.IsLetter(ch) || ch == '-')
            {
                int vStart = pos;
                while (pos < end && (char.IsLetterOrDigit(text[pos]) || text[pos] is '-' or '_')) pos++;
                bool isFunc = pos < end && text[pos] == '(';
                AddSpan(source, new TextSpan(vStart, pos - vStart), isFunc ? 8 : 12, 0, tokens); // function or value
                continue;
            }

            pos++;
        }
    }

    static bool IsCssRuleHeader(string text, int pos, int end)
    {
        while (pos < end)
        {
            char ch = text[pos];
            if (ch == '/' && pos + 1 < end && text[pos + 1] == '*')
            {
                int close = text.IndexOf("*/", pos + 2, StringComparison.Ordinal);
                pos = close >= 0 && close + 2 <= end ? close + 2 : end;
                continue;
            }
            if (ch is '"' or '\'')
            {
                pos++;
                while (pos < end && text[pos] != ch)
                {
                    if (text[pos] == '\\' && pos + 1 < end) pos++;
                    pos++;
                }
                if (pos < end) pos++;
                continue;
            }
            if (ch == '{') return true;
            if (ch is ';' or '}') return false;
            pos++;
        }
        return false;
    }

    static void AddMultilineSpan(SourceText source, TextSpan span, int type, int modifiers, List<RawToken> tokens)
    {
        if (span.Length <= 0 || span.Start < 0 || span.End > source.Length)
            return;
        string text = source.Text;
        int cursor = span.Start;
        int end = span.End;
        while (cursor < end)
        {
            int nl = text.IndexOf('\n', cursor, end - cursor);
            int lineEnd = nl < 0 ? end : nl;
            int trimmedEnd = lineEnd > cursor && text[lineEnd - 1] == '\r' ? lineEnd - 1 : lineEnd;
            if (trimmedEnd > cursor)
                AddSpan(source, new TextSpan(cursor, trimmedEnd - cursor), type, modifiers, tokens);
            if (nl < 0) break;
            cursor = nl + 1;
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
