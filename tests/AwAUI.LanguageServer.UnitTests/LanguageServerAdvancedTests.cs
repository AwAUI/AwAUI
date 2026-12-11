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
        string messy = "<div id=\"root\"><text>Hello</text></div>";
        service.OpenDocument("file:///Fmt.awaui", messy);

        // Formatting via MarkupFormatter
        var edits = service.FormatDocument("file:///Fmt.awaui");
        Assert.NotEmpty(edits);
        Assert.Contains("\n", edits[0].NewText);

        // Linked editing ranges on <div> and </div>
        LspLinkedEditingRanges? linked = service.GetLinkedEditingRanges("file:///Fmt.awaui", new LspPosition(0, 2));
        Assert.NotNull(linked);
        Assert.Equal(2, linked!.Ranges.Count);

        // Semantic tokens non-empty (attribute `id` emitted without clobbering native HTML tag coloring)
        int[] tokens = service.GetSemanticTokens("file:///Fmt.awaui");
        Assert.True(tokens.Length >= 5 && tokens.Length % 5 == 0);

        // Document symbols
        var symbols = service.GetDocumentSymbols("file:///Fmt.awaui");
        Assert.Contains(symbols, s => s.Name == "<div>");

        // Incremental sync edit
        int helloStart = messy.IndexOf("Hello", StringComparison.Ordinal);
        var diagsAfter = service.ApplyChanges("file:///Fmt.awaui", new[]
        {
            new LspTextChange(new LspRange(new LspPosition(0, helloStart), new LspPosition(0, helloStart + 5)), "World"),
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

    [Fact]
    public void RealProject_TodoApp_StateBindAndButtonIsAccentHaveZeroDiagnostics_AndRichSemanticTokens()
    {
        string? repoRoot = FindRepoRoot();
        if (repoRoot is null) return;

        string appPath = Path.Combine(repoRoot, "samples", "TodoApp", "App.awaui");
        if (!File.Exists(appPath)) return;

        var service = new AwAuiLanguageService();
        service.SetWorkspaceRoot(repoRoot);
        string uri = new Uri(appPath).AbsoluteUri;
        string content = File.ReadAllText(appPath);
        var diags = service.OpenDocument(uri, content);

        var errors = diags.Where(d => d.Severity == 1).ToList();
        Assert.Empty(errors);

        // Verify full Roslyn semantic tokens cover C# symbols (methods, fields, reactive State<T>, components, directives)
        int[] sem = service.GetSemanticTokens(uri);
        Assert.True(sem.Length >= 50 * 5, $"Expected rich semantic tokens, got {sem.Length / 5} tokens.");

        bool hasMethod = false;
        bool hasReactiveState = false;
        bool hasComponentClass = false;
        for (int i = 0; i + 4 < sem.Length; i += 5)
        {
            int type = sem[i + 3];
            int mods = sem[i + 4];
            if (type == 8) hasMethod = true;
            if (type == 2) hasComponentClass = true;
            if ((mods & 8) != 0) hasReactiveState = true;
        }
        Assert.True(hasMethod, "Expected Roslyn method semantic tokens (e.g. AddTask, FilterClass).");
        Assert.True(hasComponentClass, "Expected Component class semantic tokens (e.g. Button, SummaryBadge).");
        Assert.True(hasReactiveState, "Expected reactive State<T>/Computed<T> modification semantic tokens.");

        // Verify live hot-reload patch compilation succeeds cleanly on TodoApp/App.awaui (@bind="_draft" + <Button IsAccent="true">)
        Assert.True(service.TryGetDocument(uri, out var doc));
        if (doc?.Project is { TargetPath: { } targetPath } proj && File.Exists(targetPath))
        {
            string edited = content.Replace(">Tasks</text>", ">Tasks Hot!</text>");
            var patch = AwAUI.LanguageServer.HotReload.HotPatchCompiler.CompileAwauiPatch(edited, appPath, proj);
            Assert.True(patch.Ok, $"HotPatchCompiler failed on TodoApp/App.awaui: {patch.Error}");
            Assert.NotNull(patch.DllBytes);
        }
    }

    [Fact]
    public void RealProject_MultiTarget_ShadcnGallery_AiExample_ResolvesProjectAndTargetPath()
    {
        string? repoRoot = FindRepoRoot();
        if (repoRoot is null) return;

        string projectDir = Path.Combine(repoRoot, "samples", "ShadcnGallery", "ShadcnGallery");
        string aiPath = Path.Combine(projectDir, "Examples", "AiExample.awaui");
        if (!File.Exists(aiPath)) return;

        var service = new AwAuiLanguageService();
        service.SetWorkspaceRoot(repoRoot);
        string uri = new Uri(aiPath).AbsoluteUri;
        string content = File.ReadAllText(aiPath);
        var diags = service.OpenDocument(uri, content);

        Assert.True(service.TryGetDocument(uri, out var doc));
        Assert.NotNull(doc?.Project);
        Assert.Equal("ShadcnGallery", Path.GetFileNameWithoutExtension(doc!.Project!.ProjectPath));

        // Full reference & target assembly resolution requires ShadcnGallery to have been restored/built
        // (fresh CI runners only build LanguageServer.UnitTests, not the ShadcnGallery sample).
        bool isBuiltLocally = File.Exists(Path.Combine(projectDir, "obj", "project.assets.json"))
            && Directory.Exists(Path.Combine(projectDir, "bin"))
            && Directory.EnumerateFiles(Path.Combine(projectDir, "bin"), "ShadcnGallery.dll", SearchOption.AllDirectories).Any();
        if (!isBuiltLocally) return;

        Assert.NotEmpty(doc.Project.ReferencePaths);
        Assert.Contains(doc.Project.ReferencePaths, r => r.EndsWith("AwAUI.Shadcn.dll", StringComparison.OrdinalIgnoreCase));
        Assert.True(!string.IsNullOrEmpty(doc.Project.TargetPath) && File.Exists(doc.Project.TargetPath),
            $"Expected multi-target ShadcnGallery TargetPath to resolve to built DLL, got '{doc.Project.TargetPath}'.");

        var errors = diags.Where(d => d.Severity == 1).ToList();
        Assert.Empty(errors);
    }

    [Fact]
    public void SourceMapper_IncrementalDelete_PastLastLine_DeletesToEndOfDocument()
    {
        string updated = AwAUI.LanguageServer.Workspace.SourceMapper.ApplyChanges(
            "foo\nbar",
            new[]
            {
                new LspTextChange(new LspRange(new LspPosition(1, 0), new LspPosition(2, 0)), string.Empty),
            });

        Assert.Equal("foo\n", updated);
    }

    [Fact]
    public void TryGetLocalPath_NormalizesWindowsPercentEncodedDriveColon()
    {
        string? local = AwAuiLanguageService.TryGetLocalPath("file:///c%3A/Users/dev/App.awaui");
        Assert.NotNull(local);
        Assert.DoesNotContain("%3A", local!, StringComparison.OrdinalIgnoreCase);
        Assert.False(local!.StartsWith("\\c:", StringComparison.OrdinalIgnoreCase) || local.StartsWith("/C:", StringComparison.OrdinalIgnoreCase));
        Assert.EndsWith("App.awaui", local, StringComparison.Ordinal);
    }

    [Fact]
    public void CssPropertyCompletion_EmitsTextEditCoveringHyphenatedPrefix()
    {
        var service = new AwAuiLanguageService();
        const string uri = "file:///tmp/css-textedit-test.awaui";
        const string code = "<div class=\"card\"></div>\n<style>\n.card { background-c }\n</style>\n";
        service.OpenDocument(uri, code);

        // Cursor right after "background-c" on line 2
        int col = ".card { background-c".Length;
        var items = service.GetCompletions(uri, new LspPosition(2, col));
        var bgColor = items.FirstOrDefault(i => i.Label == "background-color");
        Assert.NotNull(bgColor);
        Assert.NotNull(bgColor!.TextEdit);
        Assert.Equal(".card { ".Length, bgColor.TextEdit!.Value.Range.Start.Character);
        Assert.Equal(col, bgColor.TextEdit.Value.Range.End.Character);
    }

    [Fact]
    public void PreviewWorker_UnmountedSessionCommand_ReturnsNoopWithoutLeakingSession()
    {
        var sessions = new Dictionary<string, AwAUI.PreviewWorker.PreviewSession>(StringComparer.Ordinal);
        string reply = AwAUI.PreviewWorker.Program.HandleCommand(
            sessions,
            "{\"id\":\"1\",\"sessionId\":\"closed-tab\",\"cmd\":\"pointer\",\"kind\":\"move\",\"x\":10,\"y\":10}");

        Assert.Contains("\"type\":\"noop\"", reply);
        Assert.Empty(sessions);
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
