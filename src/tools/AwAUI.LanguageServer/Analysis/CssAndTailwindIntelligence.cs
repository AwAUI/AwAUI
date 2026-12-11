using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using AwAUI.Css;
using AwAUI.Css.Introspection;
using AwAUI.Css.Selectors;
using AwAUI.Css.Syntax;
using AwAUI.Css.Values;
using AwAUI.LanguageServer.Workspace;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.Syntax;
using AwAUI.Tailwind;

namespace AwAUI.LanguageServer.Analysis;

/// <summary>
/// Full CSS4 and Tailwind v4 IDE intelligence backed directly by <see cref="CssPropertyRegistry"/>,
/// <see cref="CssValueIntrospection"/>, <see cref="CssColorParser"/>, <see cref="SelectorParser"/>,
/// and <see cref="TailwindIntrospection"/>.
/// </summary>
internal static class CssAndTailwindIntelligence
{
    static readonly string[] CommonRootTailwindHints =
    {
        "flex", "inline-flex", "grid", "block", "inline-block", "hidden",
        "flex-row", "flex-col", "flex-wrap", "flex-1",
        "items-center", "items-start", "items-end", "items-stretch",
        "justify-center", "justify-between", "justify-start", "justify-end",
        "gap-1", "gap-2", "gap-3", "gap-4", "gap-6", "gap-8",
        "p-1", "p-2", "p-3", "p-4", "p-6", "px-3", "px-4", "py-2",
        "m-2", "m-4", "mx-auto",
        "w-full", "h-full", "min-h-screen",
        "text-xs", "text-sm", "text-base", "text-lg", "text-xl", "text-2xl",
        "font-medium", "font-semibold", "font-bold",
        "text-white", "text-slate-900", "bg-white", "bg-slate-900", "bg-blue-600",
        "rounded", "rounded-md", "rounded-lg", "rounded-xl", "rounded-full",
        "border", "shadow", "shadow-md", "shadow-lg",
        "opacity-50", "cursor-pointer", "transition",
        "hover:", "focus:", "active:", "disabled:", "dark:", "sm:", "md:", "lg:", "xl:",
    };

    // ------------------------------------------------------------------
    // CSS Completions (inside <style> or inline style="...")
    // ------------------------------------------------------------------

    public static IReadOnlyList<LspCompletionItem> GetCssCompletions(
        string cssText,
        int relativeOffset,
        bool isInlineStyle,
        SourceText? documentSource = null,
        int blockContentStart = 0)
    {
        int clamped = Math.Clamp(relativeOffset, 0, cssText.Length);
        string before = cssText.Substring(0, clamped);
        LspRange? MakeReplaceRange(int tokenStartInCss) =>
            documentSource is not null
                ? SourceMapper.SpanToRange(documentSource, TextSpan.FromBounds(blockContentStart + tokenStartInCss, blockContentStart + clamped))
                : null;

        // 1. Inside a comment -> no completions
        int lastCommentOpen = before.LastIndexOf("/*", StringComparison.Ordinal);
        int lastCommentClose = before.LastIndexOf("*/", StringComparison.Ordinal);
        if (lastCommentOpen > lastCommentClose)
            return Array.Empty<LspCompletionItem>();

        // Determine brace nesting depth (for <style> blocks)
        int braceDepth = 0;
        int lastBraceOpen = -1;
        int lastBraceClose = -1;
        for (int i = 0; i < before.Length; i++)
        {
            char c = before[i];
            if (c == '{') { braceDepth++; lastBraceOpen = i; }
            else if (c == '}') { braceDepth = Math.Max(0, braceDepth - 1); lastBraceClose = i; }
        }

        // 2. Check if inside @media (...) or @container (...) parentheses
        if (!isInlineStyle && TryGetAtRuleParenContext(before, out string? atRuleName))
        {
            if (string.Equals(atRuleName, "media", StringComparison.OrdinalIgnoreCase))
                return BuildSimpleItems(CssPropertyRegistry.MediaFeatures, LspCompletionKind.Property, "CSS media feature");
            if (string.Equals(atRuleName, "container", StringComparison.OrdinalIgnoreCase))
                return BuildSimpleItems(CssPropertyRegistry.ContainerFeatures, LspCompletionKind.Property, "CSS container feature");
        }

        // 3. Check if typing an @-rule at top-level or nested rule start
        if (!isInlineStyle && TryGetTrailingToken(before, '@', out string atPrefix))
        {
            LspRange? replaceRange = MakeReplaceRange(clamped - atPrefix.Length);
            var items = new List<LspCompletionItem>();
            foreach (string rule in CssPropertyRegistry.AtRules)
            {
                if (rule.StartsWith(atPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string insert = rule + " ";
                    items.Add(new LspCompletionItem(
                        Label: rule,
                        Kind: LspCompletionKind.Keyword,
                        Detail: "CSS at-rule",
                        InsertText: insert,
                        InsertTextFormat: 1,
                        TextEdit: replaceRange is LspRange r ? new LspTextEdit(r, insert) : null));
                }
            }
            return items;
        }

        // 4. Inside selector (outside braces in <style>)
        if (!isInlineStyle && braceDepth == 0)
        {
            int colonIdx = before.LastIndexOf(':');
            int stopIdx = Math.Max(lastBraceClose, Math.Max(before.LastIndexOf(';'), before.LastIndexOf(',')));
            if (colonIdx > stopIdx)
            {
                bool isDoubleColon = colonIdx > 0 && before[colonIdx - 1] == ':';
                int start = isDoubleColon ? colonIdx - 1 : colonIdx;
                string prefix = before.Substring(start);
                LspRange? replaceRange = MakeReplaceRange(start);
                var items = new List<LspCompletionItem>();
                if (isDoubleColon)
                {
                    if ("::deep".StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        items.Add(new LspCompletionItem(
                            "::deep", LspCompletionKind.Keyword, "AwAUI scoped CSS deep combinator", "::deep ", 1,
                            TextEdit: replaceRange is LspRange r ? new LspTextEdit(r, "::deep ") : null));
                    }
                    foreach (string pe in CssPropertyRegistry.PseudoElements)
                    {
                        if (pe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            items.Add(new LspCompletionItem(
                                pe, LspCompletionKind.Keyword, "CSS pseudo-element", pe, 1,
                                TextEdit: replaceRange is LspRange r ? new LspTextEdit(r, pe) : null));
                    }
                }
                else
                {
                    foreach (string pc in CssPropertyRegistry.PseudoClasses)
                    {
                        if (pc.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            items.Add(new LspCompletionItem(
                                pc, LspCompletionKind.Keyword, "CSS pseudo-class", pc, 1,
                                TextEdit: replaceRange is LspRange r ? new LspTextEdit(r, pc) : null));
                    }
                    foreach (string pe in CssPropertyRegistry.PseudoElements)
                    {
                        if (pe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            items.Add(new LspCompletionItem(
                                pe, LspCompletionKind.Keyword, "CSS pseudo-element", pe, 1,
                                TextEdit: replaceRange is LspRange r ? new LspTextEdit(r, pe) : null));
                    }
                }
                return items;
            }
            return Array.Empty<LspCompletionItem>();
        }

        // 5. Inside declaration block (or inline style="...")
        int declStart = Math.Max(lastBraceOpen, Math.Max(lastBraceClose, before.LastIndexOf(';'))) + 1;
        string currentDecl = before.Substring(declStart);
        int declColon = currentDecl.IndexOf(':');

        if (declColon >= 0)
        {
            // Property VALUE position
            string propName = currentDecl.Substring(0, declColon).Trim();
            string valueBeforeCursor = currentDecl.Substring(declColon + 1);
            string valueToken = ExtractLastCssValueToken(valueBeforeCursor);

            string[] suggestions = CssValueIntrospection.Complete(propName, valueToken);
            var items = new List<LspCompletionItem>(suggestions.Length);
            bool isColorProp = CssPropertyRegistry.TryGet(propName, out CssPropertyMetadata meta)
                && meta.Kind == CssValueKind.Color;

            LspRange? valReplaceRange = MakeReplaceRange(clamped - valueToken.Length);
            foreach (string s in suggestions)
            {
                bool isFunc = s.EndsWith('(');
                int kind = isFunc
                    ? LspCompletionKind.Function
                    : (isColorProp && CssPropertyRegistry.TryGetNamedColor(s, out CssNamedColor nc)
                        ? LspCompletionKind.Color
                        : LspCompletionKind.Value);
                string detail = isColorProp && CssPropertyRegistry.TryGetNamedColor(s, out CssNamedColor named)
                    ? named.ToHexString()
                    : $"CSS value for `{propName}`";
                string insert = isFunc ? s + "$0)" : s;

                items.Add(new LspCompletionItem(
                    Label: s,
                    Kind: kind,
                    Detail: detail,
                    InsertText: insert,
                    InsertTextFormat: isFunc ? 2 : 1,
                    TextEdit: valReplaceRange is LspRange r ? new LspTextEdit(r, insert) : null));
            }
            return items;
        }

        // Property NAME position
        string propPrefix = currentDecl.TrimStart();
        LspRange? propReplaceRange = MakeReplaceRange(clamped - propPrefix.Length);
        var propItems = new List<LspCompletionItem>(CssPropertyRegistry.Count);
        foreach (CssPropertyMetadata meta in CssPropertyRegistry.All)
        {
            if (propPrefix.Length > 0 && !meta.Name.StartsWith(propPrefix, StringComparison.OrdinalIgnoreCase))
                continue;

            string detail = $"{meta.Kind}" + (string.IsNullOrEmpty(meta.InitialText) ? string.Empty : $" (initial: {meta.InitialText})");
            string insert = meta.Name + ": $0;";
            propItems.Add(new LspCompletionItem(
                Label: meta.Name,
                Kind: LspCompletionKind.Property,
                Detail: detail,
                InsertText: insert,
                InsertTextFormat: 2,
                Documentation: FormatCssPropertyDocs(meta),
                TextEdit: propReplaceRange is LspRange r ? new LspTextEdit(r, insert) : null));
        }
        return propItems;
    }

    // ------------------------------------------------------------------
    // CSS Hover (property docs + selector specificity)
    // ------------------------------------------------------------------

    public static LspHover? GetCssHover(SourceText documentSource, int blockContentStart, string cssText, int relativeOffset)
    {
        if (relativeOffset < 0 || relativeOffset > cssText.Length)
            return null;

        if (TryExtractCssIdentifier(cssText, relativeOffset, out string ident, out int start, out int end))
        {
            if (CssPropertyRegistry.TryGet(ident, out CssPropertyMetadata meta))
            {
                LspRange range = SourceMapper.SpanToRange(documentSource, TextSpan.FromBounds(blockContentStart + start, blockContentStart + end));
                return new LspHover(FormatCssPropertyDocs(meta), range);
            }

            if (CssPropertyRegistry.TryGetNamedColor(ident, out CssNamedColor named))
            {
                LspRange range = SourceMapper.SpanToRange(documentSource, TextSpan.FromBounds(blockContentStart + start, blockContentStart + end));
                return new LspHover($"**CSS Color** `{named.Name}` — `{named.ToHexString()}`", range);
            }
        }

        // Check selector specificity when hovering outside `{ ... }`
        int lineStart = cssText.LastIndexOf('\n', Math.Max(0, Math.Min(relativeOffset, cssText.Length - 1)));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        int bracePos = cssText.IndexOf('{', lineStart);
        if (bracePos > relativeOffset)
        {
            string selectorText = cssText.Substring(lineStart, bracePos - lineStart).Trim();
            if (selectorText.Length > 0 && !selectorText.StartsWith('@'))
            {
                var diags = new List<CssDiagnostic>();
                var list = SelectorParser.Parse(selectorText, diags);
                if (list is not null && list.Selectors.Count > 0 && diags.Count == 0)
                {
                    Specificity spec = list.Selectors[0].Specificity;
                    return new LspHover(
                        $"**CSS Selector** `{selectorText}`\n\nSpecificity: `({spec.Ids}, {spec.Classes}, {spec.Types})`");
                }
            }
        }

        return null;
    }

    // ------------------------------------------------------------------
    // Tailwind Completions, Hover, Diagnostics, Colors, Code Actions
    // ------------------------------------------------------------------

    public static IReadOnlyList<LspCompletionItem> GetTailwindCompletions(
        TailwindIntrospection introspection,
        string prefix,
        LspRange? replaceRange)
    {
        if (string.IsNullOrWhiteSpace(prefix))
        {
            var defaults = new List<LspCompletionItem>(CommonRootTailwindHints.Length);
            int idx = 0;
            foreach (string hint in CommonRootTailwindHints)
            {
                bool isVariant = hint.EndsWith(':');
                string detail = isVariant ? "Tailwind variant" : DescribeTailwindQuick(introspection, hint);
                defaults.Add(new LspCompletionItem(
                    Label: hint,
                    Kind: isVariant ? LspCompletionKind.Keyword : LspCompletionKind.Value,
                    Detail: detail,
                    InsertText: hint,
                    InsertTextFormat: 1,
                    SortText: $"{idx++:D4}_{hint}",
                    TextEdit: replaceRange is LspRange r ? new LspTextEdit(r, hint) : null));
            }
            return defaults;
        }

        IReadOnlyList<TailwindCompletion> completions = introspection.CompleteCandidate(prefix);
        var items = new List<LspCompletionItem>(Math.Min(completions.Count, 120));
        int limit = Math.Min(completions.Count, 120);
        for (int i = 0; i < limit; i++)
        {
            TailwindCompletion c = completions[i];
            int kind = c.Kind switch
            {
                TailwindCompletionKind.Variant => LspCompletionKind.Keyword,
                TailwindCompletionKind.Modifier => LspCompletionKind.Unit,
                TailwindCompletionKind.Arbitrary => LspCompletionKind.Snippet,
                _ => IsLikelyColorCandidate(c.Text) ? LspCompletionKind.Color : LspCompletionKind.Value,
            };

            string detail = c.Description;
            string? doc = null;
            if (i < 30 && c.Kind == TailwindCompletionKind.Utility && !c.Text.EndsWith('-'))
            {
                TailwindExplanation exp = introspection.ExplainCandidate(c.Text);
                if (exp.IsKnown && exp.Declarations.Count > 0)
                {
                    detail = string.Join("; ", exp.Declarations.Select(d => $"{d.Property}: {d.Value}"));
                    if (exp.Colors.Count > 0)
                        detail = $"{exp.Colors[0].Hex} · {detail}";
                    if (!string.IsNullOrEmpty(exp.Css))
                        doc = $"```css\n{exp.Css}\n```";
                }
            }

            items.Add(new LspCompletionItem(
                Label: c.Text,
                Kind: kind,
                Detail: detail,
                InsertText: c.Kind == TailwindCompletionKind.Arbitrary ? c.Text.Replace("[...]", "[$0]") : c.Text,
                InsertTextFormat: c.Kind == TailwindCompletionKind.Arbitrary ? 2 : 1,
                Documentation: doc,
                SortText: $"{c.Rank}_{i:D4}_{c.Text}",
                TextEdit: replaceRange is LspRange r && c.Kind != TailwindCompletionKind.Arbitrary
                    ? new LspTextEdit(r, c.Text)
                    : null));
        }

        return items;
    }

    public static LspHover? GetTailwindHover(
        TailwindIntrospection introspection,
        SourceText source,
        string candidate,
        TextSpan tokenSpan)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return null;

        TailwindExplanation exp = introspection.ExplainCandidate(candidate);
        if (!exp.IsKnown)
            return null;

        var sb = new StringBuilder();
        sb.Append("**Tailwind** `").Append(exp.Candidate).Append('`');
        if (exp.Colors.Count > 0)
        {
            sb.Append(" · `").Append(exp.Colors[0].Hex).Append('`');
        }
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(exp.Css))
        {
            sb.AppendLine();
            sb.AppendLine("```css");
            sb.AppendLine(exp.Css.Trim());
            sb.Append("```");
        }
        else if (exp.Declarations.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("```css");
            foreach (TailwindDeclaration d in exp.Declarations)
                sb.Append(d.Property).Append(": ").Append(d.Value).AppendLine(";");
            sb.Append("```");
        }

        return new LspHover(sb.ToString(), SourceMapper.SpanToRange(source, tokenSpan));
    }

    public static void CollectInlineStyleAndTailwindDiagnostics(
        MarkupSyntaxTree tree,
        TailwindIntrospection introspection,
        List<LspDiagnostic> diagnostics)
    {
        SourceText source = tree.Source;
        WalkElements(tree.Root.Items, elem =>
        {
            foreach (AttributeSyntax attr in elem.Attributes)
            {
                if (attr.Value is null || attr.Value.Parts.Count != 1 || attr.Value.Parts[0] is not AttributeLiteralSyntax lit || string.IsNullOrEmpty(lit.Value))
                    continue;

                if (string.Equals(attr.Name, "style", StringComparison.OrdinalIgnoreCase))
                {
                    var cssDiags = new List<CssDiagnostic>();
                    CssInlineStyle.Parse(lit.Value, cssDiags);
                    int contentStart = GetLiteralInnerStart(source, lit);
                    foreach (CssDiagnostic cd in cssDiags)
                    {
                        LspRange range = MapCssDiagnosticRange(source, contentStart, lit.Value, cd.Range);
                        int severity = cd.Severity == CssDiagnosticSeverity.Error ? 1 : 2;
                        diagnostics.Add(new LspDiagnostic(range, severity, cd.Code, "awaui-css", cd.Message));
                    }
                }
                else if (string.Equals(attr.Name, "class", StringComparison.OrdinalIgnoreCase))
                {
                    int contentStart = GetLiteralInnerStart(source, lit);
                    List<(string Token, int Start, int Length)> tokens = TokenizeClasses(lit.Value);
                    if (tokens.Count < 2) continue;

                    string[] rawClasses = tokens.Select(t => t.Token).ToArray();
                    IReadOnlyList<TailwindConflictGroup> conflicts = introspection.FindConflicts(rawClasses);
                    foreach (TailwindConflictGroup group in conflicts)
                    {
                        foreach (string cls in group.Classes)
                        {
                            if (string.Equals(cls, group.SurvivingClass, StringComparison.Ordinal))
                                continue;

                            var tok = tokens.FirstOrDefault(t => string.Equals(t.Token, cls, StringComparison.Ordinal));
                            if (tok.Length <= 0) continue;

                            LspRange range = SourceMapper.SpanToRange(
                                source,
                                new TextSpan(contentStart + tok.Start, tok.Length));
                            diagnostics.Add(new LspDiagnostic(
                                range,
                                Severity: 2, // Warning
                                Code: "AW5003",
                                Source: "awaui-tailwind",
                                Message: $"Class '{cls}' is overridden by '{group.SurvivingClass}'."));
                        }
                    }
                }
            }
        });
    }

    public static IReadOnlyList<LspColorInformation> CollectDocumentColors(
        MarkupSyntaxTree tree,
        TailwindIntrospection introspection)
    {
        var colors = new List<LspColorInformation>();
        SourceText source = tree.Source;

        // 1. Colors inside <style> blocks
        foreach (SyntaxNode node in tree.Root.Items)
        {
            if (node is StyleBlockSyntax sb && !sb.IsSvg && !string.IsNullOrEmpty(sb.Content))
            {
                CollectCssColors(source, sb.ContentSpan.Start, sb.Content, colors);
            }
        }

        // 2. Colors inside inline style="..." and Tailwind class="..."
        WalkElements(tree.Root.Items, elem =>
        {
            foreach (AttributeSyntax attr in elem.Attributes)
            {
                if (attr.Value is null || attr.Value.Parts.Count != 1 || attr.Value.Parts[0] is not AttributeLiteralSyntax lit || string.IsNullOrEmpty(lit.Value))
                    continue;

                int contentStart = GetLiteralInnerStart(source, lit);
                if (string.Equals(attr.Name, "style", StringComparison.OrdinalIgnoreCase))
                {
                    CollectCssColors(source, contentStart, lit.Value, colors);
                }
                else if (string.Equals(attr.Name, "class", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var tok in TokenizeClasses(lit.Value))
                    {
                        if (!IsLikelyColorCandidate(tok.Token)) continue;
                        TailwindExplanation exp = introspection.ExplainCandidate(tok.Token);
                        if (exp.IsKnown && exp.Colors.Count > 0)
                        {
                            TailwindResolvedColor c = exp.Colors[0];
                            LspRange range = SourceMapper.SpanToRange(source, new TextSpan(contentStart + tok.Start, tok.Length));
                            colors.Add(new LspColorInformation(range, new LspColor(c.R / 255.0, c.G / 255.0, c.B / 255.0, c.A / 255.0)));
                        }
                    }
                }
            }
        });

        return colors;
    }

    public static IReadOnlyList<LspCodeAction> GetTailwindCodeActions(
        string uri,
        MarkupSyntaxTree tree,
        TailwindIntrospection introspection,
        LspRange requestedRange)
    {
        var actions = new List<LspCodeAction>();
        SourceText source = tree.Source;
        int startOff = SourceMapper.PositionToOffset(source, requestedRange.Start);
        int endOff = SourceMapper.PositionToOffset(source, requestedRange.End);

        WalkElements(tree.Root.Items, elem =>
        {
            foreach (AttributeSyntax attr in elem.Attributes)
            {
                if (!string.Equals(attr.Name, "class", StringComparison.OrdinalIgnoreCase)) continue;
                if (attr.Value is null || attr.Value.Parts.Count != 1 || attr.Value.Parts[0] is not AttributeLiteralSyntax lit || string.IsNullOrEmpty(lit.Value)) continue;
                if (lit.Span.End < startOff || lit.Span.Start > endOff) continue;

                int contentStart = GetLiteralInnerStart(source, lit);
                List<(string Token, int Start, int Length)> tokens = TokenizeClasses(lit.Value);
                if (tokens.Count < 2) continue;

                string[] raw = tokens.Select(t => t.Token).ToArray();

                // 1. Remove conflicting Tailwind classes
                IReadOnlyList<TailwindConflictGroup> conflicts = introspection.FindConflicts(raw);
                if (conflicts.Count > 0)
                {
                    var losers = new HashSet<string>(StringComparer.Ordinal);
                    foreach (TailwindConflictGroup g in conflicts)
                    {
                        foreach (string c in g.Classes)
                            if (!string.Equals(c, g.SurvivingClass, StringComparison.Ordinal))
                                losers.Add(c);
                    }

                    string cleaned = string.Join(" ", raw.Where(c => !losers.Contains(c)));
                    if (!string.Equals(cleaned, lit.Value.Trim(), StringComparison.Ordinal))
                    {
                        LspRange innerRange = SourceMapper.SpanToRange(source, new TextSpan(contentStart, lit.Span.Length));
                        actions.Add(new LspCodeAction(
                            Title: "AwAUI: Remove overridden Tailwind classes",
                            Kind: "quickfix",
                            Edit: new LspWorkspaceEdit(new Dictionary<string, IReadOnlyList<LspTextEdit>>
                            {
                                [uri] = new[] { new LspTextEdit(innerRange, cleaned) },
                            }),
                            IsPreferred: true));
                    }
                }

                // 2. Sort Tailwind classes
                IReadOnlyList<string> sorted = introspection.SortClasses(raw);
                string sortedText = string.Join(" ", sorted);
                if (!string.Equals(sortedText, lit.Value.Trim(), StringComparison.Ordinal))
                {
                    LspRange innerRange = SourceMapper.SpanToRange(source, new TextSpan(contentStart, lit.Span.Length));
                    actions.Add(new LspCodeAction(
                        Title: "AwAUI: Sort Tailwind classes (Tailwind v4 order)",
                        Kind: "source.organizeImports",
                        Edit: new LspWorkspaceEdit(new Dictionary<string, IReadOnlyList<LspTextEdit>>
                        {
                            [uri] = new[] { new LspTextEdit(innerRange, sortedText) },
                        })));
                }
            }
        });

        return actions;
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    static void CollectCssColors(SourceText source, int baseOffset, string css, List<LspColorInformation> output)
    {
        int i = 0;
        while (i < css.Length)
        {
            char c = css[i];

            // Hex colors: #rgb, #rgba, #rrggbb, #rrggbbaa
            if (c == '#')
            {
                int start = i;
                int j = i + 1;
                while (j < css.Length && IsHexDigit(css[j])) j++;
                int hexLen = j - start - 1;
                if (hexLen is 3 or 4 or 6 or 8)
                {
                    string token = css.Substring(start, j - start);
                    if (CssColorParser.TryParse(token, out CssColor parsed) && !parsed.IsCurrentColor)
                    {
                        output.Add(new LspColorInformation(
                            SourceMapper.SpanToRange(source, TextSpan.FromBounds(baseOffset + start, baseOffset + j)),
                            new LspColor(parsed.Value.R, parsed.Value.G, parsed.Value.B, parsed.Value.A)));
                    }
                    i = j;
                    continue;
                }
            }

            // Functional colors: rgb(...), hsl(...), oklch(...), color-mix(...), etc.
            if (char.IsLetter(c))
            {
                int start = i;
                int j = i;
                while (j < css.Length && (char.IsLetterOrDigit(css[j]) || css[j] == '-')) j++;
                string word = css.Substring(start, j - start);

                if (j < css.Length && css[j] == '(' && IsColorFunctionName(word))
                {
                    int depth = 0;
                    int k = j;
                    while (k < css.Length)
                    {
                        if (css[k] == '(') depth++;
                        else if (css[k] == ')')
                        {
                            depth--;
                            if (depth == 0) { k++; break; }
                        }
                        k++;
                    }
                    string expr = css.Substring(start, k - start);
                    if (CssColorParser.TryParse(expr, out CssColor parsed) && !parsed.IsCurrentColor)
                    {
                        output.Add(new LspColorInformation(
                            SourceMapper.SpanToRange(source, TextSpan.FromBounds(baseOffset + start, baseOffset + k)),
                            new LspColor(parsed.Value.R, parsed.Value.G, parsed.Value.B, parsed.Value.A)));
                    }
                    i = k;
                    continue;
                }

                i = j;
                continue;
            }

            i++;
        }
    }

    static bool IsColorFunctionName(string name) =>
        name.Equals("rgb", StringComparison.OrdinalIgnoreCase)
        || name.Equals("rgba", StringComparison.OrdinalIgnoreCase)
        || name.Equals("hsl", StringComparison.OrdinalIgnoreCase)
        || name.Equals("hsla", StringComparison.OrdinalIgnoreCase)
        || name.Equals("hwb", StringComparison.OrdinalIgnoreCase)
        || name.Equals("lab", StringComparison.OrdinalIgnoreCase)
        || name.Equals("lch", StringComparison.OrdinalIgnoreCase)
        || name.Equals("oklab", StringComparison.OrdinalIgnoreCase)
        || name.Equals("oklch", StringComparison.OrdinalIgnoreCase)
        || name.Equals("color", StringComparison.OrdinalIgnoreCase)
        || name.Equals("color-mix", StringComparison.OrdinalIgnoreCase);

    static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    static bool IsLikelyColorCandidate(string candidate)
    {
        int colon = candidate.LastIndexOf(':');
        string core = colon >= 0 ? candidate.Substring(colon + 1) : candidate;
        return core.StartsWith("bg-", StringComparison.Ordinal)
            || core.StartsWith("text-", StringComparison.Ordinal)
            || core.StartsWith("border-", StringComparison.Ordinal)
            || core.StartsWith("ring-", StringComparison.Ordinal)
            || core.StartsWith("outline-", StringComparison.Ordinal)
            || core.StartsWith("fill-", StringComparison.Ordinal)
            || core.StartsWith("stroke-", StringComparison.Ordinal)
            || core.StartsWith("from-", StringComparison.Ordinal)
            || core.StartsWith("via-", StringComparison.Ordinal)
            || core.StartsWith("to-", StringComparison.Ordinal)
            || core.StartsWith("accent-", StringComparison.Ordinal)
            || core.StartsWith("caret-", StringComparison.Ordinal)
            || core.StartsWith("decoration-", StringComparison.Ordinal)
            || core.StartsWith("shadow-", StringComparison.Ordinal);
    }

    static string DescribeTailwindQuick(TailwindIntrospection introspection, string candidate)
    {
        TailwindExplanation exp = introspection.ExplainCandidate(candidate);
        if (exp.IsKnown && exp.Declarations.Count > 0)
            return string.Join("; ", exp.Declarations.Select(d => $"{d.Property}: {d.Value}"));
        return "Tailwind utility";
    }

    static string FormatCssPropertyDocs(CssPropertyMetadata meta)
    {
        var sb = new StringBuilder();
        sb.Append("**CSS** `").Append(meta.Name).AppendLine("`");
        sb.AppendLine();
        sb.Append("- **Value kind**: `").Append(meta.Kind).AppendLine("`");
        if (!string.IsNullOrEmpty(meta.InitialText))
            sb.Append("- **Initial**: `").Append(meta.InitialText).AppendLine("`");
        sb.Append("- **Inherited**: ").AppendLine(meta.Inherited ? "yes" : "no");
        sb.Append("- **Animatable**: `").Append(CssProperties.Get(meta.Id).Animatable).AppendLine("`");
        if (meta.Keywords.Length > 0)
        {
            sb.Append("- **Keywords**: ");
            int count = Math.Min(meta.Keywords.Length, 14);
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append('`').Append(meta.Keywords[i]).Append('`');
            }
            if (meta.Keywords.Length > count) sb.Append(", ...");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    static IReadOnlyList<LspCompletionItem> BuildSimpleItems(ReadOnlySpan<string> names, int kind, string detail)
    {
        var list = new List<LspCompletionItem>(names.Length);
        foreach (string n in names)
        {
            list.Add(new LspCompletionItem(n, kind, detail, n, 1));
        }
        return list;
    }

    static bool TryGetAtRuleParenContext(string before, out string? atRuleName)
    {
        atRuleName = null;
        int open = before.LastIndexOf('(');
        int close = before.LastIndexOf(')');
        if (open <= close) return false;

        int at = before.LastIndexOf('@', open);
        if (at < 0) return false;
        int stop = Math.Max(before.LastIndexOf('{', open), before.LastIndexOf(';', open));
        if (at < stop) return false;

        int j = at + 1;
        while (j < open && (char.IsLetter(before[j]) || before[j] == '-')) j++;
        if (j <= at + 1) return false;
        atRuleName = before.Substring(at + 1, j - at - 1);
        return true;
    }

    static bool TryGetTrailingToken(string before, char prefixChar, out string token)
    {
        token = string.Empty;
        int i = before.Length - 1;
        while (i >= 0 && (char.IsLetterOrDigit(before[i]) || before[i] == '-')) i--;
        if (i >= 0 && before[i] == prefixChar)
        {
            token = before.Substring(i);
            return true;
        }
        return false;
    }

    static string ExtractLastCssValueToken(string valueBeforeCursor)
    {
        int i = valueBeforeCursor.Length - 1;
        while (i >= 0 && (char.IsLetterOrDigit(valueBeforeCursor[i]) || valueBeforeCursor[i] == '-' || valueBeforeCursor[i] == '_'))
            i--;
        return valueBeforeCursor.Substring(i + 1);
    }

    static bool TryExtractCssIdentifier(string text, int offset, out string ident, out int start, out int end)
    {
        ident = string.Empty;
        start = offset;
        end = offset;
        if (text.Length == 0) return false;
        int probe = Math.Clamp(offset, 0, text.Length - 1);
        if (!IsCssIdentChar(text[probe]) && probe > 0 && IsCssIdentChar(text[probe - 1]))
            probe--;
        if (!IsCssIdentChar(text[probe]))
            return false;

        start = probe;
        while (start > 0 && IsCssIdentChar(text[start - 1])) start--;
        end = probe + 1;
        while (end < text.Length && IsCssIdentChar(text[end])) end++;
        ident = text.Substring(start, end - start);
        return ident.Length > 0;
    }

    static bool IsCssIdentChar(char c) => char.IsLetterOrDigit(c) || c == '-' || c == '_';

    internal static int GetLiteralInnerStart(SourceText source, AttributeLiteralSyntax lit)
    {
        // AttributeLiteralSyntax.Span in MarkupParser is already inside the outer attribute quotes.
        return lit.Span.Start;
    }

    internal static List<(string Token, int Start, int Length)> TokenizeClasses(string value)
    {
        var list = new List<(string, int, int)>();
        int i = 0;
        while (i < value.Length)
        {
            while (i < value.Length && char.IsWhiteSpace(value[i])) i++;
            int start = i;
            while (i < value.Length && !char.IsWhiteSpace(value[i])) i++;
            if (i > start)
                list.Add((value.Substring(start, i - start), start, i - start));
        }
        return list;
    }

    static LspRange MapCssDiagnosticRange(SourceText source, int contentStart, string cssText, SourceRange cssRange)
    {
        int startOff = contentStart + Math.Clamp(cssRange.Start.Offset, 0, cssText.Length);
        int endOff = contentStart + Math.Clamp(cssRange.End.Offset, 0, cssText.Length);
        if (endOff < startOff) endOff = startOff;
        return SourceMapper.SpanToRange(source, TextSpan.FromBounds(startOff, endOff));
    }

    internal static void WalkElements(IReadOnlyList<SyntaxNode> nodes, Action<ElementSyntax> visitor)
    {
        foreach (SyntaxNode node in nodes)
        {
            switch (node)
            {
                case ElementSyntax elem:
                    visitor(elem);
                    WalkElements(elem.Children, visitor);
                    break;
                case FragmentSyntax frag:
                    WalkElements(frag.Children, visitor);
                    break;
                case CodeBodySyntax body:
                    WalkElements(body.Nodes, visitor);
                    break;
                case IfSyntax ifs:
                    foreach (IfBranchSyntax br in ifs.Branches)
                        WalkElements(br.Body.Nodes, visitor);
                    break;
                case LoopSyntax loop:
                    WalkElements(loop.Body.Nodes, visitor);
                    break;
                case SwitchSyntax sw:
                    foreach (SwitchSectionSyntax sec in sw.Sections)
                        WalkElements(sec.Nodes, visitor);
                    break;
            }
        }
    }
}
