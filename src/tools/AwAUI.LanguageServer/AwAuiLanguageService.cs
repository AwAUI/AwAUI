using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AwAUI.Css;
using AwAUI.Css.Introspection;
using AwAUI.Css.Values;
using AwAUI.LanguageServer.Analysis;
using AwAUI.LanguageServer.Workspace;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.Analysis;
using AwAUI.Markup.Compiler.CodeGen;
using AwAUI.Markup.Compiler.Formatting;
using AwAUI.Markup.Compiler.Syntax;
using AwAUI.Tailwind;

namespace AwAUI.LanguageServer;

/// <summary>
/// Full-stack language service for <c>.awaui</c> files combining:
/// <list type="bullet">
/// <item>Fault-tolerant <see cref="MarkupCompiler"/> AST &amp; bidirectional <see cref="SourceMapper"/>,</item>
/// <item>Live project-aware Roslyn <see cref="Microsoft.CodeAnalysis.CSharp.CSharpCompilation"/> via <see cref="WorkspaceManager"/>,</item>
/// <item>Full CSS4 introspection via <see cref="CssPropertyRegistry"/> / <see cref="CssValueIntrospection"/>,</item>
/// <item>Full project-aware Tailwind v4 introspection via <see cref="TailwindIntrospection"/>.</item>
/// </list>
/// </summary>
public sealed class AwAuiLanguageService
{
    internal static class CompletionItemKind
    {
        public const int Text = LspCompletionKind.Text;
        public const int Method = LspCompletionKind.Method;
        public const int Class = LspCompletionKind.Class;
        public const int Property = LspCompletionKind.Property;
        public const int Value = LspCompletionKind.Value;
        public const int Keyword = LspCompletionKind.Keyword;
        public const int Snippet = LspCompletionKind.Snippet;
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
        new("@inject", "inject ${1:IService} ${2:Service}", "Inject DI service", "Injects a service from IServiceProvider (or Context.Provide<T> fallback) as a zero-allocation cached property."),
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

    static readonly string[] CommonEvents =
    {
        "click", "pointerdown", "pointerup", "pointermove", "pointerenter", "pointerleave", "pointercancel",
        "keydown", "keyup", "focus", "blur", "focusin", "focusout", "wheel", "scroll",
        "tap", "doubletap", "longpress", "pan", "pinch", "rotate", "swipe", "edgeswipe", "smartmagnify",
    };

    static readonly string[] TextInputEvents = { "input", "change", "submit" };

    readonly ConcurrentDictionary<string, ProjectedDocument> _documents = new(StringComparer.Ordinal);
    readonly WorkspaceManager _workspace;
    readonly GeneratedViewManager _generatedViews = new();
    string? _workspaceRoot;

    public AwAuiLanguageService(WorkspaceManager? workspace = null)
    {
        _workspace = workspace ?? new WorkspaceManager();
    }

    public WorkspaceManager Workspace => _workspace;
    public string? WorkspaceRoot => _workspaceRoot;

    public void SetWorkspaceRoot(string? rootUriOrPath)
    {
        if (string.IsNullOrWhiteSpace(rootUriOrPath)) return;
        string? local = TryGetLocalPath(rootUriOrPath);
        _workspaceRoot = local ?? rootUriOrPath;
        _workspace.SetWorkspaceRoot(_workspaceRoot);
    }

    public bool TryGetDocument(string uri, out ProjectedDocument? doc) => _documents.TryGetValue(NormalizeDocumentUri(uri), out doc);

    public IReadOnlyList<LspDiagnostic> OpenDocument(string uri, string text) => UpdateDocument(uri, text);

    public IReadOnlyList<LspDiagnostic> ApplyChanges(string uri, IReadOnlyList<LspTextChange> changes)
    {
        string key = NormalizeDocumentUri(uri);
        if (!_documents.TryGetValue(key, out ProjectedDocument? existing))
        {
            string initial = changes.Count > 0 ? changes[changes.Count - 1].Text : string.Empty;
            return UpdateDocument(uri, initial);
        }

        string updated = SourceMapper.ApplyChanges(existing.Text, changes);
        return UpdateDocument(uri, updated);
    }

    public IReadOnlyList<LspDiagnostic> UpdateDocument(string uri, string text)
    {
        if (uri is null) throw new ArgumentNullException(nameof(uri));
        if (text is null) throw new ArgumentNullException(nameof(text));

        string key = NormalizeDocumentUri(uri);
        string? filePath = TryGetLocalPath(uri);
        ProjectContext? project = _workspace.GetOrLoadProjectForFile(filePath);

        ProjectedDocument projected;
        if (project is not null)
        {
            projected = project.ProjectAwauiDocument(uri, filePath, text);
        }
        else
        {
            var emitOptions = new CSharpEmitOptions
            {
                LineDirectiveMode = LineDirectiveMode.Enhanced,
                EmitSourceMappings = true,
                LineDirectivePath = filePath,
            };
            MarkupCompilation compiled = MarkupCompiler.Compile(text, filePath, emitOptions);
            var mapper = new SourceMapper(compiled.Analysis.Tree.Source, compiled.GeneratedCode, compiled.SourceMappings);
            projected = new ProjectedDocument(
                uri, filePath, text, compiled, mapper,
                syntaxTree: null, roslynCompilation: null, project: null,
                effectiveImports: Array.Empty<string>());
        }

        _documents[key] = projected;
        return CollectDiagnostics(projected);
    }

    public bool OnWatchedFileChanged(string uri)
    {
        string? path = TryGetLocalPath(uri);
        if (string.IsNullOrEmpty(path)) return false;

        if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            if (!_workspace.HasLoadedProject(path) && !HasOpenDocumentUnderDirectory(Path.GetDirectoryName(path)))
                return false;
            return _workspace.ReloadProject(path) is not null;
        }

        string fileName = Path.GetFileName(path);
        if (string.Equals(fileName, "project.assets.json", StringComparison.OrdinalIgnoreCase))
        {
            ProjectContext? owner = _workspace.TryGetLoadedProjectForFile(path);
            return owner is not null && _workspace.ReloadProject(owner.ProjectPath) is not null;
        }

        if (string.Equals(fileName, "Directory.Build.props", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "Directory.Packages.props", StringComparison.OrdinalIgnoreCase))
        {
            return _workspace.ReloadAllLoadedProjects() > 0;
        }

        if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
            && !path.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase)
            && !path.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        ProjectContext? project = _workspace.TryGetLoadedProjectForFile(path);
        if (project is null) return false;

        if (!string.IsNullOrEmpty(project.ProjectDir) && WorkspaceManager.IsIgnoredBuildPath(path, project.ProjectDir))
            return false;

        if (File.Exists(path))
        {
            if (TryReadFileTextShared(path, out string text))
                return project.UpdateBuffer(path, text);
            if (!File.Exists(path))
                return project.RemoveBuffer(path);
            return false;
        }

        return project.RemoveBuffer(path);
    }

    bool HasOpenDocumentUnderDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return false;
        string root;
        try { root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return false; }

        foreach (ProjectedDocument doc in _documents.Values)
        {
            if (string.IsNullOrWhiteSpace(doc.FilePath)) continue;
            string docFull;
            try { docFull = Path.GetFullPath(doc.FilePath); }
            catch { continue; }

            if (docFull.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || docFull.StartsWith(root + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    static bool TryReadFileTextShared(string path, out string text)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
                text = reader.ReadToEnd();
                return true;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(25);
            }
            catch
            {
                break;
            }
        }

        text = string.Empty;
        return false;
    }

    public IReadOnlyList<(string Uri, IReadOnlyList<LspDiagnostic> Diagnostics)> RefreshOpenDocumentsDiagnostics()
    {
        var results = new List<(string Uri, IReadOnlyList<LspDiagnostic> Diagnostics)>();
        foreach (KeyValuePair<string, ProjectedDocument> kv in _documents)
        {
            IReadOnlyList<LspDiagnostic> diags = UpdateDocument(kv.Value.Uri, kv.Value.Text);
            results.Add((kv.Value.Uri, diags));
        }
        return results;
    }

    public void CloseDocument(string uri)
    {
        if (uri is null) return;
        _documents.TryRemove(NormalizeDocumentUri(uri), out _);
    }

    public IReadOnlyList<LspDiagnostic> GetDiagnostics(string uri)
    {
        return _documents.TryGetValue(NormalizeDocumentUri(uri), out ProjectedDocument? doc)
            ? CollectDiagnostics(doc)
            : Array.Empty<LspDiagnostic>();
    }

    // ------------------------------------------------------------------
    // Completions
    // ------------------------------------------------------------------

    public IReadOnlyList<LspCompletionItem> GetCompletions(string uri, LspPosition position)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return Array.Empty<LspCompletionItem>();

        SourceText source = doc.Mapper.AwauiSource;
        int offset = SourceMapper.PositionToOffset(source, position);
        DocumentSyntax root = doc.Compilation.Analysis.Tree.Root;
        TailwindIntrospection tw = GetTailwind(doc);

        // 1. Inside <style>...</style> -> full context-aware CSS4 completions
        StyleBlockSyntax? styleBlock = FindEnclosingStyleBlock(root, offset);
        if (styleBlock is not null)
        {
            int rel = Math.Clamp(offset - styleBlock.ContentSpan.Start, 0, styleBlock.Content.Length);
            return CssAndTailwindIntelligence.GetCssCompletions(
                styleBlock.Content, rel, isInlineStyle: false,
                documentSource: source, blockContentStart: styleBlock.ContentSpan.Start);
        }

        // 2. Inside @code { ... } -> Roslyn C# completions
        CodeBlockSyntax? codeBlock = FindEnclosingCodeBlock(root, offset);
        if (codeBlock is not null)
        {
            return RoslynIntelliSense.GetCSharpCompletions(doc, offset);
        }

        // 3. Incomplete member access (`@item.`) -> Roslyn C# member completions
        ExpressionSyntax? incompleteExpr = FindPrecedingIncompleteMemberAccess(root, offset);
        if (incompleteExpr is not null)
        {
            string receiver = incompleteExpr.Code.TrimEnd();
            if (receiver.EndsWith("?.", StringComparison.Ordinal) || receiver.EndsWith("!.", StringComparison.Ordinal))
                receiver = receiver.Substring(0, receiver.Length - 2);
            else if (receiver.EndsWith('.'))
                receiver = receiver.Substring(0, receiver.Length - 1);
            return RoslynIntelliSense.GetCSharpCompletions(doc, incompleteExpr.CodeSpan.Start, explicitReceiverOverride: receiver);
        }

        // 4. Inside an open tag (supports multi-line open tags!)
        if (TryGetAstOrTextOpenTagContext(doc, offset, out OpenTagContext tagCtx))
        {
            // 4a. Inside class="..." -> local <style> classes + full Tailwind v4 completions
            if (tagCtx.InsideClassAttribute)
            {
                LspRange? replaceRange = tagCtx.ClassTokenSpan is TextSpan ts
                    ? SourceMapper.SpanToRange(source, ts)
                    : null;
                var twItems = CssAndTailwindIntelligence.GetTailwindCompletions(tw, tagCtx.ClassTokenPrefix, replaceRange);
                return MergeLocalStyleClassCompletions(root, tagCtx.ClassTokenPrefix, replaceRange, twItems);
            }

            // 4b. Inside inline style="..." -> full CSS4 property/value completions
            if (tagCtx.InsideStyleAttribute)
            {
                int styleStart = Math.Max(0, offset - tagCtx.StyleTextBeforeCursor.Length);
                return CssAndTailwindIntelligence.GetCssCompletions(
                    tagCtx.StyleTextBeforeCursor,
                    tagCtx.StyleTextBeforeCursor.Length,
                    isInlineStyle: true,
                    documentSource: source,
                    blockContentStart: styleStart);
            }

            // 4c. Inside a C# expression attribute value (@onclick="...", @bind="...", Prop="@...") -> Roslyn C# completions
            if (tagCtx.InsideExpressionAttribute)
            {
                return RoslynIntelliSense.GetCSharpCompletions(doc, offset);
            }

            // 4d. Inside an enum/role/boolean/component prop attribute value -> value completions
            //     Never fall through to attribute names while the cursor is inside quotes.
            if (tagCtx.InsideAttributeValue)
            {
                return tagCtx.AttributeName is not null
                    ? GetAttributeValueCompletions(doc, tagCtx.TagName, tagCtx.AttributeName, tagCtx.HasValueQualifier)
                    : Array.Empty<LspCompletionItem>();
            }

            // 4e. Directive attribute (`@` / `@on` / `@bind`)
            if (tagCtx.AtDirectiveAttribute)
            {
                return GetAttributeDirectiveCompletions(tagCtx.TagName);
            }

            // 4f. Attribute / Component prop completions
            return GetTagAttributeCompletions(doc, tagCtx.TagName);
        }

        // 5. Inside an explicit C# expression `@(...)` or `@{ ... }` or `@if (...)`
        if (IsInsideCSharpMappedRegion(doc, offset))
        {
            var csharp = RoslynIntelliSense.GetCSharpCompletions(doc, offset);
            if (csharp.Count > 0) return csharp;
        }

        // 6. Line-prefix / token checks for `@` directives and `<` tags
        int clampedLine = Math.Clamp(position.Line + 1, 1, Math.Max(1, source.LineCount));
        int lineStart = source.GetLineStart(clampedLine);
        string linePrefix = doc.Text.Substring(lineStart, Math.Max(0, offset - lineStart));

        if (EndsWithPartialDirective(linePrefix))
        {
            var list = new List<LspCompletionItem>(GetDirectiveCompletions());
            // Also offer C# locals/members/methods in scope for `@count` / `@HandleClick`!
            if (doc.Project is not null)
            {
                foreach (var cs in RoslynIntelliSense.GetCSharpCompletions(doc, offset, allowBuildScopeFallback: true))
                    list.Add(cs);
            }
            return list;
        }

        if (EndsWithPartialTag(linePrefix))
        {
            return GetElementAndComponentCompletions(doc, offset);
        }

        return Array.Empty<LspCompletionItem>();
    }

    // ------------------------------------------------------------------
    // Hover
    // ------------------------------------------------------------------

    public LspHover? GetHover(string uri, LspPosition position)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return null;

        SourceText source = doc.Mapper.AwauiSource;
        int offset = SourceMapper.PositionToOffset(source, position);
        DocumentSyntax root = doc.Compilation.Analysis.Tree.Root;
        TailwindIntrospection tw = GetTailwind(doc);

        // 1. Inside <style> -> CSS property or selector specificity hover
        StyleBlockSyntax? styleBlock = FindEnclosingStyleBlock(root, offset);
        if (styleBlock is not null)
        {
            int rel = offset - styleBlock.ContentSpan.Start;
            return CssAndTailwindIntelligence.GetCssHover(source, styleBlock.ContentSpan.Start, styleBlock.Content, rel);
        }

        // 2. Inside inline style="..." or class="..." -> CSS / Tailwind hover
        if (TryGetAttributeValueUnderCursor(root, source, offset, out AttributeSyntax? attr, out AttributeLiteralSyntax? lit)
            && attr is not null && lit is not null)
        {
            int contentStart = CssAndTailwindIntelligence.GetLiteralInnerStart(source, lit);
            if (string.Equals(attr.Name, "style", StringComparison.OrdinalIgnoreCase))
            {
                int rel = offset - contentStart;
                LspHover? cssHover = CssAndTailwindIntelligence.GetCssHover(source, contentStart, lit.Value, rel);
                if (cssHover is not null) return cssHover;
            }
            else if (string.Equals(attr.Name, "class", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var tok in CssAndTailwindIntelligence.TokenizeClasses(lit.Value))
                {
                    int absStart = contentStart + tok.Start;
                    int absEnd = absStart + tok.Length;
                    if (offset >= absStart && offset <= absEnd)
                    {
                        LspHover? twHover = CssAndTailwindIntelligence.GetTailwindHover(tw, source, tok.Token, TextSpan.FromBounds(absStart, absEnd));
                        if (twHover is not null) return twHover;
                    }
                }
            }
        }

        // 3. Component / Element tag hover
        ElementSyntax? tagElem = FindElementWithTagNameAt(root, offset);
        if (tagElem is not null)
        {
            LspHover? compHover = GetComponentOrElementHover(doc, tagElem);
            if (compHover is not null) return compHover;
        }

        // 4. Embedded C# symbol hover via Roslyn
        LspHover? csharpHover = RoslynIntelliSense.GetCSharpHover(doc, offset);
        if (csharpHover is not null)
            return csharpHover;

        // 5. Directives / directive attributes / built-in elements fallback hover
        if (!TryExtractWord(doc.Text, offset, out string word, out int start, out int end))
            return null;

        LspRange range = SourceMapper.SpanToRange(source, TextSpan.FromBounds(start, end));

        if (word.StartsWith('@'))
        {
            foreach (DirectiveInfo d in Directives)
            {
                if (string.Equals(d.Label, word, StringComparison.Ordinal))
                    return new LspHover($"**{d.Label}** — {d.Detail}\n\n{d.Documentation}", range);
            }

            if (word.StartsWith("@on", StringComparison.Ordinal) && word.Length > 3)
            {
                string evt = word.Substring(3);
                if (IsRuntimeEventName(evt))
                    return new LspHover($"**{word}** — AwAUI event handler\n\nSubscribes to the `{evt}` event.", range);
            }

            if (word.Equals("@bind", StringComparison.Ordinal) || word.StartsWith("@bind-", StringComparison.Ordinal))
                return new LspHover($"**{word}** — AwAUI two-way binding\n\nBinds a property to a `State<T>` or field/property.", range);

            foreach (var da in DirectiveAttributes)
            {
                if (string.Equals(da.Label, word, StringComparison.Ordinal))
                    return new LspHover($"**{da.Label}** — {da.Detail}", range);
            }
        }

        foreach (ElementInfo el in BuiltInElements)
        {
            if (string.Equals(el.Name, word, StringComparison.Ordinal))
                return new LspHover($"**<{el.Name}>** — {el.Detail}\n\n{el.Documentation}", range);
        }

        return null;
    }

    // ------------------------------------------------------------------
    // Navigation, Rename, Formatting, Code Actions, Colors, Semantics
    // ------------------------------------------------------------------

    public IReadOnlyList<LspLocation> GetDefinitions(string uri, LspPosition position)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return Array.Empty<LspLocation>();

        int offset = SourceMapper.PositionToOffset(doc.Mapper.AwauiSource, position);

        // 1. Direct Component tag navigation -> jump to Component.awaui / Component.cs or external metadata stub!
        ElementSyntax? tagElem = FindElementWithTagNameAt(doc.Compilation.Analysis.Tree.Root, offset);
        if (tagElem is not null && tagElem.ElementKind == ElementKind.Component && doc.Project is not null)
        {
            ComponentSymbolSummary? match = FindMatchingComponent(doc, tagElem.Name);
            if (match is not null)
            {
                if (!string.IsNullOrEmpty(match.SourceFilePath) && File.Exists(match.SourceFilePath))
                {
                    return new[]
                    {
                        new LspLocation(
                            RoslynIntelliSense.PathToUri(match.SourceFilePath),
                            new LspRange(new LspPosition(0, 0), new LspPosition(0, 0))),
                    };
                }

                Microsoft.CodeAnalysis.INamedTypeSymbol? metaType = ResolveComponentTypeSymbol(doc, match);
                LspLocation? metaLoc = MetadataAsSourceGenerator.TryGetLocation(metaType);
                if (metaLoc is LspLocation loc)
                    return new[] { loc };
            }
        }

        // 2. Component attribute name -> jump to property declaration (source or external metadata stub)
        if (TryFindComponentAttributeAt(doc.Compilation.Analysis.Tree.Root, offset, out ElementSyntax? ownerElem, out AttributeSyntax? attr)
            && ownerElem is not null && attr is not null && ownerElem.ElementKind == ElementKind.Component && doc.Project is not null)
        {
            ComponentSymbolSummary? comp = FindMatchingComponent(doc, ownerElem.Name);
            ComponentPropSummary? prop = comp?.Props.FirstOrDefault(p => string.Equals(p.Name, attr.Name, StringComparison.Ordinal));
            if (prop is not null)
            {
                if (!string.IsNullOrEmpty(prop.DeclaringFilePath) && File.Exists(prop.DeclaringFilePath))
                {
                    var pos = new LspPosition(prop.DeclaringLine, prop.DeclaringColumn);
                    return new[] { new LspLocation(RoslynIntelliSense.PathToUri(prop.DeclaringFilePath), new LspRange(pos, pos)) };
                }

                Microsoft.CodeAnalysis.INamedTypeSymbol? metaType = ResolveComponentTypeSymbol(doc, comp!);
                Microsoft.CodeAnalysis.ISymbol? memberSym = FindMemberOnTypeHierarchy(metaType, prop.Name);
                LspLocation? metaLoc = MetadataAsSourceGenerator.TryGetLocation(memberSym ?? metaType);
                if (metaLoc is LspLocation loc)
                    return new[] { loc };
            }
        }

        // 3. Embedded C# symbol definition via Roslyn (including metadata-as-source fallback)
        return RoslynIntelliSense.GetDefinitions(doc, offset);
    }

    /// <summary>
    /// Toggles navigation between an <c>.awaui</c> file, its generated C# projection (<c>*.awaui.g.cs</c>),
    /// and its optional code-behind partial class (<c>*.awaui.cs</c>), preserving caret context in both directions.
    /// </summary>
    public AwAuiNavigationResult ToggleView(string uri, LspPosition position, string? text = null, string? target = null)
    {
        if (string.IsNullOrWhiteSpace(uri))
            return new AwAuiNavigationResult(false, Reason: "Missing document URI.");

        string? filePath = TryGetLocalPath(uri);
        string mode = string.IsNullOrWhiteSpace(target) ? "auto" : target!.Trim();

        // 1. From .awaui -> generated C# or sibling .awaui.cs code-behind
        if (IsAwAuiPath(filePath, uri))
        {
            ProjectedDocument? doc = GetOrProjectTemporaryDocument(uri, filePath, text);
            if (doc is null)
                return new AwAuiNavigationResult(false, Reason: "Could not read or compile the .awaui document.");

            string? codeBehindPath = !string.IsNullOrWhiteSpace(doc.FilePath) ? doc.FilePath + ".cs" : null;
            bool hasCodeBehind = !string.IsNullOrEmpty(codeBehindPath) && File.Exists(codeBehindPath);

            if (string.Equals(mode, "codeBehind", StringComparison.OrdinalIgnoreCase))
            {
                if (!hasCodeBehind)
                {
                    string expected = !string.IsNullOrEmpty(codeBehindPath) ? Path.GetFileName(codeBehindPath) : "*.awaui.cs";
                    return new AwAuiNavigationResult(false, Reason: $"No code-behind file ({expected}) found next to this component.");
                }

                return BuildCodeBehindTarget(doc, position, codeBehindPath!);
            }

            // Default ("auto" or "generated"): open live generated C# projection at exact mapped position
            string? generatedPath = _generatedViews.EnsureGeneratedFile(doc);
            if (string.IsNullOrEmpty(generatedPath))
                return new AwAuiNavigationResult(false, Reason: "Failed to materialize generated C# view.");

            LspPosition genPos = MapAwauiPositionToGenerated(doc, position);
            return new AwAuiNavigationResult(
                Found: true,
                Uri: RoslynIntelliSense.PathToUri(generatedPath!),
                Range: new LspRange(genPos, genPos),
                Kind: "generated",
                IsGenerated: true,
                SourceUri: doc.Uri,
                Label: Path.GetFileName(generatedPath));
        }

        // 2. From generated C# (*.awaui.g.cs or compiler-emitted obj/.../*.g.cs) -> .awaui (or code-behind)
        if (!string.IsNullOrWhiteSpace(filePath) && _generatedViews.IsGeneratedAwAuiFile(filePath, text))
        {
            if (_generatedViews.TryResolveToAwaui(filePath!, position, text, this, out string? awauiPath, out string? awauiUri, out LspRange awauiRange)
                && !string.IsNullOrEmpty(awauiPath) && !string.IsNullOrEmpty(awauiUri))
            {
                if (string.Equals(mode, "codeBehind", StringComparison.OrdinalIgnoreCase))
                {
                    string cbPath = awauiPath! + ".cs";
                    if (File.Exists(cbPath))
                    {
                        LspPosition classPos = FindPartialClassPosition(cbPath, Path.GetFileNameWithoutExtension(awauiPath!));
                        return new AwAuiNavigationResult(
                            Found: true,
                            Uri: RoslynIntelliSense.PathToUri(cbPath),
                            Range: new LspRange(classPos, classPos),
                            Kind: "codeBehind",
                            IsGenerated: false,
                            SourceUri: awauiUri,
                            Label: Path.GetFileName(cbPath));
                    }
                    return new AwAuiNavigationResult(false, Reason: $"No code-behind file ({Path.GetFileName(cbPath)}) found.");
                }

                return new AwAuiNavigationResult(
                    Found: true,
                    Uri: awauiUri,
                    Range: awauiRange,
                    Kind: "markup",
                    IsGenerated: false,
                    SourceUri: awauiUri,
                    Label: Path.GetFileName(awauiPath));
            }
            return new AwAuiNavigationResult(false, Reason: "Could not resolve source .awaui file from generated view.");
        }

        // 3. From sibling code-behind (*.awaui.cs) -> .awaui markup (or generated C# if explicitly requested)
        if (!string.IsNullOrWhiteSpace(filePath) && filePath!.EndsWith(".awaui.cs", StringComparison.OrdinalIgnoreCase))
        {
            string awauiPath = filePath.Substring(0, filePath.Length - 3);
            if (!File.Exists(awauiPath))
                return new AwAuiNavigationResult(false, Reason: $"Sibling markup file ({Path.GetFileName(awauiPath)}) not found.");

            string awauiUri = RoslynIntelliSense.PathToUri(awauiPath);
            ProjectedDocument? awauiDoc = GetOrProjectTemporaryDocument(awauiUri, awauiPath, textOverride: null);

            if (string.Equals(mode, "generated", StringComparison.OrdinalIgnoreCase) && awauiDoc is not null)
            {
                string? genPath = _generatedViews.EnsureGeneratedFile(awauiDoc);
                if (!string.IsNullOrEmpty(genPath))
                {
                    LspPosition genPos = FindBuildMethodPosition(awauiDoc.Mapper.GeneratedSource);
                    return new AwAuiNavigationResult(
                        Found: true,
                        Uri: RoslynIntelliSense.PathToUri(genPath!),
                        Range: new LspRange(genPos, genPos),
                        Kind: "generated",
                        IsGenerated: true,
                        SourceUri: awauiUri,
                        Label: Path.GetFileName(genPath));
                }
            }

            LspRange markupRange = FindCodeBehindSymbolUsageInAwaui(filePath, position, text, awauiDoc);
            return new AwAuiNavigationResult(
                Found: true,
                Uri: awauiUri,
                Range: markupRange,
                Kind: "markup",
                IsGenerated: false,
                SourceUri: awauiUri,
                Label: Path.GetFileName(awauiPath));
        }

        return new AwAuiNavigationResult(false, Reason: "Active file is not an AwAUI markup, code-behind, or generated C# file.");
    }

    /// <summary>
    /// Resolves a runtime inspected element (from PreviewWorker Inspect-to-Source) to the exact
    /// 0-based <see cref="LspPosition"/> of its opening tag in the <c>.awaui</c> file.
    /// </summary>
    public LspPosition? TryLocateElementInMarkup(
        string filePath,
        string? tag,
        string? id,
        string? classes,
        string? textPreview,
        int tagOccurrenceIndex = -1)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !filePath.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
            return null;

        string uri = RoslynIntelliSense.PathToUri(filePath);
        MarkupSyntaxTree? tree = null;
        if (TryGetDocument(uri, out ProjectedDocument? open) && open is not null)
        {
            tree = open.Compilation.Analysis.Tree;
        }
        else if (File.Exists(filePath) && TryReadFileTextShared(filePath, out string diskText))
        {
            tree = MarkupCompiler.Analyze(diskText, filePath).Tree;
        }

        if (tree is null)
            return null;

        var elements = new List<ElementSyntax>();
        CssAndTailwindIntelligence.WalkElements(tree.Root.Items, el => elements.Add(el));
        if (elements.Count == 0)
            return null;

        // 1. Exact id="..." literal match is unambiguous
        if (!string.IsNullOrWhiteSpace(id))
        {
            foreach (ElementSyntax el in elements)
            {
                AttributeSyntax? idAttr = el.Attributes.FirstOrDefault(a => string.Equals(a.Name, "id", StringComparison.OrdinalIgnoreCase));
                string? litVal = idAttr?.Value?.LiteralValue?.Trim();
                if (string.Equals(litVal, id!.Trim(), StringComparison.Ordinal))
                    return SourceMapper.OffsetToPosition(tree.Source, el.OpenTagNameSpan.Start);
            }
        }

        string[] targetClasses = string.IsNullOrWhiteSpace(classes)
            ? Array.Empty<string>()
            : classes!.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        string trimmedText = (textPreview ?? string.Empty).Trim().TrimEnd('…');

        ElementSyntax? best = null;
        int bestScore = int.MinValue;
        int seenMatchingTag = 0;

        foreach (ElementSyntax el in elements)
        {
            bool tagMatches = !string.IsNullOrWhiteSpace(tag)
                && string.Equals(el.Name, tag, StringComparison.OrdinalIgnoreCase);

            int score = 0;
            if (tagMatches)
            {
                score += 100;
                if (tagOccurrenceIndex >= 0 && seenMatchingTag == tagOccurrenceIndex)
                    score += 35;
                seenMatchingTag++;
            }
            else if (!string.IsNullOrWhiteSpace(tag))
            {
                continue;
            }

            if (targetClasses.Length > 0)
            {
                AttributeSyntax? classAttr = el.Attributes.FirstOrDefault(a => string.Equals(a.Name, "class", StringComparison.OrdinalIgnoreCase));
                string? rawClass = classAttr?.Value?.LiteralValue;
                if (!string.IsNullOrWhiteSpace(rawClass))
                {
                    var elClasses = new HashSet<string>(
                        rawClass!.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries),
                        StringComparer.Ordinal);
                    int overlap = 0;
                    foreach (string tc in targetClasses)
                    {
                        if (elClasses.Contains(tc)) overlap++;
                    }
                    score += overlap * 20;
                    if (overlap == targetClasses.Length && elClasses.Count == targetClasses.Length)
                        score += 25;
                }
            }

            if (trimmedText.Length > 0)
            {
                string childText = ExtractDirectLiteralText(el);
                if (!string.IsNullOrEmpty(childText))
                {
                    if (string.Equals(childText, trimmedText, StringComparison.Ordinal))
                        score += 60;
                    else if (childText.Contains(trimmedText, StringComparison.Ordinal) || trimmedText.Contains(childText, StringComparison.Ordinal))
                        score += 30;
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                best = el;
            }
        }

        if (best is null)
            return null;

        return SourceMapper.OffsetToPosition(tree.Source, best.OpenTagNameSpan.Start);
    }

    internal ProjectedDocument? GetOrProjectTemporaryDocument(string uri, string? filePath, string? textOverride)
    {
        if (TryGetDocument(uri, out ProjectedDocument? open) && open is not null)
        {
            if (textOverride is null || string.Equals(open.Text, textOverride, StringComparison.Ordinal))
                return open;

            UpdateDocument(uri, textOverride);
            return TryGetDocument(uri, out ProjectedDocument? refreshed) ? refreshed : open;
        }

        string? effectiveText = textOverride;
        if (effectiveText is null && !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
        {
            if (TryReadFileTextShared(filePath!, out string diskText))
                effectiveText = diskText;
        }
        if (effectiveText is null)
            return null;

        ProjectContext? project = _workspace.GetOrLoadProjectForFile(filePath);
        if (project is not null)
            return project.ProjectAwauiDocument(uri, filePath, effectiveText);

        var emitOptions = new CSharpEmitOptions
        {
            LineDirectiveMode = LineDirectiveMode.Enhanced,
            EmitSourceMappings = true,
            LineDirectivePath = filePath,
        };
        MarkupCompilation compiled = MarkupCompiler.Compile(effectiveText, filePath, emitOptions);
        var mapper = new SourceMapper(compiled.Analysis.Tree.Source, compiled.GeneratedCode, compiled.SourceMappings);
        return new ProjectedDocument(
            uri, filePath, effectiveText, compiled, mapper,
            syntaxTree: null, roslynCompilation: null, project: null,
            effectiveImports: Array.Empty<string>());
    }

    static bool IsAwAuiPath(string? filePath, string uri) =>
        (!string.IsNullOrWhiteSpace(filePath) && filePath!.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
        || uri.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase);

    AwAuiNavigationResult BuildCodeBehindTarget(ProjectedDocument doc, LspPosition position, string codeBehindPath)
    {
        string cbUri = RoslynIntelliSense.PathToUri(codeBehindPath);
        string cbFull = Path.GetFullPath(codeBehindPath);

        // If caret in .awaui is on a symbol declared in this code-behind file, land straight on that symbol!
        int offset = SourceMapper.PositionToOffset(doc.Mapper.AwauiSource, position);
        IReadOnlyList<LspLocation> defs = RoslynIntelliSense.GetDefinitions(doc, offset);
        foreach (LspLocation def in defs)
        {
            string? defPath = TryGetLocalPath(def.Uri);
            if (!string.IsNullOrEmpty(defPath)
                && string.Equals(Path.GetFullPath(defPath!), cbFull, StringComparison.OrdinalIgnoreCase))
            {
                return new AwAuiNavigationResult(
                    Found: true,
                    Uri: def.Uri,
                    Range: def.Range,
                    Kind: "codeBehind",
                    IsGenerated: false,
                    SourceUri: doc.Uri,
                    Label: Path.GetFileName(codeBehindPath));
            }
        }

        string className = Path.GetFileNameWithoutExtension(doc.FilePath ?? string.Empty);
        LspPosition classPos = FindPartialClassPosition(codeBehindPath, className);
        return new AwAuiNavigationResult(
            Found: true,
            Uri: cbUri,
            Range: new LspRange(classPos, classPos),
            Kind: "codeBehind",
            IsGenerated: false,
            SourceUri: doc.Uri,
            Label: Path.GetFileName(codeBehindPath));
    }

    static LspPosition MapAwauiPositionToGenerated(ProjectedDocument doc, LspPosition position)
    {
        SourceText awauiSource = doc.Mapper.AwauiSource;
        SourceText genSource = doc.Mapper.GeneratedSource;
        int offset = SourceMapper.PositionToOffset(awauiSource, position);

        // Caret inside <style> block -> jump to ScopedStyleSheet / GlobalStyleSheet member in generated C#
        StyleBlockSyntax? styleBlock = FindEnclosingStyleBlock(doc.Compilation.Analysis.Tree.Root, offset);
        if (styleBlock is not null)
        {
            string genText = genSource.Text;
            int styleIdx = genText.IndexOf(styleBlock.IsGlobal ? "GlobalStyleSheet" : "ScopedStyleSheet", StringComparison.Ordinal);
            if (styleIdx < 0)
                styleIdx = genText.IndexOf("StyleSheetSource", StringComparison.Ordinal);
            if (styleIdx >= 0)
                return SourceMapper.OffsetToPosition(genSource, styleIdx);
        }

        if (doc.Mapper.TryMapAwauiToGeneratedNearest(offset, out int genOffset, out _))
            return SourceMapper.OffsetToPosition(genSource, genOffset);

        return FindBuildMethodPosition(genSource);
    }

    static LspPosition FindBuildMethodPosition(SourceText genSource)
    {
        int idx = genSource.Text.IndexOf("Build(", StringComparison.Ordinal);
        return idx >= 0 ? SourceMapper.OffsetToPosition(genSource, idx) : new LspPosition(0, 0);
    }

    static LspPosition FindPartialClassPosition(string codeBehindPath, string className)
    {
        try
        {
            if (File.Exists(codeBehindPath) && TryReadFileTextShared(codeBehindPath, out string text))
            {
                string[] lines = text.Replace("\r\n", "\n").Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Contains("class ", StringComparison.Ordinal)
                        && (string.IsNullOrEmpty(className) || lines[i].Contains(className, StringComparison.Ordinal)))
                    {
                        int col = !string.IsNullOrEmpty(className)
                            ? Math.Max(0, lines[i].IndexOf(className, StringComparison.Ordinal))
                            : 0;
                        return new LspPosition(i, col);
                    }
                }
            }
        }
        catch { }
        return new LspPosition(0, 0);
    }

    static LspRange FindCodeBehindSymbolUsageInAwaui(
        string codeBehindPath,
        LspPosition position,
        string? codeBehindTextOverride,
        ProjectedDocument? awauiDoc)
    {
        var fallback = new LspRange(new LspPosition(0, 0), new LspPosition(0, 0));
        if (awauiDoc is null) return fallback;

        string? cbText = codeBehindTextOverride;
        if (cbText is null && File.Exists(codeBehindPath))
            TryReadFileTextShared(codeBehindPath, out cbText);
        if (string.IsNullOrEmpty(cbText)) return fallback;

        var cbSource = new SourceText(cbText!);
        int cbOffset = SourceMapper.PositionToOffset(cbSource, position);
        if (!TryExtractCSharpIdentifier(cbText!, cbOffset, out string ident) || ident.Length < 2)
            return fallback;

        // Ignore C# keywords / class name itself
        if (ident is "public" or "private" or "protected" or "internal" or "partial" or "class" or "void"
            or "return" or "using" or "namespace" or "static" or "readonly" or "async" or "await" or "var"
            or "int" or "string" or "bool" or "double" or "float" or "object" or "override" or "new")
        {
            return fallback;
        }

        string? projected = ReactiveMemberProjection.ProjectedName(awauiDoc.RoslynCompilation,
            codeBehindPath, cbOffset, ident);
        if (projected is not null && IndexOfWholeIdentifier(awauiDoc.Text, projected) >= 0)
            ident = projected;

        // Prefer first occurrence inside mapped markup expressions/attributes in the .awaui file
        SourceText awauiSource = awauiDoc.Mapper.AwauiSource;
        foreach (SourceMapping m in awauiDoc.Mapper.Mappings)
        {
            if (m.Kind is SourceMappingKind.CodeBlock) continue;
            int start = Math.Clamp(m.AwauiSpan.Start, 0, awauiSource.Length);
            int len = Math.Clamp(m.AwauiSpan.Length, 0, awauiSource.Length - start);
            if (len <= 0) continue;
            string slice = awauiSource.Text.Substring(start, len);
            int idx = IndexOfWholeIdentifier(slice, ident);
            if (idx >= 0)
            {
                return SourceMapper.SpanToRange(awauiSource, new TextSpan(start + idx, ident.Length));
            }
        }

        // Secondary fallback: whole-identifier match anywhere in .awaui
        int anyIdx = IndexOfWholeIdentifier(awauiSource.Text, ident);
        if (anyIdx >= 0)
            return SourceMapper.SpanToRange(awauiSource, new TextSpan(anyIdx, ident.Length));

        return fallback;
    }

    static bool TryExtractCSharpIdentifier(string text, int offset, out string identifier)
    {
        identifier = string.Empty;
        if (string.IsNullOrEmpty(text)) return false;
        int pos = Math.Clamp(offset, 0, text.Length);
        if (pos == text.Length || !(char.IsLetterOrDigit(text[pos]) || text[pos] == '_'))
        {
            if (pos > 0 && (char.IsLetterOrDigit(text[pos - 1]) || text[pos - 1] == '_'))
                pos--;
            else
                return false;
        }

        int start = pos;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
            start--;
        int end = pos + 1;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
            end++;

        if (end <= start || (!char.IsLetter(text[start]) && text[start] != '_'))
            return false;
        identifier = text.Substring(start, end - start);
        return true;
    }

    static int IndexOfWholeIdentifier(string haystack, string identifier)
    {
        int idx = haystack.IndexOf(identifier, StringComparison.Ordinal);
        while (idx >= 0)
        {
            bool leftOk = idx == 0 || !(char.IsLetterOrDigit(haystack[idx - 1]) || haystack[idx - 1] == '_');
            int end = idx + identifier.Length;
            bool rightOk = end >= haystack.Length || !(char.IsLetterOrDigit(haystack[end]) || haystack[end] == '_');
            if (leftOk && rightOk)
                return idx;
            idx = haystack.IndexOf(identifier, idx + 1, StringComparison.Ordinal);
        }
        return -1;
    }

    static string ExtractDirectLiteralText(ElementSyntax el)
    {
        var sb = new StringBuilder();
        foreach (SyntaxNode child in el.Children)
        {
            if (child is TextSyntax t && !string.IsNullOrWhiteSpace(t.Value))
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(t.Value.Trim());
            }
        }
        return sb.ToString();
    }

    static Microsoft.CodeAnalysis.INamedTypeSymbol? ResolveComponentTypeSymbol(ProjectedDocument doc, ComponentSymbolSummary match)
    {
        if (doc.RoslynCompilation is null) return null;
        string metadataName = match.TypeParameterCount > 0
            ? $"{match.FullName}`{match.TypeParameterCount}"
            : match.FullName;
        return doc.RoslynCompilation.GetTypeByMetadataName(metadataName)
            ?? doc.RoslynCompilation.GetTypeByMetadataName(match.FullName);
    }

    static Microsoft.CodeAnalysis.ISymbol? FindMemberOnTypeHierarchy(Microsoft.CodeAnalysis.INamedTypeSymbol? type, string memberName)
    {
        for (Microsoft.CodeAnalysis.INamedTypeSymbol? cur = type; cur is not null; cur = cur.BaseType)
        {
            Microsoft.CodeAnalysis.ISymbol? member = cur.GetMembers(memberName)
                .FirstOrDefault(m => !m.IsImplicitlyDeclared && (m is Microsoft.CodeAnalysis.IPropertySymbol
                    or Microsoft.CodeAnalysis.IEventSymbol
                    or Microsoft.CodeAnalysis.IFieldSymbol
                    or Microsoft.CodeAnalysis.IMethodSymbol));
            if (member is not null)
                return member;
        }
        return null;
    }

    public IReadOnlyList<LspLocation> GetReferences(string uri, LspPosition position, bool includeDeclaration)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return Array.Empty<LspLocation>();

        int offset = SourceMapper.PositionToOffset(doc.Mapper.AwauiSource, position);
        return RoslynIntelliSense.GetReferences(doc, offset, includeDeclaration);
    }

    public LspPrepareRenameResult? PrepareRename(string uri, LspPosition position)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return null;

        int offset = SourceMapper.PositionToOffset(doc.Mapper.AwauiSource, position);
        return RoslynIntelliSense.PrepareRename(doc, offset);
    }

    public LspWorkspaceEdit? Rename(string uri, LspPosition position, string newName)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return null;

        int offset = SourceMapper.PositionToOffset(doc.Mapper.AwauiSource, position);
        return RoslynIntelliSense.Rename(doc, offset, newName);
    }

    public IReadOnlyList<LspTextEdit> FormatDocument(string uri, int tabSize = 4, bool insertSpaces = true)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return Array.Empty<LspTextEdit>();

        AwAuiFormatTextResult result = FormatTextInternal(doc.Text, tabSize, insertSpaces, doc.FilePath, doc.Compilation.Analysis.Tree);
        if (!result.Ok || !result.Changed)
            return Array.Empty<LspTextEdit>();

        SourceText source = doc.Mapper.AwauiSource;
        LspRange fullRange = SourceMapper.SpanToRange(source, new TextSpan(0, source.Length));
        return new[] { new LspTextEdit(fullRange, result.Formatted) };
    }

    /// <summary>
    /// Formats raw <c>.awaui</c> source text using the shared <see cref="MarkupFormatter"/>.
    /// Reuses the cached syntax tree when the text matches an open document; otherwise parses
    /// syntax-only (zero Roslyn overhead) so IDEs such as Rider can format unsaved buffers directly.
    /// </summary>
    public AwAuiFormatTextResult FormatText(string? uri, string? text, int tabSize = 4, bool insertSpaces = true)
    {
        ProjectedDocument? openDoc = null;
        if (!string.IsNullOrWhiteSpace(uri))
            TryGetDocument(uri!, out openDoc);

        string? filePath = openDoc?.FilePath ?? (string.IsNullOrWhiteSpace(uri) ? null : TryGetLocalPath(uri!));
        string? effectiveText = text ?? openDoc?.Text;
        if (effectiveText is null && !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
        {
            if (TryReadFileTextShared(filePath!, out string diskText))
                effectiveText = diskText;
        }

        if (effectiveText is null)
            return new AwAuiFormatTextResult(false, false, string.Empty, "Document content is not available.");

        MarkupSyntaxTree? existingTree = openDoc is not null && string.Equals(openDoc.Text, effectiveText, StringComparison.Ordinal)
            ? openDoc.Compilation.Analysis.Tree
            : null;

        return FormatTextInternal(effectiveText, tabSize, insertSpaces, filePath, existingTree);
    }

    static AwAuiFormatTextResult FormatTextInternal(
        string text,
        int tabSize,
        bool insertSpaces,
        string? filePath,
        MarkupSyntaxTree? existingTree)
    {
        MarkupSyntaxTree tree = existingTree ?? MarkupCompiler.Analyze(text, filePath).Tree;
        string newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var formatOptions = new MarkupFormatOptions(tabSize > 0 ? tabSize : 4, !insertSpaces, newLine);
        if (!MarkupFormatter.TryFormat(tree, formatOptions, out string formatted))
        {
            string? firstError = null;
            foreach (MarkupDiagnostic d in tree.Diagnostics)
            {
                if (d.IsError)
                {
                    LinePosition lp = tree.Source.GetLinePosition(Math.Clamp(d.Span.Start, 0, tree.Source.Length));
                    firstError = $"{d.Code} (line {lp.Line}, col {lp.Column}): {d.Message}";
                    break;
                }
            }
            return new AwAuiFormatTextResult(
                Ok: false,
                Changed: false,
                Formatted: text,
                Error: firstError ?? "Cannot format .awaui file because it contains syntax errors.");
        }

        bool changed = !string.Equals(formatted, text, StringComparison.Ordinal);
        return new AwAuiFormatTextResult(Ok: true, Changed: changed, Formatted: formatted);
    }

    public IReadOnlyList<LspColorInformation> GetDocumentColors(string uri)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return Array.Empty<LspColorInformation>();

        return CssAndTailwindIntelligence.CollectDocumentColors(doc.Compilation.Analysis.Tree, GetTailwind(doc));
    }

    public IReadOnlyList<LspColorPresentation> GetColorPresentations(LspColor color, LspRange range)
    {
        int r = (int)Math.Clamp(Math.Round(color.Red * 255), 0, 255);
        int g = (int)Math.Clamp(Math.Round(color.Green * 255), 0, 255);
        int b = (int)Math.Clamp(Math.Round(color.Blue * 255), 0, 255);
        int a = (int)Math.Clamp(Math.Round(color.Alpha * 255), 0, 255);

        string hex = a == 255
            ? $"#{r:x2}{g:x2}{b:x2}"
            : $"#{r:x2}{g:x2}{b:x2}{a:x2}";
        string rgb = a == 255
            ? $"rgb({r}, {g}, {b})"
            : $"rgba({r}, {g}, {b}, {Math.Round(color.Alpha, 3).ToString(CultureInfo.InvariantCulture)})";

        return new[]
        {
            new LspColorPresentation(hex, new LspTextEdit(range, hex)),
            new LspColorPresentation(rgb, new LspTextEdit(range, rgb)),
        };
    }

    public int[] GetSemanticTokens(string uri)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return Array.Empty<int>();

        return SemanticTokensProvider.Encode(doc);
    }

    public LspLinkedEditingRanges? GetLinkedEditingRanges(string uri, LspPosition position)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return null;

        SourceText source = doc.Mapper.AwauiSource;
        int offset = SourceMapper.PositionToOffset(source, position);
        ElementSyntax? elem = FindElementWithTagNameAt(doc.Compilation.Analysis.Tree.Root, offset);
        if (elem is null || elem.EndTagNameSpan is not TextSpan endSpan)
            return null;

        return new LspLinkedEditingRanges(new[]
        {
            SourceMapper.SpanToRange(source, elem.OpenTagNameSpan),
            SourceMapper.SpanToRange(source, endSpan),
        });
    }

    public IReadOnlyList<LspFoldingRange> GetFoldingRanges(string uri)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return Array.Empty<LspFoldingRange>();

        var ranges = new List<LspFoldingRange>();
        var seen = new HashSet<(int Start, int End)>();
        SourceText source = doc.Mapper.AwauiSource;

        void AddRange(int startLine, int endLine, string? kind = null)
        {
            if (endLine > startLine && seen.Add((startLine, endLine)))
                ranges.Add(new LspFoldingRange(startLine, endLine, kind));
        }

        void CollectBraceRanges(string content, int contentStartOffset)
        {
            if (string.IsNullOrEmpty(content)) return;
            var stack = new Stack<int>();
            bool inLineComment = false;
            bool inBlockComment = false;
            char stringQuote = '\0';
            for (int i = 0; i < content.Length; i++)
            {
                char ch = content[i];
                char next = i + 1 < content.Length ? content[i + 1] : '\0';
                if (inLineComment)
                {
                    if (ch == '\n') inLineComment = false;
                    continue;
                }
                if (inBlockComment)
                {
                    if (ch == '*' && next == '/') { inBlockComment = false; i++; }
                    continue;
                }
                if (stringQuote != '\0')
                {
                    if (ch == '\\' && i + 1 < content.Length) { i++; continue; }
                    if (ch == stringQuote) stringQuote = '\0';
                    continue;
                }
                if (ch == '/' && next == '/') { inLineComment = true; i++; continue; }
                if (ch == '/' && next == '*') { inBlockComment = true; i++; continue; }
                if (ch == '"' || ch == '\'') { stringQuote = ch; continue; }
                if (ch == '{')
                {
                    stack.Push(contentStartOffset + i);
                }
                else if (ch == '}' && stack.Count > 0)
                {
                    int openOffset = stack.Pop();
                    LspPosition s = SourceMapper.OffsetToPosition(source, openOffset);
                    LspPosition e = SourceMapper.OffsetToPosition(source, contentStartOffset + i);
                    AddRange(s.Line, e.Line);
                }
            }
        }

        void Walk(IReadOnlyList<SyntaxNode> nodes)
        {
            foreach (SyntaxNode node in nodes)
            {
                LspRange r = SourceMapper.SpanToRange(source, node.Span);
                if (r.End.Line > r.Start.Line)
                {
                    string? kind = node is CommentSyntax ? "comment" : null;
                    if (node is ElementSyntax or StyleBlockSyntax or CodeBlockSyntax or IfSyntax or LoopSyntax or SwitchSyntax or CommentSyntax)
                        AddRange(r.Start.Line, r.End.Line, kind);
                }

                switch (node)
                {
                    case ElementSyntax el: Walk(el.Children); break;
                    case FragmentSyntax fr: Walk(fr.Children); break;
                    case CodeBlockSyntax cbBlock:
                        CollectBraceRanges(cbBlock.Code, cbBlock.CodeSpan.Start);
                        break;
                    case StyleBlockSyntax sbBlock:
                        CollectBraceRanges(sbBlock.Content, sbBlock.ContentSpan.Start);
                        break;
                    case CodeBodySyntax cb: Walk(cb.Nodes); break;
                    case IfSyntax ifs:
                        foreach (var b in ifs.Branches) Walk(b.Body.Nodes);
                        break;
                    case LoopSyntax lp: Walk(lp.Body.Nodes); break;
                    case SwitchSyntax sw:
                        foreach (var sec in sw.Sections) Walk(sec.Nodes);
                        break;
                }
            }
        }

        Walk(doc.Compilation.Analysis.Tree.Root.Items);
        return ranges;
    }

    public IReadOnlyList<LspDocumentSymbol> GetDocumentSymbols(string uri)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return Array.Empty<LspDocumentSymbol>();

        var symbols = new List<LspDocumentSymbol>();
        SourceText source = doc.Mapper.AwauiSource;

        LspDocumentSymbol BuildElementSymbol(ElementSyntax el)
        {
            var children = new List<LspDocumentSymbol>();
            foreach (SyntaxNode child in el.Children)
            {
                if (child is ElementSyntax childEl)
                    children.Add(BuildElementSymbol(childEl));
            }
            string display = el.TypeArguments is not null ? $"<{el.Name}<{el.TypeArguments}>>" : $"<{el.Name}>";
            return new LspDocumentSymbol(
                Name: display,
                Detail: el.ElementKind == ElementKind.Component ? "Component" : "Element",
                Kind: el.ElementKind == ElementKind.Component ? LspSymbolKind.Class : LspSymbolKind.Field,
                Range: SourceMapper.SpanToRange(source, el.Span),
                SelectionRange: SourceMapper.SpanToRange(source, el.OpenTagNameSpan),
                Children: children.Count > 0 ? children : null);
        }

        foreach (SyntaxNode node in doc.Compilation.Analysis.Tree.Root.Items)
        {
            switch (node)
            {
                case ElementSyntax el:
                    symbols.Add(BuildElementSymbol(el));
                    break;
                case CodeBlockSyntax cb:
                    LspRange cbRange = SourceMapper.SpanToRange(source, cb.Span);
                    symbols.Add(new LspDocumentSymbol("@code", "C# code block", LspSymbolKind.Module, cbRange, cbRange));
                    break;
                case StyleBlockSyntax sb:
                    LspRange sbRange = SourceMapper.SpanToRange(source, sb.Span);
                    symbols.Add(new LspDocumentSymbol(sb.IsGlobal ? "<style global>" : "<style>", "Stylesheet", LspSymbolKind.File, sbRange, sbRange));
                    break;
            }
        }

        return symbols;
    }

    public IReadOnlyList<LspCodeAction> GetCodeActions(string uri, LspRange range)
    {
        if (!TryGetDocument(uri, out ProjectedDocument? doc) || doc is null)
            return Array.Empty<LspCodeAction>();

        var actions = new List<LspCodeAction>();
        SourceText source = doc.Mapper.AwauiSource;

        // 1. Tailwind quick fixes (remove overridden classes, sort Tailwind v4 classes)
        actions.AddRange(CssAndTailwindIntelligence.GetTailwindCodeActions(uri, doc.Compilation.Analysis.Tree, GetTailwind(doc), range));

        // 2. Quick fix for missing @key inside loops (`AW4008`)
        int reqStart = SourceMapper.PositionToOffset(source, range.Start);
        int reqEnd = SourceMapper.PositionToOffset(source, range.End);
        foreach (MarkupDiagnostic d in doc.Compilation.Diagnostics)
        {
            if (d.Code != "AW4008") continue;
            if (d.Span.End < reqStart || d.Span.Start > reqEnd) continue;

            ElementSyntax? elem = FindElementWithTagNameAt(doc.Compilation.Analysis.Tree.Root, d.Span.Start);
            if (elem is not null)
            {
                LspPosition insertPos = SourceMapper.OffsetToPosition(source, elem.OpenTagNameSpan.End);
                actions.Add(new LspCodeAction(
                    Title: "AwAUI: Add @key attribute",
                    Kind: "quickfix",
                    Edit: new LspWorkspaceEdit(new Dictionary<string, IReadOnlyList<LspTextEdit>>
                    {
                        [uri] = new[] { new LspTextEdit(new LspRange(insertPos, insertPos), " @key=\"item\"") },
                    }),
                    IsPreferred: true));
            }
            else if (FindFragmentAt(doc.Compilation.Analysis.Tree.Root, d.Span.Start) is { EndTagSpan: TextSpan endTagSpan } frag)
            {
                LspRange startRange = new(
                    SourceMapper.OffsetToPosition(source, frag.StartTagSpan.Start),
                    SourceMapper.OffsetToPosition(source, frag.StartTagSpan.End));
                LspRange endRange = new(
                    SourceMapper.OffsetToPosition(source, endTagSpan.Start),
                    SourceMapper.OffsetToPosition(source, endTagSpan.End));
                actions.Add(new LspCodeAction(
                    Title: "AwAUI: Convert <> to <Fragment @key=\"...\">",
                    Kind: "quickfix",
                    Edit: new LspWorkspaceEdit(new Dictionary<string, IReadOnlyList<LspTextEdit>>
                    {
                        [uri] = new[]
                        {
                            new LspTextEdit(startRange, "<Fragment @key=\"item\">"),
                            new LspTextEdit(endRange, "</Fragment>"),
                        },
                    }),
                    IsPreferred: true));
            }
        }

        // 3. Auto-import `@using` for unresolved component tag under cursor
        if (doc.Project is not null)
        {
            ElementSyntax? elem = FindElementWithTagNameAt(doc.Compilation.Analysis.Tree.Root, reqStart);
            if (elem is not null && elem.ElementKind == ElementKind.Component)
            {
                HashSet<string> imported = CollectImportedNamespaces(doc);
                foreach (ComponentSymbolSummary comp in doc.Project.GetDiscoverableComponents())
                {
                    if (!string.Equals(comp.Name, elem.Name, StringComparison.Ordinal)) continue;
                    if (string.IsNullOrEmpty(comp.Namespace) || imported.Contains(comp.Namespace)) continue;

                    LspTextEdit importEdit = BuildAddUsingEdit(source, doc.Compilation.Analysis.Tree.Root, comp.Namespace);
                    actions.Add(new LspCodeAction(
                        Title: $"AwAUI: Add @using {comp.Namespace}",
                        Kind: "quickfix",
                        Edit: new LspWorkspaceEdit(new Dictionary<string, IReadOnlyList<LspTextEdit>>
                        {
                            [uri] = new[] { importEdit },
                        }),
                        IsPreferred: true));
                }
            }
        }

        return actions;
    }

    // ------------------------------------------------------------------
    // Diagnostics Aggregation (Markup + CSS + Tailwind + Roslyn C#)
    // ------------------------------------------------------------------

    IReadOnlyList<LspDiagnostic> CollectDiagnostics(ProjectedDocument doc)
    {
        var diagnostics = new List<LspDiagnostic>();
        SourceText source = doc.Mapper.AwauiSource;

        // 1. Markup compiler diagnostics (AW4xxx)
        foreach (MarkupDiagnostic md in doc.Compilation.Diagnostics)
        {
            int severity = md.Severity switch
            {
                DiagnosticSeverity.Error => 1,
                DiagnosticSeverity.Warning => 2,
                _ => 3,
            };
            diagnostics.Add(new LspDiagnostic(
                SourceMapper.SpanToRange(source, md.Span),
                severity,
                md.Code,
                "awaui",
                md.Message));
        }

        // 2. <style> CSS diagnostics (AW2xxx)
        CollectStyleBlockDiagnostics(doc.Compilation.Analysis.Tree.Root, source, diagnostics);

        // 3. Inline style="..." CSS + Tailwind conflict diagnostics
        CssAndTailwindIntelligence.CollectInlineStyleAndTailwindDiagnostics(
            doc.Compilation.Analysis.Tree,
            GetTailwind(doc),
            diagnostics);

        // 4. Roslyn C# semantic diagnostics (CSxxxx) mapped back to .awaui
        RoslynIntelliSense.CollectRoslynDiagnostics(doc, diagnostics);

        return diagnostics;
    }

    static void CollectStyleBlockDiagnostics(DocumentSyntax root, SourceText source, List<LspDiagnostic> diagnostics)
    {
        foreach (SyntaxNode node in root.Items)
        {
            if (node is not StyleBlockSyntax styleBlock || styleBlock.IsSvg) continue;
            if (string.IsNullOrWhiteSpace(styleBlock.Content)) continue;

            StyleSheet sheet = StyleSheet.Parse(styleBlock.Content);
            var cssDiags = new List<CssDiagnostic>(sheet.Diagnostics);
            ValidateRules(sheet.Rules, cssDiags);

            int contentStart = styleBlock.ContentSpan.Start;
            foreach (CssDiagnostic cd in cssDiags)
            {
                int startOff = contentStart + Math.Clamp(cd.Range.Start.Offset, 0, styleBlock.Content.Length);
                int endOff = contentStart + Math.Clamp(cd.Range.End.Offset, 0, styleBlock.Content.Length);
                if (endOff < startOff) endOff = startOff;
                int severity = cd.Severity == CssDiagnosticSeverity.Error ? 1 : 2;
                diagnostics.Add(new LspDiagnostic(
                    SourceMapper.SpanToRange(source, TextSpan.FromBounds(startOff, endOff)),
                    severity,
                    cd.Code,
                    "awaui-css",
                    cd.Message));
            }
        }
    }

    static void ValidateRules(IReadOnlyList<CssRule> rules, List<CssDiagnostic> cssDiags)
    {
        foreach (CssRule rule in rules)
        {
            switch (rule)
            {
                case CssStyleRule sr:
                    if (sr.Declarations.Count > 0) PropertyDeclarationBlock.Parse(sr.Declarations, cssDiags);
                    break;
                case CssNestedDeclarationsRule nd:
                    if (nd.Declarations.Count > 0) PropertyDeclarationBlock.Parse(nd.Declarations, cssDiags);
                    break;
                case CssKeyframeRule kf:
                    if (kf.Declarations.Count > 0) PropertyDeclarationBlock.Parse(kf.Declarations, cssDiags);
                    break;
                case CssFontFaceRule ff:
                    if (ff.Declarations.Count > 0) PropertyDeclarationBlock.Parse(ff.Declarations, cssDiags);
                    break;
            }
            if (rule.ChildRules.Count > 0) ValidateRules(rule.ChildRules, cssDiags);
        }
    }

    // ------------------------------------------------------------------
    // Element, Component & Attribute Completion Helpers
    // ------------------------------------------------------------------

    IReadOnlyList<LspCompletionItem> GetElementAndComponentCompletions(ProjectedDocument doc, int offset)
    {
        var items = new List<LspCompletionItem>(64);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // 1. Named slots & scoped templates if inside a component element!
        ElementSyntax? parentElem = FindEnclosingParentElement(doc.Compilation.Analysis.Tree.Root, offset);
        if (parentElem is not null && parentElem.ElementKind == ElementKind.Component && doc.Project is not null)
        {
            ComponentSymbolSummary? parentComp = FindMatchingComponent(doc, parentElem.Name);
            if (parentComp is not null)
            {
                foreach (ComponentPropSummary prop in parentComp.Props)
                {
                    if (prop.Kind is not (PropKind.Slot or PropKind.Template)) continue;
                    if (!seen.Add(prop.Name)) continue;

                    string insert = prop.Kind == PropKind.Template
                        ? $"{prop.Name} Context=\"${{1:item}}\">$0</{prop.Name}>"
                        : $"{prop.Name}>$0</{prop.Name}>";
                    items.Add(new LspCompletionItem(
                        Label: prop.Name,
                        Kind: LspCompletionKind.Property,
                        Detail: $"{parentComp.Name}.{prop.Name} ({(prop.Kind == PropKind.Slot ? "Slot" : "Template")})",
                        InsertText: insert,
                        InsertTextFormat: InsertTextFormat.Snippet,
                        Documentation: prop.Documentation,
                        SortText: $"0_{prop.Name}"));
                }
            }
        }

        // 2. Intrinsic & built-in elements
        foreach (ElementInfo el in BuiltInElements)
        {
            seen.Add(el.Name);
            string insert = el.SelfClosing ? $"{el.Name} $0/>" : $"{el.Name}>$0</{el.Name}>";
            items.Add(new LspCompletionItem(
                Label: el.Name,
                Kind: char.IsUpper(el.Name[0]) ? LspCompletionKind.Class : LspCompletionKind.Keyword,
                Detail: el.Detail,
                InsertText: insert,
                InsertTextFormat: InsertTextFormat.Snippet,
                Documentation: el.Documentation,
                SortText: $"1_{el.Name}"));
        }

        // 3. Project & NuGet components from Roslyn (with automatic `@using` insertion!)
        if (doc.Project is not null)
        {
            HashSet<string> imported = CollectImportedNamespaces(doc);
            SourceText source = doc.Mapper.AwauiSource;
            DocumentSyntax root = doc.Compilation.Analysis.Tree.Root;

            foreach (ComponentSymbolSummary comp in doc.Project.GetDiscoverableComponents())
            {
                bool alreadyImported = string.IsNullOrEmpty(comp.Namespace) || imported.Contains(comp.Namespace);
                string key = alreadyImported ? comp.Name : comp.FullName;
                if (!seen.Add(key)) continue;

                string tagSnippet = comp.TypeParameterCount > 0
                    ? $"{comp.Name}<${{1:{string.Join(", ", comp.TypeParameterNames)}}}>$0</{comp.Name}>"
                    : $"{comp.Name} $0/>";

                IReadOnlyList<LspTextEdit>? autoImport = null;
                if (!alreadyImported)
                {
                    autoImport = new[] { BuildAddUsingEdit(source, root, comp.Namespace) };
                }

                string detail = alreadyImported
                    ? $"{comp.FullName} (Component)"
                    : $"{comp.FullName} (auto-import @using {comp.Namespace})";

                items.Add(new LspCompletionItem(
                    Label: comp.Name,
                    Kind: LspCompletionKind.Class,
                    Detail: detail,
                    InsertText: tagSnippet,
                    InsertTextFormat: InsertTextFormat.Snippet,
                    Documentation: comp.Documentation,
                    SortText: $"{(alreadyImported ? "1" : "2")}_{comp.Name}",
                    AdditionalTextEdits: autoImport));
            }
        }

        return items;
    }

    IReadOnlyList<LspCompletionItem> GetTagAttributeCompletions(ProjectedDocument doc, string? tagName)
    {
        var items = new List<LspCompletionItem>(48);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // 1. Intrinsic element attributes
        if (!string.IsNullOrEmpty(tagName) && IntrinsicElements.IsIntrinsic(tagName!))
        {
            foreach (string attr in IntrinsicElements.AttributeNames(tagName!))
            {
                if (!seen.Add(attr)) continue;
                items.Add(new LspCompletionItem(
                    Label: attr,
                    Kind: LspCompletionKind.Property,
                    Detail: $"Attribute on <{tagName}>",
                    InsertText: $"{attr}=\"$0\"",
                    InsertTextFormat: InsertTextFormat.Snippet,
                    SortText: $"0_{attr}"));
            }
        }
        // 2. Component props from Roslyn!
        else if (!string.IsNullOrEmpty(tagName) && doc.Project is not null)
        {
            ComponentSymbolSummary? comp = FindMatchingComponent(doc, tagName!);
            if (comp is not null)
            {
                foreach (ComponentPropSummary prop in comp.Props)
                {
                    if (prop.Kind is PropKind.Slot or PropKind.Template) continue;
                    if (!seen.Add(prop.Name)) continue;

                    string insert = prop.Kind == PropKind.Bool
                        ? prop.Name
                        : $"{prop.Name}=\"$0\"";
                    string req = prop.IsRequired ? " (required)" : string.Empty;
                    items.Add(new LspCompletionItem(
                        Label: prop.Name,
                        Kind: prop.Kind == PropKind.Delegate ? LspCompletionKind.Event : LspCompletionKind.Property,
                        Detail: $"{prop.TypeDisplay}{req}",
                        InsertText: insert,
                        InsertTextFormat: prop.Kind == PropKind.Bool ? InsertTextFormat.PlainText : InsertTextFormat.Snippet,
                        Documentation: prop.Documentation,
                        SortText: $"{(prop.IsRequired ? "0" : "1")}_{prop.Name}"));
                }
            }
        }

        // 3. Directive attributes (@bind, @key, @ref, @attributes, @on*)
        foreach (var da in DirectiveAttributes)
        {
            items.Add(new LspCompletionItem(
                Label: da.Label,
                Kind: LspCompletionKind.Keyword,
                Detail: da.Detail,
                InsertText: "@" + da.InsertText,
                InsertTextFormat: InsertTextFormat.Snippet,
                SortText: $"2_{da.Label}"));
        }

        AddEventCompletions(items, tagName, includeAtPrefix: true);
        return items;
    }

    static IReadOnlyList<LspCompletionItem> GetAttributeDirectiveCompletions(string? tagName)
    {
        var items = new List<LspCompletionItem>(DirectiveAttributes.Length + CommonEvents.Length + TextInputEvents.Length);
        foreach (var da in DirectiveAttributes)
        {
            items.Add(new LspCompletionItem(
                Label: da.Label,
                Kind: LspCompletionKind.Keyword,
                Detail: da.Detail,
                InsertText: da.InsertText,
                InsertTextFormat: InsertTextFormat.Snippet));
        }

        AddEventCompletions(items, tagName, includeAtPrefix: false);
        return items;
    }

    static void AddEventCompletions(List<LspCompletionItem> items, string? tagName, bool includeAtPrefix)
    {
        string prefix = includeAtPrefix ? "@on" : "on";
        foreach (string evt in CommonEvents)
        {
            items.Add(new LspCompletionItem(
                Label: "@on" + evt,
                Kind: LspCompletionKind.Event,
                Detail: $"Event handler for {evt}",
                InsertText: $"{prefix}{evt}=\"$0\"",
                InsertTextFormat: InsertTextFormat.Snippet,
                SortText: $"3_{evt}"));
        }

        if (string.Equals(tagName, "input", StringComparison.Ordinal)
            || string.Equals(tagName, "textarea", StringComparison.Ordinal))
        {
            foreach (string evt in TextInputEvents)
            {
                items.Add(new LspCompletionItem(
                    Label: "@on" + evt,
                    Kind: LspCompletionKind.Event,
                    Detail: $"Event handler for {evt}",
                    InsertText: $"{prefix}{evt}=\"$0\"",
                    InsertTextFormat: InsertTextFormat.Snippet,
                    SortText: $"3_{evt}"));
            }
        }
    }

    IReadOnlyList<LspCompletionItem> GetAttributeValueCompletions(ProjectedDocument doc, string? tagName, string attrName, bool hasValueQualifier)
    {
        if (string.IsNullOrEmpty(tagName)) return Array.Empty<LspCompletionItem>();

        // 1. Roslyn component prop enum / boolean value completions
        if (doc.Project is not null && !IntrinsicElements.IsIntrinsic(tagName!))
        {
            ComponentSymbolSummary? comp = FindMatchingComponent(doc, tagName!);
            ComponentPropSummary? prop = comp?.Props.FirstOrDefault(p =>
                string.Equals(p.Name, attrName, StringComparison.OrdinalIgnoreCase));
            if (prop is not null)
            {
                if (prop.EnumValues is { Count: > 0 })
                {
                    // Component values are C# expressions. Keep the member as the searchable label.
                    string prefix = "";
                    if (!hasValueQualifier && prop.EnumTypeName is { } typeName)
                    {
                        int dot = typeName.LastIndexOf('.');
                        prefix = dot < 0 || CollectImportedNamespaces(doc).Contains(typeName[..dot])
                            ? typeName[(dot + 1)..] + "."
                            : "global::" + typeName + ".";
                    }
                    var items = new List<LspCompletionItem>(prop.EnumValues.Count);
                    for (int i = 0; i < prop.EnumValues.Count; i++)
                    {
                        string val = prop.EnumValues[i];
                        items.Add(new LspCompletionItem(
                            Label: val,
                            Kind: LspCompletionKind.EnumMember,
                            Detail: prop.TypeDisplay,
                            InsertText: prefix + val,
                            InsertTextFormat: InsertTextFormat.PlainText,
                            SortText: $"0_{i:D3}_{val}"));
                    }
                    return items;
                }

                if (prop.Kind == PropKind.Bool)
                {
                    return new[]
                    {
                        new LspCompletionItem("true", LspCompletionKind.Keyword, prop.TypeDisplay, "true", InsertTextFormat.PlainText, SortText: "0_true"),
                        new LspCompletionItem("false", LspCompletionKind.Keyword, prop.TypeDisplay, "false", InsertTextFormat.PlainText, SortText: "1_false"),
                    };
                }
            }
        }

        // 2. Intrinsic HTML / ARIA enumerated & boolean attribute values
        if (string.Equals(attrName, "role", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions(
                "ARIA role",
                new[]
                {
                    "button", "checkbox", "dialog", "grid", "heading", "img", "link", "list", "listitem",
                    "main", "menu", "menuitem", "navigation", "progressbar", "radio", "region", "scrollbar",
                    "search", "separator", "slider", "spinbutton", "status", "switch", "tab", "tablist",
                    "tabpanel", "textbox", "toolbar", "tooltip", "tree", "treeitem",
                });
        }

        if (string.Equals(tagName, "input", StringComparison.Ordinal) && string.Equals(attrName, "type", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions(
                "Input type",
                new[] { "text", "password", "email", "number", "search", "tel", "url", "checkbox", "radio", "date", "time", "range", "color", "file", "hidden" });
        }

        if (string.Equals(tagName, "button", StringComparison.Ordinal) && string.Equals(attrName, "type", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("Button type", new[] { "button", "submit", "reset" });
        }

        if (string.Equals(attrName, "dir", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("Text direction", new[] { "ltr", "rtl", "auto" });
        }

        if (string.Equals(attrName, "target", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("Link target", new[] { "_self", "_blank", "_parent", "_top" });
        }

        if (string.Equals(attrName, "autocomplete", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions(
                "Autocomplete hint",
                new[] { "on", "off", "name", "email", "username", "new-password", "current-password", "one-time-code" });
        }

        if (string.Equals(attrName, "loading", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("Image loading", new[] { "eager", "lazy" });
        }

        if (string.Equals(attrName, "decoding", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("Image decoding", new[] { "sync", "async", "auto" });
        }

        if (string.Equals(tagName, "textarea", StringComparison.Ordinal) && string.Equals(attrName, "wrap", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("Textarea wrap", new[] { "soft", "hard", "off" });
        }

        if (string.Equals(attrName, "inputmode", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("Input mode", new[] { "none", "text", "decimal", "numeric", "tel", "search", "email", "url" });
        }

        if (string.Equals(attrName, "enterkeyhint", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("Enter key hint", new[] { "enter", "done", "go", "next", "previous", "search", "send" });
        }

        if (string.Equals(attrName, "tabindex", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("Tab order", new[] { "0", "-1" });
        }

        if (string.Equals(attrName, "aria-live", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("ARIA live region", new[] { "off", "polite", "assertive" });
        }

        if (string.Equals(attrName, "aria-orientation", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("ARIA orientation", new[] { "horizontal", "vertical" });
        }

        if (string.Equals(attrName, "aria-autocomplete", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("ARIA autocomplete", new[] { "none", "inline", "list", "both" });
        }

        if (string.Equals(attrName, "aria-haspopup", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("ARIA haspopup", new[] { "false", "true", "menu", "listbox", "tree", "grid", "dialog" });
        }

        if (string.Equals(attrName, "aria-checked", StringComparison.OrdinalIgnoreCase)
            || string.Equals(attrName, "aria-pressed", StringComparison.OrdinalIgnoreCase))
        {
            return BuildEnumValueCompletions("ARIA tri-state", new[] { "true", "false", "mixed" });
        }

        if (IsStandardBooleanAttribute(attrName))
        {
            return BuildEnumValueCompletions("Boolean attribute", new[] { "true", "false" });
        }

        return Array.Empty<LspCompletionItem>();
    }

    static IReadOnlyList<LspCompletionItem> BuildEnumValueCompletions(string detail, string[] values)
    {
        var items = new LspCompletionItem[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            string v = values[i];
            items[i] = new LspCompletionItem(
                Label: v,
                Kind: LspCompletionKind.EnumMember,
                Detail: detail,
                InsertText: v,
                InsertTextFormat: InsertTextFormat.PlainText,
                SortText: $"0_{i:D3}_{v}");
        }
        return items;
    }

    static bool IsStandardBooleanAttribute(string attrName) =>
        attrName.Equals("disabled", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("readonly", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("checked", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("selected", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("multiple", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("required", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("autofocus", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("hidden", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("draggable", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("spellcheck", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("contenteditable", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("aria-hidden", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("aria-disabled", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("aria-expanded", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("aria-selected", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("aria-required", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("aria-invalid", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("aria-busy", StringComparison.OrdinalIgnoreCase)
        || attrName.Equals("aria-modal", StringComparison.OrdinalIgnoreCase);

    static IReadOnlyList<LspCompletionItem> MergeLocalStyleClassCompletions(
        DocumentSyntax root,
        string prefix,
        LspRange? replaceRange,
        IReadOnlyList<LspCompletionItem> tailwindItems)
    {
        var localClasses = ExtractLocalStyleClasses(root);
        if (localClasses.Count == 0)
            return tailwindItems;

        var merged = new List<LspCompletionItem>(localClasses.Count + tailwindItems.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int localIdx = 0;

        foreach (string cls in localClasses)
        {
            if (!string.IsNullOrEmpty(prefix)
                && cls.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }
            if (!seen.Add(cls)) continue;
            merged.Add(new LspCompletionItem(
                Label: cls,
                Kind: LspCompletionKind.Value,
                Detail: "Local <style> class",
                InsertText: cls,
                InsertTextFormat: InsertTextFormat.PlainText,
                SortText: $"0000_{localIdx++:D3}_{cls}",
                TextEdit: replaceRange is LspRange r ? new LspTextEdit(r, cls) : null));
        }

        if (merged.Count == 0)
            return tailwindItems;

        foreach (LspCompletionItem tw in tailwindItems)
        {
            if (seen.Add(tw.Label))
                merged.Add(tw);
        }

        return merged;
    }

    static IReadOnlyList<string> ExtractLocalStyleClasses(DocumentSyntax root)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (SyntaxNode node in root.Items)
        {
            if (node is not StyleBlockSyntax sb || sb.IsSvg || string.IsNullOrEmpty(sb.Content))
                continue;

            string css = sb.Content;
            int len = css.Length;
            int braceDepth = 0;
            bool inComment = false;
            bool inDouble = false;
            bool inSingle = false;

            for (int i = 0; i < len; i++)
            {
                char c = css[i];
                if (inComment)
                {
                    if (c == '*' && i + 1 < len && css[i + 1] == '/') { inComment = false; i++; }
                    continue;
                }
                if (inDouble)
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '"') inDouble = false;
                    continue;
                }
                if (inSingle)
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '\'') inSingle = false;
                    continue;
                }

                if (c == '/' && i + 1 < len && css[i + 1] == '*') { inComment = true; i++; continue; }
                if (c == '"') { inDouble = true; continue; }
                if (c == '\'') { inSingle = true; continue; }

                if (c == '{')
                {
                    braceDepth++;
                    continue;
                }
                if (c == '}')
                {
                    if (braceDepth > 0) braceDepth--;
                    continue;
                }

                // Only collect `.className` selectors at top level or nested at-rule selector headers (skip declarations).
                if (c == '.' && i + 1 < len && IsCssIdentStart(css[i + 1]))
                {
                    // Check we're not inside a property declaration (e.g., `opacity: .5` is already skipped by IsCssIdentStart,
                    // and inside `{ ... }` only collect if followed by selector syntax before `{` rather than `;` / `}`).
                    if (braceDepth > 0 && !LooksLikeSelectorContext(css, i))
                        continue;

                    int start = i + 1;
                    int end = start + 1;
                    while (end < len && IsCssIdentChar(css[end])) end++;
                    string cls = css.Substring(start, end - start);
                    if (seen.Add(cls))
                        results.Add(cls);
                    i = end - 1;
                }
            }
        }

        return results;
    }

    static bool IsCssIdentStart(char c) => char.IsLetter(c) || c == '_' || c == '-';
    static bool IsCssIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '-';

    static bool LooksLikeSelectorContext(string css, int dotIndex)
    {
        for (int j = dotIndex + 1; j < css.Length; j++)
        {
            char c = css[j];
            if (c == '{') return true;
            if (c == ';' || c == '}') return false;
        }
        return false;
    }

    static IReadOnlyList<LspCompletionItem> GetDirectiveCompletions()
    {
        var items = new List<LspCompletionItem>(Directives.Length);
        foreach (DirectiveInfo d in Directives)
        {
            items.Add(new LspCompletionItem(
                Label: d.Label,
                Kind: LspCompletionKind.Keyword,
                Detail: d.Detail,
                InsertText: d.InsertText,
                InsertTextFormat: InsertTextFormat.Snippet,
                Documentation: d.Documentation,
                SortText: $"0_{d.Label}"));
        }
        return items;
    }

    // ------------------------------------------------------------------
    // AST & Multi-Line Context Inspection
    // ------------------------------------------------------------------

    readonly record struct OpenTagContext(
        string? TagName,
        bool InsideClassAttribute,
        string ClassTokenPrefix,
        TextSpan? ClassTokenSpan,
        bool InsideStyleAttribute,
        string StyleTextBeforeCursor,
        bool InsideExpressionAttribute,
        bool InsideAttributeValue,
        string? AttributeName,
        bool AtDirectiveAttribute,
        bool HasValueQualifier = false);

    static bool TryGetAstOrTextOpenTagContext(ProjectedDocument doc, int offset, out OpenTagContext ctx)
    {
        ctx = default;
        string text = doc.Text;
        int clamped = Math.Clamp(offset, 0, text.Length);

        // Scan backwards across lines to find candidate `<TagName` start, then verify forward with exact quote tracking.
        int lt = -1;
        int limit = Math.Max(0, clamped - 4096);
        for (int i = clamped - 1; i >= limit; i--)
        {
            if (text[i] == '<' && i + 1 < clamped && (char.IsLetter(text[i + 1]) || text[i + 1] == '_'))
            {
                // Verify forward from i+1 to clamped that no unquoted '>' closes this start tag before cursor.
                bool inD = false;
                bool inS = false;
                bool closedBeforeCursor = false;
                for (int k = i + 1; k < clamped; k++)
                {
                    char ch = text[k];
                    if (ch == '"' && !inS) inD = !inD;
                    else if (ch == '\'' && !inD) inS = !inS;
                    else if (!inD && !inS && ch == '>')
                    {
                        // Skip generic type args `<T>` right after tag name
                        if (k > i + 1)
                        {
                            // Check if this '>' closes a `<...>` generic argument inside the tag name
                            int openGeneric = text.IndexOf('<', i + 1, k - (i + 1));
                            int wsBefore = -1;
                            for (int s = i + 1; s < k; s++)
                                if (char.IsWhiteSpace(text[s])) { wsBefore = s; break; }
                            if (openGeneric >= 0 && (wsBefore < 0 || openGeneric < wsBefore))
                                continue;
                        }
                        closedBeforeCursor = true;
                        break;
                    }
                }
                if (!closedBeforeCursor)
                {
                    lt = i;
                    break;
                }
                return false;
            }
        }

        if (lt < 0 || lt + 1 >= clamped) return false;
        if (text[lt + 1] is '/' or '!' or '?' or '>') return false;

        // Read tag name (including optional generic type args `<T>`)
        int p = lt + 1;
        while (p < clamped && (char.IsLetterOrDigit(text[p]) || text[p] is '_' or '-' or '.')) p++;
        if (p == lt + 1) return false;
        string tagName = text.Substring(lt + 1, p - lt - 1);

        // Skip generic type args `<...>` if completed
        if (p < clamped && text[p] == '<')
        {
            int depth = 1;
            p++;
            while (p < clamped && depth > 0)
            {
                if (text[p] == '<') depth++;
                else if (text[p] == '>') depth--;
                p++;
            }
            if (depth > 0) return false; // Cursor is inside generic type args
        }

        if (p >= clamped || !char.IsWhiteSpace(text[p]))
            return false; // Still typing tag name itself

        // Parse attributes forward from `p` to `clamped` to determine exact attribute/value state
        string? currentAttr = null;
        bool insideQuote = false;
        char quoteChar = '\0';
        int quoteValueStart = -1;

        int cur = p;
        while (cur < clamped)
        {
            if (insideQuote)
            {
                if (text[cur] == quoteChar)
                {
                    insideQuote = false;
                    currentAttr = null;
                }
                cur++;
                continue;
            }

            if (char.IsWhiteSpace(text[cur])) { cur++; continue; }

            // Attribute name
            int attrStart = cur;
            while (cur < clamped && !char.IsWhiteSpace(text[cur]) && text[cur] is not ('=' or '/' or '>'))
                cur++;
            string name = text.Substring(attrStart, cur - attrStart);

            // Skip whitespace before '='
            int eqProbe = cur;
            while (eqProbe < clamped && char.IsWhiteSpace(text[eqProbe])) eqProbe++;
            if (eqProbe < clamped && text[eqProbe] == '=')
            {
                cur = eqProbe + 1;
                while (cur < clamped && char.IsWhiteSpace(text[cur])) cur++;
                if (cur < clamped && (text[cur] == '"' || text[cur] == '\''))
                {
                    insideQuote = true;
                    quoteChar = text[cur];
                    quoteValueStart = cur + 1;
                    currentAttr = name;
                    cur++;
                }
                else
                {
                    currentAttr = name;
                    // Unquoted value until whitespace
                    while (cur < clamped && !char.IsWhiteSpace(text[cur])) cur++;
                    if (cur < clamped) currentAttr = null;
                }
            }
            else
            {
                // Still typing attribute name at cursor?
                if (cur == clamped)
                {
                    bool isAt = name.StartsWith('@');
                    ctx = new OpenTagContext(tagName, false, string.Empty, null, false, string.Empty, false, false, name, isAt);
                    return true;
                }
            }
        }

        if (insideQuote && currentAttr is not null)
        {
            string valBefore = text.Substring(quoteValueStart, clamped - quoteValueStart);
            if (string.Equals(currentAttr, "class", StringComparison.OrdinalIgnoreCase))
            {
                int tokStartRel = valBefore.Length;
                while (tokStartRel > 0 && !char.IsWhiteSpace(valBefore[tokStartRel - 1]))
                    tokStartRel--;
                string tokPrefix = valBefore.Substring(tokStartRel);
                int tokStartAbs = quoteValueStart + tokStartRel;
                int tokEndAbs = clamped;
                while (tokEndAbs < text.Length && !char.IsWhiteSpace(text[tokEndAbs]) && text[tokEndAbs] != quoteChar)
                    tokEndAbs++;

                ctx = new OpenTagContext(
                    tagName,
                    InsideClassAttribute: true,
                    ClassTokenPrefix: tokPrefix,
                    ClassTokenSpan: TextSpan.FromBounds(tokStartAbs, tokEndAbs),
                    InsideStyleAttribute: false,
                    StyleTextBeforeCursor: string.Empty,
                    InsideExpressionAttribute: false,
                    InsideAttributeValue: true,
                    AttributeName: currentAttr,
                    AtDirectiveAttribute: false);
                return true;
            }

            if (string.Equals(currentAttr, "style", StringComparison.OrdinalIgnoreCase))
            {
                ctx = new OpenTagContext(
                    tagName,
                    false, string.Empty, null,
                    InsideStyleAttribute: true,
                    StyleTextBeforeCursor: valBefore,
                    InsideExpressionAttribute: false,
                    InsideAttributeValue: true,
                    AttributeName: currentAttr,
                    AtDirectiveAttribute: false);
                return true;
            }

            bool isExprAttr = currentAttr.StartsWith('@') || valBefore.Contains('@');
            ctx = new OpenTagContext(
                tagName,
                false, string.Empty, null,
                false, string.Empty,
                InsideExpressionAttribute: isExprAttr,
                InsideAttributeValue: true,
                AttributeName: currentAttr,
                AtDirectiveAttribute: false,
                HasValueQualifier: valBefore.Contains('.'));
            return true;
        }

        ctx = new OpenTagContext(tagName, false, string.Empty, null, false, string.Empty, false, false, null, false);
        return true;
    }

    static bool IsInsideCSharpMappedRegion(ProjectedDocument doc, int offset)
    {
        if (doc.Mapper.TryAwauiToGenerated(offset, out _, out SourceMapping m))
        {
            return m.Kind is SourceMappingKind.Expression
                or SourceMappingKind.AttributeValueExpression
                or SourceMappingKind.CodeBlock;
        }
        return false;
    }

    static StyleBlockSyntax? FindEnclosingStyleBlock(DocumentSyntax root, int offset)
    {
        foreach (SyntaxNode node in root.Items)
        {
            if (node is StyleBlockSyntax sb && !sb.IsSvg && offset >= sb.ContentSpan.Start && offset <= sb.ContentSpan.End)
                return sb;
        }
        return null;
    }

    static CodeBlockSyntax? FindEnclosingCodeBlock(DocumentSyntax root, int offset)
    {
        foreach (SyntaxNode node in root.Items)
        {
            if (node is CodeBlockSyntax cb && offset >= cb.CodeSpan.Start && offset <= cb.CodeSpan.End)
                return cb;
        }
        return null;
    }

    static ExpressionSyntax? FindPrecedingIncompleteMemberAccess(DocumentSyntax root, int offset)
    {
        ExpressionSyntax? found = null;
        void Walk(IReadOnlyList<SyntaxNode> nodes)
        {
            foreach (SyntaxNode node in nodes)
            {
                if (node is ExpressionSyntax expr && expr.IsIncompleteMemberAccess)
                {
                    if (offset == expr.CodeSpan.End || offset == expr.Span.End
                        || (expr.IncompleteMemberAccessSpan is TextSpan mSpan && offset >= mSpan.Start && offset <= mSpan.End))
                    {
                        found = expr;
                        return;
                    }
                }
                switch (node)
                {
                    case ElementSyntax el: Walk(el.Children); break;
                    case FragmentSyntax fr: Walk(fr.Children); break;
                    case CodeBodySyntax cb: Walk(cb.Nodes); break;
                    case IfSyntax ifs:
                        foreach (var b in ifs.Branches) Walk(b.Body.Nodes);
                        break;
                    case LoopSyntax lp: Walk(lp.Body.Nodes); break;
                    case SwitchSyntax sw:
                        foreach (var s in sw.Sections) Walk(s.Nodes);
                        break;
                }
                if (found is not null) return;
            }
        }
        Walk(root.Items);
        return found;
    }

    static ElementSyntax? FindElementWithTagNameAt(DocumentSyntax root, int offset)
    {
        ElementSyntax? found = null;
        CssAndTailwindIntelligence.WalkElements(root.Items, el =>
        {
            if (found is not null) return;
            if ((offset >= el.OpenTagNameSpan.Start && offset <= el.OpenTagNameSpan.End)
                || (el.EndTagNameSpan is TextSpan end && offset >= end.Start && offset <= end.End))
            {
                found = el;
            }
        });
        return found;
    }

    static FragmentSyntax? FindFragmentAt(DocumentSyntax root, int offset)
    {
        FragmentSyntax? found = null;
        void Walk(IEnumerable<SyntaxNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (found is not null) return;
                if (node is FragmentSyntax fr
                    && offset >= fr.StartTagSpan.Start && offset <= fr.StartTagSpan.End)
                {
                    found = fr;
                    return;
                }
                Walk(node.ChildNodes());
            }
        }
        Walk(root.Items);
        return found;
    }

    static ElementSyntax? FindEnclosingParentElement(DocumentSyntax root, int offset)
    {
        ElementSyntax? best = null;
        CssAndTailwindIntelligence.WalkElements(root.Items, el =>
        {
            if (offset > el.StartTagSpan.End && offset <= el.Span.End)
            {
                if (best is null || el.Span.Length < best.Span.Length)
                    best = el;
            }
        });
        return best;
    }

    static bool TryFindComponentAttributeAt(DocumentSyntax root, int offset, out ElementSyntax? element, out AttributeSyntax? attribute)
    {
        ElementSyntax? foundElem = null;
        AttributeSyntax? foundAttr = null;
        CssAndTailwindIntelligence.WalkElements(root.Items, el =>
        {
            if (foundAttr is not null) return;
            foreach (AttributeSyntax attr in el.Attributes)
            {
                if (offset >= attr.NameSpan.Start && offset <= attr.NameSpan.End)
                {
                    foundElem = el;
                    foundAttr = attr;
                    return;
                }
            }
        });
        element = foundElem;
        attribute = foundAttr;
        return foundAttr is not null;
    }

    static bool TryGetAttributeValueUnderCursor(
        DocumentSyntax root,
        SourceText source,
        int offset,
        out AttributeSyntax? attribute,
        out AttributeLiteralSyntax? literal)
    {
        AttributeSyntax? foundAttr = null;
        AttributeLiteralSyntax? foundLit = null;
        CssAndTailwindIntelligence.WalkElements(root.Items, el =>
        {
            if (foundLit is not null) return;
            foreach (AttributeSyntax attr in el.Attributes)
            {
                if (attr.Value is { Parts.Count: 1 } && attr.Value.Parts[0] is AttributeLiteralSyntax lit
                    && offset >= lit.Span.Start && offset <= lit.Span.End)
                {
                    foundAttr = attr;
                    foundLit = lit;
                    return;
                }
            }
        });
        attribute = foundAttr;
        literal = foundLit;
        return foundLit is not null;
    }

    LspHover? GetComponentOrElementHover(ProjectedDocument doc, ElementSyntax elem)
    {
        SourceText source = doc.Mapper.AwauiSource;
        LspRange range = SourceMapper.SpanToRange(source, elem.OpenTagNameSpan);

        if (elem.ElementKind == ElementKind.Component && doc.Project is not null)
        {
            ComponentSymbolSummary? comp = FindMatchingComponent(doc, elem.Name);
            if (comp is not null)
            {
                var sb = new StringBuilder();
                string generics = comp.TypeParameterCount > 0 ? $"<{string.Join(", ", comp.TypeParameterNames)}>" : string.Empty;
                sb.Append("**Component** `").Append(comp.FullName).Append(generics).AppendLine("`");
                if (!string.IsNullOrEmpty(comp.Documentation))
                {
                    sb.AppendLine();
                    sb.AppendLine(comp.Documentation);
                }
                if (comp.Props.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("**Props:**");
                    int shown = Math.Min(comp.Props.Count, 8);
                    for (int i = 0; i < shown; i++)
                    {
                        ComponentPropSummary p = comp.Props[i];
                        sb.Append("- `").Append(p.Name).Append("`: `").Append(p.TypeDisplay).AppendLine("`");
                    }
                    if (comp.Props.Count > shown)
                        sb.Append("- *...and ").Append(comp.Props.Count - shown).AppendLine(" more*");
                }
                return new LspHover(sb.ToString(), range);
            }
        }

        foreach (ElementInfo el in BuiltInElements)
        {
            if (string.Equals(el.Name, elem.Name, StringComparison.Ordinal))
                return new LspHover($"**<{el.Name}>** — {el.Detail}\n\n{el.Documentation}", range);
        }

        return null;
    }

    ComponentSymbolSummary? FindMatchingComponent(ProjectedDocument doc, string tagName)
    {
        if (doc.Project is null) return null;
        HashSet<string> imported = CollectImportedNamespaces(doc);
        ComponentSymbolSummary? fallback = null;
        foreach (ComponentSymbolSummary comp in doc.Project.GetDiscoverableComponents())
        {
            if (!string.Equals(comp.Name, tagName, StringComparison.Ordinal)
                && !string.Equals(comp.FullName, tagName, StringComparison.Ordinal))
            {
                continue;
            }
            if (string.IsNullOrEmpty(comp.Namespace) || imported.Contains(comp.Namespace))
                return comp;
            fallback ??= comp;
        }
        return fallback;
    }

    static HashSet<string> CollectImportedNamespaces(ProjectedDocument doc)
    {
        var set = new HashSet<string>(StringComparer.Ordinal)
        {
            "System", "System.Collections.Generic", "System.Linq", "AwAUI.UI",
            doc.Compilation.Namespace,
        };
        foreach (string ns in doc.EffectiveImports) set.Add(ns);
        if (doc.Project is not null)
        {
            foreach (string ns in doc.Project.ExtraMarkupNamespaces) set.Add(ns);
            foreach (string ns in doc.Project.BuiltInMarkupNamespaces) set.Add(ns);
        }
        foreach (SyntaxNode node in doc.Compilation.Analysis.Tree.Root.Items)
        {
            if (node is DirectiveSyntax d && d.Name == "using" && !string.IsNullOrWhiteSpace(d.Value))
                set.Add(d.Value.Trim().TrimEnd(';'));
        }
        return set;
    }

    static LspTextEdit BuildAddUsingEdit(SourceText source, DocumentSyntax root, string ns)
    {
        int insertLine = 0;
        foreach (SyntaxNode node in root.Items)
        {
            if (node is DirectiveSyntax d && d.Name == "using")
            {
                LspRange r = SourceMapper.SpanToRange(source, d.Span);
                insertLine = Math.Max(insertLine, r.End.Line + 1);
            }
        }
        var pos = new LspPosition(insertLine, 0);
        return new LspTextEdit(new LspRange(pos, pos), $"@using {ns}\n");
    }

    TailwindIntrospection GetTailwind(ProjectedDocument doc) =>
        doc.Project?.GetTailwindIntrospection() ?? _workspace.DefaultTailwindIntrospection;

    static bool IsRuntimeEventName(string eventName)
    {
        foreach (string evt in CommonEvents)
            if (string.Equals(evt, eventName, StringComparison.Ordinal)) return true;
        foreach (string evt in TextInputEvents)
            if (string.Equals(evt, eventName, StringComparison.Ordinal)) return true;
        return false;
    }

    static bool EndsWithPartialDirective(string linePrefix)
    {
        int at = linePrefix.LastIndexOf('@');
        if (at < 0) return false;
        if (at > 0 && (char.IsLetterOrDigit(linePrefix[at - 1]) || linePrefix[at - 1] == '@')) return false;
        for (int i = at + 1; i < linePrefix.Length; i++)
            if (!char.IsLetter(linePrefix[i])) return false;
        return true;
    }

    static bool EndsWithPartialTag(string linePrefix)
    {
        int lt = linePrefix.LastIndexOf('<');
        if (lt < 0) return false;
        int gt = linePrefix.LastIndexOf('>');
        if (gt > lt) return false;
        for (int i = lt + 1; i < linePrefix.Length; i++)
            if (!char.IsLetterOrDigit(linePrefix[i]) && linePrefix[i] != '_' && linePrefix[i] != '.') return false;
        return true;
    }

    static bool TryExtractWord(string text, int offset, out string word, out int start, out int end)
    {
        word = string.Empty;
        start = offset;
        end = offset;
        if (text.Length == 0) return false;
        int probe = Math.Clamp(offset, 0, text.Length - 1);
        if (!IsWordChar(text[probe]) && probe > 0 && IsWordChar(text[probe - 1]))
            probe--;
        if (!IsWordChar(text[probe])) return false;

        start = probe;
        while (start > 0 && IsWordChar(text[start - 1])) start--;
        end = probe + 1;
        while (end < text.Length && IsWordChar(text[end])) end++;
        word = text.Substring(start, end - start);
        return word.Length > 0;
    }

    static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '@' or '-' or '_';

    internal static string NormalizeDocumentUri(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
            return string.Empty;
        string? local = TryGetLocalPath(uri);
        if (!string.IsNullOrEmpty(local))
        {
            try
            {
                string full = Path.GetFullPath(local);
                // Normalize Windows drive letter casing so file:///c%3A/... and file:///C:/... map identically.
                if (full.Length >= 2 && full[1] == ':' && char.IsLower(full[0]))
                    full = char.ToUpperInvariant(full[0]) + full.Substring(1);
                return new Uri(full).AbsoluteUri;
            }
            catch { }
        }
        return uri;
    }

    public static string? TryGetLocalPath(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
            return null;

        // Normalize Java's File.toURI() single-slash form (file:/Users/... or file:/C:/...) to RFC 8089
        // triple-slash form (file:///...), because .NET's Uri.TryCreate rejects single-slash file URIs.
        string normalized = uri.Trim();
        if (normalized.StartsWith("file:/", StringComparison.OrdinalIgnoreCase)
            && !normalized.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            normalized = string.Concat("file:///", normalized.AsSpan(6));
        }

        // Normalize VS Code's Windows percent-encoded drive colon (file:///c%3A/...) before Uri.TryCreate,
        // because .NET's Uri.LocalPath otherwise produces an invalid leading backslash (\c:\...).
        if (normalized.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)
            && normalized.Length >= 12
            && char.IsAsciiLetter(normalized[8])
            && normalized.AsSpan(9, 3).Equals("%3A", StringComparison.OrdinalIgnoreCase))
        {
            normalized = string.Concat("file:///", char.ToUpperInvariant(normalized[8]).ToString(), ":", normalized.AsSpan(12));
        }

        if (Uri.TryCreate(normalized, UriKind.Absolute, out Uri? parsed) && parsed.IsFile)
        {
            string local = parsed.LocalPath;
            // Strip stray leading slash/backslash before a Windows drive letter (e.g. /C:/foo or \c:\foo).
            if (local.Length >= 3 && (local[0] == '/' || local[0] == '\\') && char.IsAsciiLetter(local[1]) && local[2] == ':')
                local = local.Substring(1);
            return local;
        }
        return null;
    }
}
