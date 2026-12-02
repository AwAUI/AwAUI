using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.Analysis;
using AwAUI.Markup.Compiler.Syntax;

namespace AwAUI.LanguageServer;

public readonly record struct LspPosition(int Line, int Character);

public readonly record struct LspRange(LspPosition Start, LspPosition End);

public sealed record LspDiagnostic(LspRange Range, int Severity, string Code, string Source, string Message);

public sealed record LspCompletionItem(
    string Label,
    int Kind,
    string Detail,
    string InsertText,
    int InsertTextFormat);

public sealed record LspHover(string Contents, LspRange? Range = null);

/// <summary>
/// Document store and language analysis service for <c>.awaui</c> files,
/// powered by <see cref="MarkupCompiler"/> and <see cref="StyleSheet"/>.
/// </summary>
public sealed class AwAuiLanguageService
{
    internal static class CompletionItemKind
    {
        public const int Text = 1;
        public const int Method = 2;
        public const int Class = 7;
        public const int Property = 10;
        public const int Value = 12;
        public const int Keyword = 14;
        public const int Snippet = 15;
    }

    internal static class InsertTextFormat
    {
        public const int PlainText = 1;
        public const int Snippet = 2;
    }

    readonly record struct DirectiveInfo(string Label, string InsertText, string Detail, string Documentation);
    readonly record struct ElementInfo(string Name, string Detail, string Documentation, bool SelfClosing);

    static readonly DirectiveInfo[] Directives =
    {
        new("@code", "code {\n\t$0\n}", "C# component members block", "Declares C# fields, properties, and methods inside the generated component class."),
        new("@using", "using $0", "Import C# namespace", "Imports a C# namespace into the generated component file."),
        new("@namespace", "namespace $0", "Override generated namespace", "Sets the C# namespace for the generated component class."),
        new("@inherits", "inherits $0", "Specify base component class", "Sets the base class for the generated component."),
        new("@implements", "implements $0", "Implement interface", "Implements an interface on the generated component class."),
        new("@typeparam", "typeparam $0", "Declare generic type parameter", "Adds a generic type parameter to the component class."),
        new("@attribute", "attribute [$0]", "Apply C# attribute", "Applies a C# attribute to the generated component class."),
        new("@if", "if ($1)\n{\n\t$0\n}", "Conditional markup block", "Conditionally renders markup based on a C# boolean expression."),
        new("@foreach", "foreach (var ${1:item} in ${2:items})\n{\n\t$0\n}", "Foreach loop block", "Iterates over a collection and renders child markup for each item."),
        new("@for", "for (var ${1:i} = 0; ${1:i} < ${2:count}; ${1:i}++)\n{\n\t$0\n}", "For loop block", "Loops a fixed number of times and renders child markup."),
        new("@while", "while ($1)\n{\n\t$0\n}", "While loop block", "Repeats markup while a C# condition holds."),
        new("@switch", "switch ($1)\n{\n\tcase $2:\n\t\t$0\n\t\tbreak;\n}", "Switch statement block", "Branches markup rendering across C# `case` patterns."),
    };

    static readonly ElementInfo[] BuiltInElements =
    {
        new("div", "AwAUI intrinsic container element", "Block/flex layout container element.", false),
        new("span", "AwAUI intrinsic inline element", "Inline container element.", false),
        new("text", "AwAUI intrinsic text element", "Renders text content.", false),
        new("img", "AwAUI intrinsic image element", "Displays an image from `src`.", true),
        new("input", "AwAUI intrinsic input element", "Single-line interactive input control.", true),
        new("textarea", "AwAUI intrinsic multi-line text input", "Multi-line text editing control.", false),
        new("canvas", "AwAUI intrinsic 2D drawing canvas", "Immediate-mode 2D drawing surface.", false),
        new("svg", "AwAUI intrinsic inline SVG element", "Inline vector graphics container.", false),
        new("path", "AwAUI SVG path element", "Defines an SVG vector path via `d`.", true),
        new("style", "Scoped component stylesheet", "Component-scoped CSS block (`<style global>` for global rules).", false),
        new("Div", "AwAUI.UI.Div element node", "Typed AwAUI UI container element.", false),
        new("Span", "AwAUI.UI.Span element node", "Typed AwAUI UI inline element.", false),
        new("Text", "AwAUI.UI.Text element node", "Typed AwAUI UI text element.", false),
        new("Image", "AwAUI.UI.Image element node", "Typed AwAUI UI image element.", true),
        new("Button", "AwAUI.UI / AwAUI.Controls Button", "Interactive button component.", false),
        new("Input", "AwAUI.UI.Input element node", "Typed AwAUI UI input element.", true),
        new("TextArea", "AwAUI.UI.TextArea element node", "Typed AwAUI UI multi-line text area.", false),
        new("Canvas", "AwAUI.UI.Canvas element node", "Typed AwAUI UI drawing canvas.", false),
        new("Svg", "AwAUI.UI.Svg element node", "Typed AwAUI UI SVG container.", false),
    };

    static readonly (string Label, string Detail, string InsertText)[] DirectiveAttributes =
    {
        ("@bind", "Two-way state binding", "bind=\"$0\""),
        ("@bind-", "Named property two-way binding", "bind-${1:Value}=\"$0\""),
        ("@ref", "Capture element or component reference", "ref=\"$0\""),
        ("@key", "Reconciliation key for list items", "key=\"$0\""),
        ("@attributes", "Splat unmatched attributes dictionary", "attributes=\"$0\""),
    };

    // 与标记编译器的运行时事件表一致：这里列出的名字在内建元素上能实际生成处理器。
    static readonly string[] CommonEvents =
    {
        "click", "pointerdown", "pointerup", "pointermove", "pointerenter", "pointerleave", "pointercancel",
        "keydown", "keyup", "focus", "blur", "focusin", "focusout", "wheel", "scroll",
        "tap", "doubletap", "longpress", "pan", "pinch", "rotate", "swipe", "edgeswipe",
    };

    static readonly string[] TextInputEvents = { "input", "change", "submit" };

    static bool IsRuntimeEventName(string eventName)
    {
        foreach (string evt in CommonEvents)
            if (string.Equals(evt, eventName, StringComparison.Ordinal)) return true;
        foreach (string evt in TextInputEvents)
            if (string.Equals(evt, eventName, StringComparison.Ordinal)) return true;
        return false;
    }

    static readonly (string Utility, string Detail)[] TailwindUtilities =
    {
        ("flex", "display: flex"),
        ("inline-flex", "display: inline-flex"),
        ("grid", "display: grid"),
        ("block", "display: block"),
        ("hidden", "display: none"),
        ("flex-row", "flex-direction: row"),
        ("flex-col", "flex-direction: column"),
        ("flex-wrap", "flex-wrap: wrap"),
        ("flex-1", "flex: 1 1 0%"),
        ("items-center", "align-items: center"),
        ("items-start", "align-items: flex-start"),
        ("items-end", "align-items: flex-end"),
        ("justify-center", "justify-content: center"),
        ("justify-between", "justify-content: space-between"),
        ("justify-end", "justify-content: flex-end"),
        ("gap-1", "gap: 0.25rem"),
        ("gap-2", "gap: 0.5rem"),
        ("gap-4", "gap: 1rem"),
        ("gap-6", "gap: 1.5rem"),
        ("p-2", "padding: 0.5rem"),
        ("p-4", "padding: 1rem"),
        ("p-6", "padding: 1.5rem"),
        ("px-3", "padding-inline: 0.75rem"),
        ("px-4", "padding-inline: 1rem"),
        ("py-2", "padding-block: 0.5rem"),
        ("m-2", "margin: 0.5rem"),
        ("m-4", "margin: 1rem"),
        ("mx-auto", "margin-inline: auto"),
        ("w-full", "width: 100%"),
        ("h-full", "height: 100%"),
        ("min-h-screen", "min-height: 100vh"),
        ("text-xs", "font-size: 0.75rem"),
        ("text-sm", "font-size: 0.875rem"),
        ("text-base", "font-size: 1rem"),
        ("text-lg", "font-size: 1.125rem"),
        ("text-xl", "font-size: 1.25rem"),
        ("font-medium", "font-weight: 500"),
        ("font-semibold", "font-weight: 600"),
        ("font-bold", "font-weight: 700"),
        ("text-white", "color: #ffffff"),
        ("text-slate-900", "color: oklch(...)"),
        ("bg-white", "background-color: #ffffff"),
        ("bg-slate-900", "background-color: oklch(...)"),
        ("bg-blue-600", "background-color: oklch(...)"),
        ("rounded", "border-radius: 0.25rem"),
        ("rounded-md", "border-radius: 0.375rem"),
        ("rounded-lg", "border-radius: 0.5rem"),
        ("rounded-full", "border-radius: 9999px"),
        ("border", "border-width: 1px"),
        ("shadow", "box-shadow"),
        ("shadow-md", "box-shadow (medium)"),
        ("opacity-50", "opacity: 0.5"),
        ("cursor-pointer", "cursor: pointer"),
        ("hover:", "Tailwind hover variant"),
        ("focus:", "Tailwind focus variant"),
        ("dark:", "Tailwind dark mode variant"),
    };

    readonly ConcurrentDictionary<string, DocumentEntry> _documents = new(StringComparer.Ordinal);

    sealed record DocumentEntry(string Uri, string Text, MarkupCompilation Compilation);

    public IReadOnlyList<LspDiagnostic> OpenDocument(string uri, string text)
    {
        return UpdateDocument(uri, text);
    }

    public IReadOnlyList<LspDiagnostic> UpdateDocument(string uri, string text)
    {
        if (uri is null) throw new ArgumentNullException(nameof(uri));
        if (text is null) throw new ArgumentNullException(nameof(text));

        string? filePath = TryGetLocalPath(uri);
        MarkupCompilation compilation = MarkupCompiler.Compile(text, filePath);
        _documents[uri] = new DocumentEntry(uri, text, compilation);
        return CollectDiagnostics(compilation);
    }

    public void CloseDocument(string uri)
    {
        if (uri is null) return;
        _documents.TryRemove(uri, out _);
    }

    public IReadOnlyList<LspDiagnostic> GetDiagnostics(string uri)
    {
        if (_documents.TryGetValue(uri, out var entry))
        {
            return CollectDiagnostics(entry.Compilation);
        }
        return Array.Empty<LspDiagnostic>();
    }

    public IReadOnlyList<LspCompletionItem> GetCompletions(string uri, LspPosition position)
    {
        if (!_documents.TryGetValue(uri, out var entry))
        {
            return Array.Empty<LspCompletionItem>();
        }

        SourceText source = entry.Compilation.Analysis.Tree.Source;
        int offset = PositionToOffset(source, position);

        // 1. Inside <style>...</style> -> CSS property completions
        if (FindEnclosingStyleBlock(entry.Compilation.Analysis.Tree.Root, offset) is not null)
        {
            return GetCssPropertyCompletions();
        }

        int lineStart = source.GetLineStart(position.Line + 1);
        int prefixLength = Math.Max(0, offset - lineStart);
        string linePrefix = entry.Text.Substring(lineStart, prefixLength);

        // 2. Inside open tag
        if (TryGetOpenTagContext(linePrefix, out string? tagName, out bool insideClassAttr))
        {
            if (insideClassAttr)
            {
                return GetTailwindCompletions();
            }

            if (linePrefix.EndsWith("@", StringComparison.Ordinal) || EndsWithPartialDirectiveAttribute(linePrefix))
            {
                return GetAttributeDirectiveCompletions(tagName);
            }

            return GetTagAttributeCompletions(tagName);
        }

        // 3. Directive context (@...)
        if (linePrefix.EndsWith("@", StringComparison.Ordinal) || EndsWithPartialDirective(linePrefix))
        {
            return GetDirectiveCompletions();
        }

        // 4. Tag start context (<...)
        if (linePrefix.EndsWith("<", StringComparison.Ordinal) || EndsWithPartialTag(linePrefix))
        {
            return GetElementCompletions();
        }

        return Array.Empty<LspCompletionItem>();
    }

    public LspHover? GetHover(string uri, LspPosition position)
    {
        if (!_documents.TryGetValue(uri, out var entry))
        {
            return null;
        }

        SourceText source = entry.Compilation.Analysis.Tree.Source;
        int offset = PositionToOffset(source, position);
        string text = entry.Text;

        // 1. Inside <style>...</style> -> CSS property hover
        if (FindEnclosingStyleBlock(entry.Compilation.Analysis.Tree.Root, offset) is not null)
        {
            if (TryExtractWord(text, offset, includeLeadingAt: false, includeHyphens: true, out string cssWord, out int cssStart, out int cssEnd)
                && CssProperties.TryGet(cssWord, out var cssProp))
            {
                string initial = cssProp.InitialText is not null ? $"\n\nInitial: `{cssProp.InitialText}`" : string.Empty;
                string md = $"**{cssProp.Name}** (CSS property)\n\nInherited: `{(cssProp.Inherited ? "yes" : "no")}` | Animatable: `{cssProp.Animatable}`{initial}";
                return new LspHover(md, SpanToRange(source, new TextSpan(cssStart, cssEnd - cssStart)));
            }
            return null;
        }

        // 2. Directive or directive attribute (@code, @using, @bind, @onclick, ...)
        if (TryExtractWord(text, offset, includeLeadingAt: true, includeHyphens: true, out string word, out int start, out int end))
        {
            if (word.StartsWith("@", StringComparison.Ordinal))
            {
                foreach (var d in Directives)
                {
                    if (string.Equals(d.Label, word, StringComparison.Ordinal))
                    {
                        return new LspHover($"**{d.Label}** — {d.Detail}\n\n{d.Documentation}",
                            SpanToRange(source, new TextSpan(start, end - start)));
                    }
                }

                if (word.StartsWith("@on", StringComparison.Ordinal) && word.Length > 3)
                {
                    string evt = word.Substring(3);
                    if (IsRuntimeEventName(evt))
                    {
                        return new LspHover($"**{word}** — Event handler attribute for `{evt}`.",
                            SpanToRange(source, new TextSpan(start, end - start)));
                    }
                }

                if (word.Equals("@bind", StringComparison.Ordinal) || word.StartsWith("@bind-", StringComparison.Ordinal))
                {
                    return new LspHover($"**{word}** — Two-way data binding directive attribute.",
                        SpanToRange(source, new TextSpan(start, end - start)));
                }

                if (word.Equals("@ref", StringComparison.Ordinal) || word.Equals("@key", StringComparison.Ordinal) || word.Equals("@attributes", StringComparison.Ordinal))
                {
                    foreach (var attr in DirectiveAttributes)
                    {
                        if (string.Equals(attr.Label, word, StringComparison.Ordinal))
                        {
                            return new LspHover($"**{attr.Label}** — {attr.Detail}",
                                SpanToRange(source, new TextSpan(start, end - start)));
                        }
                    }
                }
            }

            // 3. Built-in element name
            foreach (var el in BuiltInElements)
            {
                if (string.Equals(el.Name, word, StringComparison.Ordinal))
                {
                    return new LspHover($"**<{el.Name}>** — {el.Detail}\n\n{el.Documentation}",
                        SpanToRange(source, new TextSpan(start, end - start)));
                }
            }
        }

        return null;
    }

    static IReadOnlyList<LspDiagnostic> CollectDiagnostics(MarkupCompilation compilation)
    {
        var list = new List<LspDiagnostic>(compilation.Diagnostics.Count);
        SourceText source = compilation.Analysis.Tree.Source;

        foreach (MarkupDiagnostic d in compilation.Diagnostics)
        {
            int severity = d.Severity == DiagnosticSeverity.Error ? 1 : 2;
            LspRange range = SpanToRange(source, d.Span);
            list.Add(new LspDiagnostic(range, severity, d.Code, "awaui", d.Message));
        }

        CollectStyleDiagnostics(compilation.Analysis.Tree.Root, source, list);
        return list;
    }

    static void CollectStyleDiagnostics(SyntaxNode node, SourceText source, List<LspDiagnostic> output)
    {
        if (node is StyleBlockSyntax styleBlock && !styleBlock.IsSvg && !string.IsNullOrEmpty(styleBlock.Content))
        {
            StyleSheet sheet = StyleSheet.Parse(styleBlock.Content);
            var cssDiagnostics = new List<CssDiagnostic>(sheet.Diagnostics);
            ValidateRules(sheet.Rules, cssDiagnostics);

            int baseOffset = styleBlock.ContentSpan.Start;
            foreach (CssDiagnostic cd in cssDiagnostics)
            {
                int startOffset = Math.Clamp(baseOffset + cd.Range.Start.Offset, 0, source.Length);
                int endOffset = Math.Clamp(baseOffset + cd.Range.End.Offset, startOffset, source.Length);
                var startPos = source.GetLinePosition(startOffset);
                var endPos = source.GetLinePosition(endOffset);
                var range = new LspRange(
                    new LspPosition(startPos.Line - 1, startPos.Column - 1),
                    new LspPosition(endPos.Line - 1, endPos.Column - 1));
                int severity = cd.Severity switch
                {
                    CssDiagnosticSeverity.Error => 1,
                    CssDiagnosticSeverity.Warning => 2,
                    _ => 3,
                };
                output.Add(new LspDiagnostic(range, severity, cd.Code, "awaui-css", cd.Message));
            }
            return;
        }

        foreach (SyntaxNode child in node.ChildNodes())
        {
            CollectStyleDiagnostics(child, source, output);
        }
    }

    static void ValidateRules(IReadOnlyList<CssRule> rules, List<CssDiagnostic> diagnostics)
    {
        foreach (CssRule rule in rules)
        {
            switch (rule)
            {
                case CssStyleRule styleRule:
                    if (styleRule.Declarations.Count > 0)
                    {
                        PropertyDeclarationBlock.Parse(styleRule.Declarations, diagnostics);
                    }
                    break;
                case CssNestedDeclarationsRule nested:
                    if (nested.Declarations.Count > 0)
                    {
                        PropertyDeclarationBlock.Parse(nested.Declarations, diagnostics);
                    }
                    break;
                case CssKeyframeRule keyframe:
                    if (keyframe.Declarations.Count > 0)
                    {
                        PropertyDeclarationBlock.Parse(keyframe.Declarations, diagnostics);
                    }
                    break;
                case CssFontFaceRule fontFace:
                    if (fontFace.Declarations.Count > 0)
                    {
                        PropertyDeclarationBlock.Parse(fontFace.Declarations, diagnostics);
                    }
                    break;
            }

            if (rule.ChildRules.Count > 0)
            {
                ValidateRules(rule.ChildRules, diagnostics);
            }
        }
    }

    static StyleBlockSyntax? FindEnclosingStyleBlock(SyntaxNode node, int offset)
    {
        if (node is StyleBlockSyntax styleBlock && !styleBlock.IsSvg)
        {
            if (offset >= styleBlock.ContentSpan.Start && offset <= styleBlock.ContentSpan.End)
            {
                return styleBlock;
            }
        }

        foreach (SyntaxNode child in node.ChildNodes())
        {
            var found = FindEnclosingStyleBlock(child, offset);
            if (found is not null) return found;
        }

        return null;
    }

    static IReadOnlyList<LspCompletionItem> GetDirectiveCompletions()
    {
        var items = new List<LspCompletionItem>(Directives.Length);
        foreach (var d in Directives)
        {
            items.Add(new LspCompletionItem(d.Label, CompletionItemKind.Keyword, d.Detail, d.InsertText, InsertTextFormat.Snippet));
        }
        return items;
    }

    static IReadOnlyList<LspCompletionItem> GetElementCompletions()
    {
        var items = new List<LspCompletionItem>(BuiltInElements.Length);
        foreach (var el in BuiltInElements)
        {
            int kind = char.IsUpper(el.Name[0]) ? CompletionItemKind.Class : CompletionItemKind.Property;
            string insert = el.SelfClosing ? $"{el.Name} $0 />" : $"{el.Name}>$0</{el.Name}>";
            items.Add(new LspCompletionItem(el.Name, kind, el.Detail, insert, InsertTextFormat.Snippet));
        }
        return items;
    }

    static IReadOnlyList<LspCompletionItem> GetAttributeDirectiveCompletions(string? tagName)
    {
        bool textInput = tagName is "input" or "textarea";
        var items = new List<LspCompletionItem>(DirectiveAttributes.Length + CommonEvents.Length + (textInput ? TextInputEvents.Length : 0));
        foreach (var d in DirectiveAttributes)
        {
            items.Add(new LspCompletionItem(d.Label, CompletionItemKind.Keyword, d.Detail, d.InsertText, InsertTextFormat.Snippet));
        }
        foreach (string evt in CommonEvents)
        {
            items.Add(new LspCompletionItem($"@on{evt}", CompletionItemKind.Method, $"Event handler for {evt}", $"on{evt}=\"$0\"", InsertTextFormat.Snippet));
        }
        if (textInput)
        {
            foreach (string evt in TextInputEvents)
            {
                items.Add(new LspCompletionItem($"@on{evt}", CompletionItemKind.Method, $"Event handler for {evt}", $"on{evt}=\"$0\"", InsertTextFormat.Snippet));
            }
        }
        return items;
    }

    static IReadOnlyList<LspCompletionItem> GetTagAttributeCompletions(string? tagName)
    {
        var items = new List<LspCompletionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (tagName is not null && IntrinsicElements.IsIntrinsic(tagName))
        {
            foreach (string attr in IntrinsicElements.AttributeNames(tagName))
            {
                if (seen.Add(attr))
                {
                    items.Add(new LspCompletionItem(attr, CompletionItemKind.Property, $"Intrinsic attribute on <{tagName}>", $"{attr}=\"$0\"", InsertTextFormat.Snippet));
                }
            }
        }
        else
        {
            foreach (string attr in new[] { "Class", "class", "style", "id", "aria-label" })
            {
                if (seen.Add(attr))
                {
                    items.Add(new LspCompletionItem(attr, CompletionItemKind.Property, "Common attribute", $"{attr}=\"$0\"", InsertTextFormat.Snippet));
                }
            }
        }

        foreach (var d in DirectiveAttributes)
        {
            items.Add(new LspCompletionItem(d.Label, CompletionItemKind.Keyword, d.Detail, $"@{d.InsertText}", InsertTextFormat.Snippet));
        }
        foreach (string evt in CommonEvents)
        {
            items.Add(new LspCompletionItem($"@on{evt}", CompletionItemKind.Method, $"Event handler for {evt}", $"@on{evt}=\"$0\"", InsertTextFormat.Snippet));
        }
        if (tagName is "input" or "textarea")
        {
            foreach (string evt in TextInputEvents)
            {
                items.Add(new LspCompletionItem($"@on{evt}", CompletionItemKind.Method, $"Event handler for {evt}", $"@on{evt}=\"$0\"", InsertTextFormat.Snippet));
            }
        }

        return items;
    }

    static IReadOnlyList<LspCompletionItem> GetCssPropertyCompletions()
    {
        var all = CssProperties.All;
        var items = new List<LspCompletionItem>(all.Count);
        foreach (CssProperty prop in all)
        {
            string detail = prop.InitialText is not null
                ? $"CSS property (initial: {prop.InitialText})"
                : "CSS shorthand property";
            items.Add(new LspCompletionItem(prop.Name, CompletionItemKind.Property, detail, $"{prop.Name}: $0;", InsertTextFormat.Snippet));
        }
        return items;
    }

    static IReadOnlyList<LspCompletionItem> GetTailwindCompletions()
    {
        var items = new List<LspCompletionItem>(TailwindUtilities.Length);
        foreach (var (utility, detail) in TailwindUtilities)
        {
            items.Add(new LspCompletionItem(utility, CompletionItemKind.Value, detail, utility, InsertTextFormat.PlainText));
        }
        return items;
    }

    static bool TryGetOpenTagContext(string linePrefix, out string? tagName, out bool insideClassAttr)
    {
        tagName = null;
        insideClassAttr = false;

        int lastOpen = linePrefix.LastIndexOf('<');
        int lastClose = linePrefix.LastIndexOf('>');
        if (lastOpen < 0 || lastOpen <= lastClose)
        {
            return false;
        }

        string afterLt = linePrefix.Substring(lastOpen + 1);
        if (afterLt.StartsWith("/", StringComparison.Ordinal) || afterLt.StartsWith("!", StringComparison.Ordinal))
        {
            return false;
        }

        int space = afterLt.IndexOfAny(new[] { ' ', '\t' });
        if (space < 0)
        {
            return false;
        }

        tagName = afterLt.Substring(0, space);

        // Check if cursor is inside class="..." or Class="..."
        int quoteCount = 0;
        for (int i = 0; i < afterLt.Length; i++)
        {
            if (afterLt[i] == '"') quoteCount++;
        }

        if (quoteCount % 2 == 1)
        {
            int lastQuote = afterLt.LastIndexOf('"');
            string beforeQuote = afterLt.Substring(0, lastQuote).TrimEnd();
            if (beforeQuote.EndsWith("class=", StringComparison.OrdinalIgnoreCase))
            {
                insideClassAttr = true;
            }
        }

        return true;
    }

    static bool EndsWithPartialDirective(string linePrefix)
    {
        int at = linePrefix.LastIndexOf('@');
        if (at < 0) return false;
        for (int i = at + 1; i < linePrefix.Length; i++)
        {
            char c = linePrefix[i];
            if (!char.IsLetter(c) && c != '-') return false;
        }
        return true;
    }

    static bool EndsWithPartialDirectiveAttribute(string linePrefix)
    {
        int at = linePrefix.LastIndexOf('@');
        if (at < 0) return false;
        for (int i = at + 1; i < linePrefix.Length; i++)
        {
            char c = linePrefix[i];
            if (!char.IsLetterOrDigit(c) && c != '-') return false;
        }
        return true;
    }

    static bool EndsWithPartialTag(string linePrefix)
    {
        int lt = linePrefix.LastIndexOf('<');
        if (lt < 0) return false;
        for (int i = lt + 1; i < linePrefix.Length; i++)
        {
            char c = linePrefix[i];
            if (!char.IsLetterOrDigit(c) && c != '_' && c != '.') return false;
        }
        return true;
    }

    static bool TryExtractWord(string text, int offset, bool includeLeadingAt, bool includeHyphens, out string word, out int start, out int end)
    {
        word = string.Empty;
        start = offset;
        end = offset;

        if (text.Length == 0) return false;
        if (offset >= text.Length) offset = text.Length - 1;
        if (offset < 0) return false;

        bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_' || (includeHyphens && c == '-');

        if (!IsWordChar(text[offset]) && !(includeLeadingAt && text[offset] == '@'))
        {
            if (offset > 0 && (IsWordChar(text[offset - 1]) || (includeLeadingAt && text[offset - 1] == '@')))
            {
                offset--;
            }
            else
            {
                return false;
            }
        }

        start = offset;
        while (start > 0 && IsWordChar(text[start - 1]))
        {
            start--;
        }

        if (includeLeadingAt && start > 0 && text[start - 1] == '@')
        {
            start--;
        }

        end = offset + 1;
        while (end < text.Length && IsWordChar(text[end]))
        {
            end++;
        }

        word = text.Substring(start, end - start);
        return word.Length > 0;
    }

    static int PositionToOffset(SourceText source, LspPosition position)
    {
        int line = Math.Clamp(position.Line + 1, 1, source.LineCount);
        int lineStart = source.GetLineStart(line);
        int maxOffset = source.Length;
        return Math.Clamp(lineStart + Math.Max(0, position.Character), 0, maxOffset);
    }

    static LspRange SpanToRange(SourceText source, TextSpan span)
    {
        var start = source.GetLinePosition(span.Start);
        var end = source.GetLinePosition(span.End);
        return new LspRange(
            new LspPosition(start.Line - 1, start.Column - 1),
            new LspPosition(end.Line - 1, end.Column - 1));
    }

    static string? TryGetLocalPath(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) && parsed.IsFile)
        {
            return parsed.LocalPath;
        }
        return uri.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase) ? uri : null;
    }
}
