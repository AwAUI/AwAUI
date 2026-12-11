using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AwAUI.LanguageServer;
using Xunit;

namespace AwAUI.LanguageServer.UnitTests;

public class LanguageServerAdvancedTests
{
    [Fact]
    public void MultiLineTag_TailwindV4_CompletionsHoverConflictsColorsAndCodeActions()
    {
        var service = new AwAuiLanguageService();
        string source = """
            <div
                class="bg-sky-500 p-2 flex p-4 dark:hover:text-white"
                style="display: flex; color: #3b82f6;">
                <text>Hello</text>
            </div>
            """;

        IReadOnlyList<LspDiagnostic> diags = service.OpenDocument("file:///TwTest.awaui", source);

        // Tailwind conflict diagnostic (p-2 overridden by p-4)
        Assert.Contains(diags, d => d.Code == "AW5003" && d.Source == "awaui-tailwind");

        // Tailwind completion with prefix inside multi-line tag
        string typingTw = """
            <div
                class="bg-sky-">
            </div>
            """;
        service.OpenDocument("file:///TwComplete.awaui", typingTw);
        var twItems = service.GetCompletions("file:///TwComplete.awaui", new LspPosition(1, 18));
        Assert.Contains(twItems, c => c.Label == "bg-sky-500");

        // Tailwind hover shows generated CSS + Hex color
        LspHover? hover = service.GetHover("file:///TwTest.awaui", new LspPosition(1, 14));
        Assert.NotNull(hover);
        Assert.Contains("bg-sky-500", hover!.Contents);
        Assert.Contains("background-color", hover.Contents);

        // Document colors include both Tailwind bg-sky-500 and inline CSS #3b82f6
        var colors = service.GetDocumentColors("file:///TwTest.awaui");
        Assert.True(colors.Count >= 2, $"Expected >= 2 colors, got {colors.Count}");

        // Code actions offer conflict removal and Tailwind v4 sorting
        var actions = service.GetCodeActions("file:///TwTest.awaui", new LspRange(new LspPosition(1, 12), new LspPosition(1, 30)));
        Assert.Contains(actions, a => a.Title.Contains("Remove overridden Tailwind classes", StringComparison.Ordinal));
        Assert.Contains(actions, a => a.Title.Contains("Sort Tailwind classes", StringComparison.Ordinal));
    }

    [Fact]
    public void Css4_ValuePseudoAtRuleInlineStyleAndSpecificityHover()
    {
        var service = new AwAuiLanguageService();
        string source = """
            <div style="display: f">
                <text>Hi</text>
            </div>
            <style>
                .card:ho {
                    display: fl;
                }
                @media (pref) {
                    .box:hover { color: red; }
                }
            </style>
            """;

        service.OpenDocument("file:///Css4.awaui", source);

        // Inline style value completion
        var inlineVals = service.GetCompletions("file:///Css4.awaui", new LspPosition(0, 22));
        Assert.Contains(inlineVals, c => c.Label == "flex");

        // Pseudo-class completion in selector
        var pseudos = service.GetCompletions("file:///Css4.awaui", new LspPosition(4, 12));
        Assert.Contains(pseudos, c => c.Label == ":hover");

        // Property value completion in <style>
        var propVals = service.GetCompletions("file:///Css4.awaui", new LspPosition(5, 19));
        Assert.Contains(propVals, c => c.Label == "flex");

        // @media feature completion
        var mediaFeatures = service.GetCompletions("file:///Css4.awaui", new LspPosition(7, 16));
        Assert.Contains(mediaFeatures, c => c.Label == "prefers-color-scheme");

        // Specificity hover on valid selector `.box:hover`
        LspHover? selHover = service.GetHover("file:///Css4.awaui", new LspPosition(8, 10));
        Assert.NotNull(selHover);
        Assert.Contains("Specificity", selHover!.Contents);
    }

    [Fact]
    public void Formatting_LinkedEditing_Folding_Symbols_SemanticTokens_And_IncrementalSync()
    {
        var service = new AwAuiLanguageService();
        string messy = "<div><text>Hello</text></div>";
        service.OpenDocument("file:///Fmt.awaui", messy);

        // Formatting via MarkupFormatter
        var edits = service.FormatDocument("file:///Fmt.awaui");
        Assert.NotEmpty(edits);
        Assert.Contains("\n", edits[0].NewText);

        // Linked editing ranges on <div> and </div>
        LspLinkedEditingRanges? linked = service.GetLinkedEditingRanges("file:///Fmt.awaui", new LspPosition(0, 2));
        Assert.NotNull(linked);
        Assert.Equal(2, linked!.Ranges.Count);

        // Semantic tokens non-empty
        int[] tokens = service.GetSemanticTokens("file:///Fmt.awaui");
        Assert.True(tokens.Length >= 5 && tokens.Length % 5 == 0);

        // Document symbols
        var symbols = service.GetDocumentSymbols("file:///Fmt.awaui");
        Assert.Contains(symbols, s => s.Name == "<div>");

        // Incremental sync edit
        var diagsAfter = service.ApplyChanges("file:///Fmt.awaui", new[]
        {
            new LspTextChange(new LspRange(new LspPosition(0, 11), new LspPosition(0, 16)), "World"),
        });
        Assert.Empty(diagsAfter);
        Assert.True(service.TryGetDocument("file:///Fmt.awaui", out var updated));
        Assert.Contains("World", updated!.Text);
    }

    [Fact]
    public void RealProject_MarkupCookbook_ResolvesComponentsPropsAndCSharpMembers()
    {
        string? repoRoot = FindRepoRoot();
        if (repoRoot is null) return;

        string recipePath = Path.Combine(repoRoot, "samples", "MarkupCookbook", "Recipes", "SlotsAndFragmentsRecipe.awaui");
        if (!File.Exists(recipePath)) return;

        var service = new AwAuiLanguageService();
        service.SetWorkspaceRoot(repoRoot);
        string uri = new Uri(recipePath).AbsoluteUri;
        string content = File.ReadAllText(recipePath);
        service.OpenDocument(uri, content);

        // Verify project loaded and discovered components like SlotCard / ActionPill
        Assert.True(service.TryGetDocument(uri, out var doc));
        Assert.NotNull(doc?.Project);
        var components = doc!.Project!.GetDiscoverableComponents();
        Assert.Contains(components, c => c.Name == "SlotCard");
        Assert.Contains(components, c => c.Name == "ActionPill");

        // Verify Go-to-Definition on <SlotCard> jumps to SlotCard.awaui
        int idx = content.IndexOf("<SlotCard", StringComparison.Ordinal);
        if (idx >= 0)
        {
            LspPosition pos = AwAUI.LanguageServer.Workspace.SourceMapper.OffsetToPosition(doc.Mapper.AwauiSource, idx + 2);
            var defs = service.GetDefinitions(uri, pos);
            Assert.Contains(defs, l => l.Uri.EndsWith("SlotCard.awaui", StringComparison.OrdinalIgnoreCase));
        }

        // Verify incomplete member access `@item.` in Roslyn context returns string/object members
        string probePath = Path.Combine(repoRoot, "samples", "MarkupCookbook", "Recipes", "ProbeTemp.awaui");
        string probeUri = new Uri(probePath).AbsoluteUri;
        string probeText = """
            @code {
                string greeting = "hello";
            }
            <div>
                <text>@greeting.</text>
            </div>
            """;
        service.OpenDocument(probeUri, probeText);
        var memberItems = service.GetCompletions(probeUri, new LspPosition(4, 20));
        Assert.Contains(memberItems, c => c.Label == "Length");
        Assert.Contains(memberItems, c => c.Label == "ToUpper");
    }

    static string? FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "AwAUI.slnx")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }
}
