using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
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
    public void AW4008_ShorthandFragmentInLoop_OffersConvertToKeyedFragmentQuickFix()
    {
        var service = new AwAuiLanguageService();
        const string uri = "file:///LoopFrag.awaui";
        string source = """
            @foreach (var item in items)
            {
                <>
                    <div>@item</div>
                    <div class="divider" />
                </>
            }
            """;

        IReadOnlyList<LspDiagnostic> diags = service.OpenDocument(uri, source);
        LspDiagnostic aw4008 = Assert.Single(diags, d => d.Code == "AW4008");

        var actions = service.GetCodeActions(uri, aw4008.Range);
        LspCodeAction fix = Assert.Single(actions, a => a.Title.Contains("<Fragment @key", StringComparison.Ordinal));
        Assert.NotNull(fix.Edit);
        IReadOnlyList<LspTextEdit> edits = fix.Edit!.Changes[uri];
        Assert.Equal(2, edits.Count);
        Assert.Equal("<Fragment @key=\"item\">", edits[0].NewText);
        Assert.Equal("</Fragment>", edits[1].NewText);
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
    public void Formatting_collection_elements_respects_editor_tabs_and_crlf()
    {
        const string uri = "file:///Collections.awaui";
        var service = new AwAuiLanguageService();
        service.OpenDocument(uri, "@code {\r\nint[] ids =\r\n[\r\n1,\r\n2\r\n];\r\n}\r\n");
        var edit = Assert.Single(service.FormatDocument(uri, tabSize: 4, insertSpaces: false));
        Assert.Equal("@code {\r\n\tint[] ids =\r\n\t[\r\n\t\t1,\r\n\t\t2\r\n\t];\r\n}\r\n", edit.NewText);
        service.UpdateDocument(uri, edit.NewText);
        Assert.Empty(service.FormatDocument(uri, tabSize: 4, insertSpaces: false));
    }

    [Fact]
    public void Formatting_LinkedEditing_Folding_Symbols_SemanticTokens_And_IncrementalSync()
    {
        var service = new AwAuiLanguageService();
        string messy = "<div id=\"root\"><text>Hello</text></div>";
        service.OpenDocument("file:///Fmt.awaui", messy);

        // Formatting via MarkupFormatter (default 4 spaces, plus custom tabSize / tabs / CRLF)
        var edits = service.FormatDocument("file:///Fmt.awaui");
        Assert.NotEmpty(edits);
        Assert.Contains("\n    <text>Hello</text>\n", edits[0].NewText);

        var twoSpaceEdits = service.FormatDocument("file:///Fmt.awaui", tabSize: 2, insertSpaces: true);
        Assert.NotEmpty(twoSpaceEdits);
        Assert.Contains("\n  <text>Hello</text>\n", twoSpaceEdits[0].NewText);

        var tabEdits = service.FormatDocument("file:///Fmt.awaui", tabSize: 4, insertSpaces: false);
        Assert.NotEmpty(tabEdits);
        Assert.Contains("\n\t<text>Hello</text>\n", tabEdits[0].NewText);

        service.OpenDocument("file:///FmtCrlf.awaui", "<div>\r\n<text>Hi</text>\r\n</div>\r\n");
        var crlfEdits = service.FormatDocument("file:///FmtCrlf.awaui", tabSize: 2, insertSpaces: true);
        Assert.NotEmpty(crlfEdits);
        Assert.Equal("<div>\r\n  <text>Hi</text>\r\n</div>\r\n", crlfEdits[0].NewText);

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
    public void TryGetLocalPath_NormalizesJavaSingleSlashFileUri()
    {
        string? unix = AwAuiLanguageService.TryGetLocalPath("file:/Users/token/My%20Project/MainPage.awaui");
        Assert.Equal("/Users/token/My Project/MainPage.awaui", unix?.Replace('\\', '/'));

        string? win = AwAuiLanguageService.TryGetLocalPath("file:/c%3A/Users/dev/MainPage.awaui");
        Assert.NotNull(win);
        Assert.DoesNotContain("%3A", win!, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("MainPage.awaui", win, StringComparison.Ordinal);

        var service = new AwAuiLanguageService();
        service.OpenDocument("file:/Users/token/code/Scribe/MainPage.awaui", "<div class=\"card\"></div>\n<style>\n.card { background-c }\n</style>\n");
        var items = service.GetCompletions("file:///Users/token/code/Scribe/MainPage.awaui", new LspPosition(2, ".card { background-c".Length));
        Assert.Contains(items, i => i.Label == "background-color");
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

    [Fact]
    public void RiderAndVsNonCanonicalUri_ResolvesFoldingDefinitionsCompletionsAndHover()
    {
        // Regression test for Issue #13 & #14: Rider/VS send non-canonical URIs (e.g. percent-encoded
        // characters / lowercase Windows drive) while UpdateDocument stores normalized URI keys.
        var service = new AwAuiLanguageService();
        string openUri = "file:///tmp/my%20app/FoldingTest.awaui";
        string queryUri = "file:///tmp/my app/FoldingTest.awaui";
        const string source = """
            <div>
                <text>@(GetGreeting())</text>
            </div>

            <style>
            .card {
                color: red;
            }
            </style>

            @code {
                string GetGreeting()
                {
                    return "hi";
                }
            }
            """;

        service.OpenDocument(openUri, source);

        var folds = service.GetFoldingRanges(queryUri);
        Assert.NotEmpty(folds);
        // Should fold <div>, <style>, .card { ... }, @code { ... }, and GetGreeting() { ... }
        Assert.True(folds.Count >= 5, $"Expected at least 5 folding ranges (markup + style rule + @code method), got {folds.Count}");

        var symbols = service.GetDocumentSymbols(queryUri);
        Assert.NotEmpty(symbols);

        // Hover & completions via non-canonical URI must also resolve the document
        var hover = service.GetHover(queryUri, new LspPosition(6, 5));
        Assert.NotNull(hover);

        // Real-project Go-to-Definition via a non-canonical percent-encoded URI (like Rider/VS send)
        string? repoRoot = FindRepoRoot();
        if (repoRoot is not null)
        {
            string recipePath = Path.Combine(repoRoot, "samples", "MarkupCookbook", "Recipes", "CompositionAndSlots.awaui");
            if (File.Exists(recipePath))
            {
                service.SetWorkspaceRoot(repoRoot);
                string canonicalUri = new Uri(recipePath).AbsoluteUri;
                // Simulate Rider/VS percent-encoding characters in the URI differently from .NET's AbsoluteUri
                string encodedQueryUri = canonicalUri.Replace("CompositionAndSlots", "CompositionAndSlots%2Eawaui").Replace("%2Eawaui.awaui", "%2Eawaui");
                string recipeContent = File.ReadAllText(recipePath);
                service.OpenDocument(canonicalUri, recipeContent);
                Assert.True(service.TryGetDocument(encodedQueryUri, out var recipeDoc));
                int idx = recipeContent.IndexOf("<SlotCard", StringComparison.Ordinal);
                if (idx >= 0)
                {
                    LspPosition pos = AwAUI.LanguageServer.Workspace.SourceMapper.OffsetToPosition(recipeDoc!.Mapper.AwauiSource, idx + 2);
                    var defs = service.GetDefinitions(encodedQueryUri, pos);
                    Assert.Contains(defs, l => l.Uri.EndsWith("SlotCard.awaui", StringComparison.OrdinalIgnoreCase));
                }
            }
        }
    }

    [Fact]
    public void ExternalMetadataSymbol_GoToDefinition_GeneratesCachedMetadataStubFile()
    {
        // Regression test for Issue #13: Go-to-Definition on NuGet/framework components, attributes,
        // and C# symbols (not in local source) must generate a readable metadata-as-source stub file.
        string? repoRoot = FindRepoRoot();
        if (repoRoot is null) return;

        string appPath = Path.Combine(repoRoot, "samples", "TodoApp", "App.awaui");
        if (!File.Exists(appPath)) return;

        var service = new AwAuiLanguageService();
        service.SetWorkspaceRoot(repoRoot);
        string uri = new Uri(appPath).AbsoluteUri;
        string content = File.ReadAllText(appPath);
        service.OpenDocument(uri, content);
        Assert.True(service.TryGetDocument(uri, out var doc));

        // 1. External component tag <Button> (from AwAUI.Controls assembly)
        int btnIdx = content.IndexOf("<Button", StringComparison.Ordinal);
        Assert.True(btnIdx >= 0);
        LspPosition btnPos = AwAUI.LanguageServer.Workspace.SourceMapper.OffsetToPosition(doc!.Mapper.AwauiSource, btnIdx + 2);
        var btnDefs = service.GetDefinitions(uri, btnPos);
        Assert.NotEmpty(btnDefs);
        string? btnStubPath = AwAuiLanguageService.TryGetLocalPath(btnDefs[0].Uri);
        Assert.NotNull(btnStubPath);
        Assert.True(File.Exists(btnStubPath!), $"Expected metadata stub file at {btnStubPath}");
        string btnStubText = File.ReadAllText(btnStubPath!);
        Assert.Contains("class Button", btnStubText);

        // 2. External component attribute (IsAccent on <Button>)
        int attrIdx = content.IndexOf("IsAccent", btnIdx, StringComparison.Ordinal);
        if (attrIdx >= 0)
        {
            LspPosition attrPos = AwAUI.LanguageServer.Workspace.SourceMapper.OffsetToPosition(doc.Mapper.AwauiSource, attrIdx + 2);
            var attrDefs = service.GetDefinitions(uri, attrPos);
            Assert.NotEmpty(attrDefs);
            string? propStubPath = AwAuiLanguageService.TryGetLocalPath(attrDefs[0].Uri);
            Assert.NotNull(propStubPath);
            string[] lines = File.ReadAllLines(propStubPath!);
            Assert.InRange(attrDefs[0].Range.Start.Line, 0, lines.Length - 1);
            Assert.Contains("IsAccent", lines[attrDefs[0].Range.Start.Line]);
        }
    }

    [Fact]
    public void PreviewSession_StandaloneMount_ResolvesExternalReferencePaths_AndPreservesPreviousPreviewOnError()
    {
        // Regression test for Issue #14: standalone preview must resolve external NuGet/project DLLs
        // (like AwAUI.Shadcn) via referencePaths, and failed reloads must not wipe an already-mounted preview.
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-preview-ref-test-" + Guid.NewGuid().ToString("N"));
        string depDir = Path.Combine(tempDir, "nuget-cache");
        string emptyProbeDir = Path.Combine(tempDir, "empty-probe");
        Directory.CreateDirectory(depDir);
        Directory.CreateDirectory(emptyProbeDir);

        try
        {
            // 1. Compile an external helper library (simulating AwAUI.Shadcn.dll in a NuGet cache folder)
            var tpaRefs = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(File.Exists)
                .Select(p => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(p))
                .ToList();
            tpaRefs.Add(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(AwAUI.UI.Component).Assembly.Location));

            string depDllPath = Path.Combine(depDir, "FakeShadcnLib.dll");
            var depComp = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
                "FakeShadcnLib",
                new[]
                {
                    Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                        namespace FakeShadcn;
                        public sealed class BadgeHelper
                        {
                            public static string Label => "Hello from FakeShadcn";
                        }
                        """),
                },
                tpaRefs,
                new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
            using (var depFs = File.Create(depDllPath))
            {
                var depEmit = depComp.Emit(depFs);
                Assert.True(depEmit.Success, string.Join("\n", depEmit.Diagnostics));
            }

            // 2. Compile an in-memory standalone AwAUI component that uses FakeShadcn.BadgeHelper
            var compRefs = new List<Microsoft.CodeAnalysis.MetadataReference>(tpaRefs)
            {
                Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(depDllPath),
            };
            var compComp = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
                "StandalonePreviewTest",
                new[]
                {
                    Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                        using AwAUI.UI;
                        using FakeShadcn;
                        namespace TestPreview;
                        public sealed class DemoCard : Component
                        {
                            protected override Node Build() => new Div { Children = { new Text(BadgeHelper.Label) } };
                        }
                        """),
                },
                compRefs,
                new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
            using var ms = new MemoryStream();
            var compEmit = compComp.Emit(ms);
            Assert.True(compEmit.Success, string.Join("\n", compEmit.Diagnostics));
            byte[] standaloneBytes = ms.ToArray();

            using var session = new AwAUI.PreviewWorker.PreviewSession();

            // Mounting WITH referencePaths resolves FakeShadcnLib.dll even though emptyProbeDir has no DLLs!
            var variants = session.LoadStandaloneBytesAndMount(
                standaloneBytes,
                pdbBytes: null,
                componentTypeName: "TestPreview.DemoCard",
                variantId: null,
                probeDirectory: emptyProbeDir,
                referencePaths: new[] { depDllPath });
            Assert.NotEmpty(variants);
            Assert.True(session.IsMounted);
            var frame = session.RenderFrame();
            Assert.True(frame.PngBytes.Length > 0);
            Assert.Null(frame.Error);

            // A subsequent failing reload (assembly with no Component types) throws, yet preserves the previously mounted preview!
            Assert.Throws<InvalidOperationException>(() =>
                session.LoadStandaloneBytesAndMount(
                    File.ReadAllBytes(depDllPath),
                    pdbBytes: null,
                    componentTypeName: "TestPreview.DoesNotExist",
                    variantId: null,
                    probeDirectory: emptyProbeDir,
                    referencePaths: new[] { depDllPath }));
            Assert.True(session.IsMounted, "Failed reload must not wipe the previously mounted preview session.");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void EventHandlerLambda_GoToDefinition_ResolvesClassMethodAndModelProperty()
    {
        // Regression test for issue #17: Ctrl+Click on class & method inside
        // @onclick="() => PlatformBridge.OpenUrl(link.Url)" with <ImplicitUsings>enable</ImplicitUsings>
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-gotodef-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string csprojPath = Path.Combine(tempDir, "DemoApp.csproj");
            File.WriteAllText(csprojPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                </Project>
                """);

            string bridgePath = Path.Combine(tempDir, "PlatformBridge.cs");
            File.WriteAllText(bridgePath, """
                namespace DemoApp;

                public static class PlatformBridge
                {
                    public static void OpenUrl(string url) { }
                }
                """);

            string modelsPath = Path.Combine(tempDir, "AppModels.cs");
            File.WriteAllText(modelsPath, """
                namespace DemoApp;

                public sealed record LinkItem(string Title, string Url);
                """);

            string awauiPath = Path.Combine(tempDir, "AboutPage.awaui");
            string awauiText = """
                <div class="grid">
                    @foreach (var link in Links)
                    {
                        <div @key="link.Title" class="card" @onclick="() => PlatformBridge.OpenUrl(link.Url)">
                            <text>@link.Title</text>
                        </div>
                    }
                </div>

                @code {
                    private readonly List<LinkItem> Links = new();
                }
                """;
            File.WriteAllText(awauiPath, awauiText);

            var svc = new AwAuiLanguageService();
            svc.SetWorkspaceRoot(tempDir);
            string uri = new Uri(awauiPath).AbsoluteUri;
            svc.OpenDocument(uri, awauiText);

            string[] lines = awauiText.Replace("\r\n", "\n").Split('\n');
            int onclickLine = Array.FindIndex(lines, l => l.Contains("PlatformBridge.OpenUrl", StringComparison.Ordinal));
            Assert.True(onclickLine >= 0);

            int classCol = lines[onclickLine].IndexOf("PlatformBridge", StringComparison.Ordinal) + 2;
            int methodCol = lines[onclickLine].IndexOf("OpenUrl", StringComparison.Ordinal) + 2;
            int urlCol = lines[onclickLine].IndexOf("link.Url", StringComparison.Ordinal) + "link.".Length + 1;

            // 1. Go to Definition on class `PlatformBridge` -> PlatformBridge.cs line 2
            var classDefs = svc.GetDefinitions(uri, new LspPosition(onclickLine, classCol));
            Assert.NotEmpty(classDefs);
            Assert.Contains(classDefs, d => d.Uri.EndsWith("PlatformBridge.cs", StringComparison.OrdinalIgnoreCase) && d.Range.Start.Line == 2);

            // 2. Go to Definition on method `OpenUrl` -> PlatformBridge.cs line 4
            var methodDefs = svc.GetDefinitions(uri, new LspPosition(onclickLine, methodCol));
            Assert.NotEmpty(methodDefs);
            Assert.Contains(methodDefs, d => d.Uri.EndsWith("PlatformBridge.cs", StringComparison.OrdinalIgnoreCase) && d.Range.Start.Line == 4);

            // 3. Go to Definition on model property `Url` -> AppModels.cs line 2
            var propDefs = svc.GetDefinitions(uri, new LspPosition(onclickLine, urlCol));
            Assert.NotEmpty(propDefs);
            Assert.Contains(propDefs, d => d.Uri.EndsWith("AppModels.cs", StringComparison.OrdinalIgnoreCase) && d.Range.Start.Line == 2);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AttributeValueCompletions_SupportComponentEnumsBools_LocalStyleClasses_AndNoAttributeFallthrough()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-attrval-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string csprojPath = Path.Combine(tempDir, "DemoApp.csproj");
            File.WriteAllText(csprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="AwAUI.UI" HintPath="{typeof(AwAUI.UI.Component).Assembly.Location}" />
                  </ItemGroup>
                </Project>
                """);

            string compPath = Path.Combine(tempDir, "DemoBadge.cs");
            File.WriteAllText(compPath, """
                namespace DemoApp
                {
                    public enum BadgeTone { Info, Warning, Danger }

                    public sealed class DemoBadge : AwAUI.UI.Component
                    {
                        protected override AwAUI.UI.Node Build() => new AwAUI.UI.Div();
                        public BadgeTone Tone { get; set; }
                        public External.CaptionStyle? Caption { get; set; }
                        public bool? Solid { get; set; }
                        public string Label { get; set; } = string.Empty;
                    }
                }

                namespace External
                {
                    public enum CaptionStyle { Windows, MacOS }
                }
                """);

            string awauiPath = Path.Combine(tempDir, "BadgePage.awaui");
            string awauiText = """
                <div class="pa">
                    <DemoBadge Tone="" Solid="" Label="" Caption="" />
                    <button type=""></button>
                    <div id="" aria-live=""></div>
                </div>

                <style>
                /* .ignored-comment { } */
                .page-shell { opacity: .5; }
                @media (min-width: 640px) {
                    .panel-card { padding: 12px; }
                }
                </style>
                """;
            File.WriteAllText(awauiPath, awauiText);

            var svc = new AwAuiLanguageService();
            svc.SetWorkspaceRoot(tempDir);
            string uri = new Uri(awauiPath).AbsoluteUri;
            svc.OpenDocument(uri, awauiText);

            string[] lines = awauiText.Replace("\r\n", "\n").Split('\n');

            // 1. Local <style> class selectors suggested inside class="pa|" (and comments/decimals excluded)
            int classCol = lines[0].IndexOf("pa\"", StringComparison.Ordinal) + 2;
            var classItems = svc.GetCompletions(uri, new LspPosition(0, classCol));
            Assert.Contains(classItems, i => i.Label == "page-shell" && i.Detail == "Local <style> class");
            Assert.Contains(classItems, i => i.Label == "panel-card" && i.Detail == "Local <style> class");
            Assert.DoesNotContain(classItems, i => i.Label == "ignored-comment");

            // 2. Component enum prop value completion (`Tone="|"`)
            int toneCol = lines[1].IndexOf("Tone=\"\"", StringComparison.Ordinal) + "Tone=\"".Length;
            var toneItems = svc.GetCompletions(uri, new LspPosition(1, toneCol));
            Assert.Contains(toneItems, i => i.Label == "Info");
            var warning = Assert.Single(toneItems, i => i.Label == "Warning");
            Assert.Equal("BadgeTone.Warning", warning.InsertText);
            Assert.Contains(toneItems, i => i.Label == "Danger");
            Assert.DoesNotContain(toneItems, i => i.Label == "Label");

            int captionCol = lines[1].IndexOf("Caption=\"\"", StringComparison.Ordinal) + "Caption=\"".Length;
            var captions = svc.GetCompletions(uri, new LspPosition(1, captionCol));
            var windows = Assert.Single(captions, i => i.Label == "Windows");
            Assert.Equal("global::External.CaptionStyle.Windows", windows.InsertText);

            // 3. Component nullable bool prop value completion (`Solid="|"`)
            int solidCol = lines[1].IndexOf("Solid=\"\"", StringComparison.Ordinal) + "Solid=\"".Length;
            var solidItems = svc.GetCompletions(uri, new LspPosition(1, solidCol));
            Assert.Contains(solidItems, i => i.Label == "true");
            Assert.Contains(solidItems, i => i.Label == "false");

            // 4. Free-text component/HTML attribute value never falls through to attribute names
            int labelCol = lines[1].IndexOf("Label=\"\"", StringComparison.Ordinal) + "Label=\"".Length;
            var labelItems = svc.GetCompletions(uri, new LspPosition(1, labelCol));
            Assert.Empty(labelItems);

            int idCol = lines[3].IndexOf("id=\"\"", StringComparison.Ordinal) + "id=\"".Length;
            var idItems = svc.GetCompletions(uri, new LspPosition(3, idCol));
            Assert.Empty(idItems);

            // 5. Standard HTML & ARIA enumerated attribute values
            int btnTypeCol = lines[2].IndexOf("type=\"\"", StringComparison.Ordinal) + "type=\"".Length;
            var btnTypeItems = svc.GetCompletions(uri, new LspPosition(2, btnTypeCol));
            Assert.Contains(btnTypeItems, i => i.Label == "submit");
            Assert.Contains(btnTypeItems, i => i.Label == "button");

            int liveCol = lines[3].IndexOf("aria-live=\"\"", StringComparison.Ordinal) + "aria-live=\"".Length;
            var liveItems = svc.GetCompletions(uri, new LspPosition(3, liveCol));
            Assert.Contains(liveItems, i => i.Label == "polite");
            Assert.Contains(liveItems, i => i.Label == "assertive");

            var diagnostics = svc.OpenDocument(uri,
                $"""<DemoBadge Tone="{warning.InsertText}" Caption="{windows.InsertText}" />""");
            Assert.DoesNotContain(diagnostics, d => d.Severity == 1);

            // A user who already typed the qualifier should only get the member.
            const string prefix = "<DemoBadge Tone=\"BadgeTone.";
            svc.OpenDocument(uri, prefix + "\" />");
            var qualified = svc.GetCompletions(uri, new LspPosition(0, prefix.Length));
            Assert.Contains(qualified, i => i.Label == "Warning" && i.InsertText == "Warning");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task WatchedFiles_NewOrdinaryCSharpFile_ClearsCs0246_AndIgnoresBuildArtifacts_EndToEnd()
    {
        // Regression test for Issue #40: opening MainPage.awaui first, then adding a new ordinary .cs
        // file (DIManager.cs) defining DataManager referenced via TryUseService(out DataManager? dm),
        // must clear CS0246/CS0452/CS1061 immediately on workspace/didChangeWatchedFiles while ignoring
        // obj/bin/.vs generated .cs files and unrelated unloaded projects.
        string tempRoot = Path.Combine(Path.GetTempPath(), "awaui-issue40-test-" + Guid.NewGuid().ToString("N"));
        string appDir = Path.Combine(tempRoot, "DemoApp");
        string otherDir = Path.Combine(tempRoot, "OtherApp");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(otherDir);

        try
        {
            string uiDll = typeof(AwAUI.UI.Component).Assembly.Location;
            string csprojPath = Path.Combine(appDir, "DemoApp.csproj");
            File.WriteAllText(csprojPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="AwAUI.UI">
                      <HintPath>{uiDll}</HintPath>
                    </Reference>
                  </ItemGroup>
                </Project>
                """);

            File.WriteAllText(Path.Combine(appDir, "ServiceExtensions.cs"), """
                using System.Diagnostics.CodeAnalysis;
                using AwAUI.UI;

                namespace DemoApp;

                public static class ServiceExtensions
                {
                    public static bool TryUseService<T>(this Component component, [NotNullWhen(true)] out T? service) where T : class
                    {
                        service = null;
                        return false;
                    }
                }
                """);

            string awauiPath = Path.Combine(appDir, "MainPage.awaui");
            string awauiText = """
                <div>
                    <text>@_message</text>
                </div>

                @code {
                    string _message = string.Empty;

                    void Load()
                    {
                        if (this.TryUseService(out DataManager? dm))
                        {
                            _message = dm.Greeting;
                        }
                    }
                }
                """;
            File.WriteAllText(awauiPath, awauiText);

            // Unloaded sibling project
            File.WriteAllText(Path.Combine(otherDir, "OtherApp.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);
            string otherCsPath = Path.Combine(otherDir, "Helper.cs");
            File.WriteAllText(otherCsPath, "namespace OtherApp; public sealed class Helper { }");

            var clientToServer = new Pipe();
            var serverToClient = new Pipe();
            using var serverTransport = new JsonRpcTransport(
                clientToServer.Reader.AsStream(),
                serverToClient.Writer.AsStream());
            using var clientTransport = new JsonRpcTransport(
                serverToClient.Reader.AsStream(),
                clientToServer.Writer.AsStream());

            var server = new LanguageServer(serverTransport);
            Task<int> serverTask = server.RunAsync();

            // 1. initialize with workspace.didChangeWatchedFiles.dynamicRegistration = true
            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteNumber("id", 1);
                w.WriteString("method", "initialize");
                w.WriteStartObject("params");
                w.WriteString("rootUri", new Uri(tempRoot).AbsoluteUri);
                w.WriteStartObject("capabilities");
                w.WriteStartObject("workspace");
                w.WriteStartObject("didChangeWatchedFiles");
                w.WriteBoolean("dynamicRegistration", true);
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
            });

            using JsonDocument? initResp = await clientTransport.ReadMessageAsync();
            Assert.NotNull(initResp);
            Assert.Equal(1, initResp!.RootElement.GetProperty("id").GetInt32());

            // 2. initialized -> server dynamically registers watchers including **/*.cs
            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteString("method", "initialized");
                w.WriteStartObject("params");
                w.WriteEndObject();
                w.WriteEndObject();
            });

            using JsonDocument? regReq = await clientTransport.ReadMessageAsync();
            Assert.NotNull(regReq);
            Assert.Equal("client/registerCapability", regReq!.RootElement.GetProperty("method").GetString());
            var watchers = regReq.RootElement.GetProperty("params")
                .GetProperty("registrations")[0]
                .GetProperty("registerOptions")
                .GetProperty("watchers")
                .EnumerateArray()
                .Select(e => e.GetProperty("globPattern").GetString())
                .ToList();
            Assert.Contains("**/*.cs", watchers);
            Assert.Contains("**/*.awaui", watchers);
            Assert.Contains("**/*.css", watchers);
            Assert.Contains("**/*.csproj", watchers);

            // Acknowledge server's registerCapability request (should be ignored cleanly)
            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteString("id", regReq.RootElement.GetProperty("id").GetString());
                w.WriteNull("result");
                w.WriteEndObject();
            });

            // 3. Open MainPage.awaui BEFORE DIManager.cs exists -> CS0246 reported
            string awauiUri = new Uri(awauiPath).AbsoluteUri;
            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteString("method", "textDocument/didOpen");
                w.WriteStartObject("params");
                w.WriteStartObject("textDocument");
                w.WriteString("uri", awauiUri);
                w.WriteString("languageId", "awaui");
                w.WriteNumber("version", 1);
                w.WriteString("text", awauiText);
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
            });

            using JsonDocument? openDiagMsg = await clientTransport.ReadMessageAsync();
            Assert.NotNull(openDiagMsg);
            Assert.Equal("textDocument/publishDiagnostics", openDiagMsg!.RootElement.GetProperty("method").GetString());
            var openCodes = openDiagMsg.RootElement.GetProperty("params").GetProperty("diagnostics")
                .EnumerateArray()
                .Select(d => d.GetProperty("code").GetString())
                .ToList();
            Assert.Contains("CS0246", openCodes);

            // 4. obj/, bin/, .vs/, and unloaded-project .cs notifications must be ignored (no publishDiagnostics)
            string objCsPath = Path.Combine(appDir, "obj", "Debug", "net10.0", "DemoApp.AssemblyInfo.cs");
            string binCsPath = Path.Combine(appDir, "bin", "Debug", "net10.0", "Generated.cs");
            string vsCsPath = Path.Combine(appDir, ".vs", "Temp.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(objCsPath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(binCsPath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(vsCsPath)!);
            File.WriteAllText(objCsPath, "namespace DemoApp; public sealed class DataManager { public string Greeting => \"from-obj\"; }");
            File.WriteAllText(binCsPath, "namespace DemoApp; public sealed class DataManager { public string Greeting => \"from-bin\"; }");
            File.WriteAllText(vsCsPath, "namespace DemoApp; public sealed class DataManager { public string Greeting => \"from-vs\"; }");

            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteString("method", "workspace/didChangeWatchedFiles");
                w.WriteStartObject("params");
                w.WriteStartArray("changes");
                foreach (string ignoredPath in new[] { objCsPath, binCsPath, vsCsPath, otherCsPath })
                {
                    w.WriteStartObject();
                    w.WriteString("uri", new Uri(ignoredPath).AbsoluteUri);
                    w.WriteNumber("type", 1);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteEndObject();
            });

            // Send a synchronous request right after; the next server message must be its response (not publishDiagnostics)
            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteNumber("id", 2);
                w.WriteString("method", "textDocument/documentSymbol");
                w.WriteStartObject("params");
                w.WriteStartObject("textDocument");
                w.WriteString("uri", awauiUri);
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
            });

            using JsonDocument? symResp = await clientTransport.ReadMessageAsync();
            Assert.NotNull(symResp);
            Assert.True(symResp!.RootElement.TryGetProperty("id", out var symId) && symId.GetInt32() == 2,
                $"Expected documentSymbol response id=2 without spurious publishDiagnostics, got: {symResp.RootElement.GetRawText()}");
            Assert.False(server.Service.Workspace.HasLoadedProject(Path.Combine(otherDir, "OtherApp.csproj")));

            // 5. Create new ordinary C# file DIManager.cs defining DataManager -> CS0246 clears immediately
            string diManagerPath = Path.Combine(appDir, "DIManager.cs");
            File.WriteAllText(diManagerPath, """
                namespace DemoApp;

                public sealed class DataManager
                {
                    public string Greeting => "Hello DI";
                }
                """);

            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteString("method", "workspace/didChangeWatchedFiles");
                w.WriteStartObject("params");
                w.WriteStartArray("changes");
                w.WriteStartObject();
                w.WriteString("uri", new Uri(diManagerPath).AbsoluteUri);
                w.WriteNumber("type", 1);
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteEndObject();
            });

            using JsonDocument? clearedDiagMsg = await clientTransport.ReadMessageAsync();
            Assert.NotNull(clearedDiagMsg);
            Assert.Equal("textDocument/publishDiagnostics", clearedDiagMsg!.RootElement.GetProperty("method").GetString());
            var clearedErrors = clearedDiagMsg.RootElement.GetProperty("params").GetProperty("diagnostics")
                .EnumerateArray()
                .Where(d => d.GetProperty("severity").GetInt32() == 1)
                .ToList();
            Assert.Empty(clearedErrors);

            // 6. Delete DIManager.cs -> CS0246 returns on didChangeWatchedFiles
            File.Delete(diManagerPath);
            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteString("method", "workspace/didChangeWatchedFiles");
                w.WriteStartObject("params");
                w.WriteStartArray("changes");
                w.WriteStartObject();
                w.WriteString("uri", new Uri(diManagerPath).AbsoluteUri);
                w.WriteNumber("type", 3);
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteEndObject();
            });

            using JsonDocument? deletedDiagMsg = await clientTransport.ReadMessageAsync();
            Assert.NotNull(deletedDiagMsg);
            Assert.Equal("textDocument/publishDiagnostics", deletedDiagMsg!.RootElement.GetProperty("method").GetString());
            var deletedCodes = deletedDiagMsg.RootElement.GetProperty("params").GetProperty("diagnostics")
                .EnumerateArray()
                .Select(d => d.GetProperty("code").GetString())
                .ToList();
            Assert.Contains("CS0246", deletedCodes);

            // 7. shutdown + exit
            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteNumber("id", 3);
                w.WriteString("method", "shutdown");
                w.WriteEndObject();
            });
            using JsonDocument? shutdownResp = await clientTransport.ReadMessageAsync();
            Assert.NotNull(shutdownResp);

            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteString("method", "exit");
                w.WriteEndObject();
            });

            Assert.Equal(0, await serverTask);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void OnWatchedFileChanged_DeduplicatesIdenticalContent_AndProjectContextIgnoresObjBinBuffers()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-watch-filter-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string uiDll = typeof(AwAUI.UI.Component).Assembly.Location;
            File.WriteAllText(Path.Combine(tempDir, "FilterApp.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                  <ItemGroup>
                    <Reference Include="AwAUI.UI">
                      <HintPath>{uiDll}</HintPath>
                    </Reference>
                  </ItemGroup>
                </Project>
                """);

            string awauiPath = Path.Combine(tempDir, "Page.awaui");
            File.WriteAllText(awauiPath, "<div><text>Hello</text></div>");

            var svc = new AwAuiLanguageService();
            svc.SetWorkspaceRoot(tempDir);
            string awauiUri = new Uri(awauiPath).AbsoluteUri;
            svc.OpenDocument(awauiUri, "<div><text>Hello</text></div>");

            Assert.True(svc.TryGetDocument(awauiUri, out var doc));
            Assert.NotNull(doc?.Project);

            // Direct UpdateBuffer/RemoveBuffer on obj/ and bin/ must be ignored
            string objFile = Path.Combine(tempDir, "obj", "Debug", "net10.0", "Generated.g.cs");
            string binFile = Path.Combine(tempDir, "bin", "Debug", "net10.0", "Copied.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(objFile)!);
            Directory.CreateDirectory(Path.GetDirectoryName(binFile)!);
            File.WriteAllText(objFile, "public class FromObj { }");
            File.WriteAllText(binFile, "public class FromBin { }");

            Assert.False(doc!.Project!.UpdateBuffer(objFile, "public class FromObj { }"));
            Assert.False(doc.Project.UpdateBuffer(binFile, "public class FromBin { }"));
            Assert.False(doc.Project.RemoveBuffer(objFile));
            Assert.False(doc.Project.RemoveBuffer(binFile));
            Assert.False(svc.OnWatchedFileChanged(new Uri(objFile).AbsoluteUri));
            Assert.False(svc.OnWatchedFileChanged(new Uri(binFile).AbsoluteUri));

            // New ordinary .cs file: created -> changed (same content = no-op) -> modified -> deleted
            string svcFile = Path.Combine(tempDir, "Services", "MyService.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(svcFile)!);
            File.WriteAllText(svcFile, "namespace FilterApp.Services; public class MyService { }");
            string svcUri = new Uri(svcFile).AbsoluteUri;

            Assert.True(svc.OnWatchedFileChanged(svcUri));
            Assert.False(svc.OnWatchedFileChanged(svcUri)); // Identical text -> deduplicated

            File.WriteAllText(svcFile, "namespace FilterApp.Services; public class MyService { public int Id => 1; }");
            Assert.True(svc.OnWatchedFileChanged(svcUri));

            File.Delete(svcFile);
            Assert.True(svc.OnWatchedFileChanged(svcUri));
            Assert.False(svc.OnWatchedFileChanged(svcUri)); // Already removed
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SemanticTokens_CoversMarkupTagsCommentsCSharpLiteralsAndNestedCssMedia()
    {
        var service = new AwAuiLanguageService();
        string source = """
            @using System
            @* markup comment *@
            <div class="hover:bg-blue-500 p-4">
              <text>Hello</text>
              <Button @onclick="OnClick">Click</Button>
            </div>
            @code {
              // csharp comment
              readonly int _count = 42;
              string Label() => $"Count: {_count}";
              void OnClick() { }
            }
            <style>
              /* css comment */
              @media (prefers-color-scheme: dark) {
                .card::before {
                  background-color: #111827;
                  padding: 12px;
                }
              }
            </style>
            """;
        const string uri = "file:///RichTokens.awaui";
        service.OpenDocument(uri, source);
        int[] data = service.GetSemanticTokens(uri);
        Assert.True(data.Length >= 25 * 5, $"Expected rich tokens, got {data.Length / 5}.");

        // Decode LSP delta-encoded semantic tokens into (line, col, len, type, slice).
        string[] lines = source.Replace("\r\n", "\n").Split('\n');
        var decoded = new List<(int Line, int Col, int Len, int Type, string Text)>();
        int line = 0, col = 0;
        for (int i = 0; i + 4 < data.Length; i += 5)
        {
            int dLine = data[i];
            int dCol = data[i + 1];
            int len = data[i + 2];
            int type = data[i + 3];
            line += dLine;
            col = dLine == 0 ? col + dCol : dCol;
            string slice = line < lines.Length && col + len <= lines[line].Length
                ? lines[line].Substring(col, len)
                : "";
            decoded.Add((line, col, len, type, slice));
        }

        // Markup tags (16), Tailwind variant decorator (13), comments (15), numbers (14), strings (12), keywords (11)
        Assert.Contains(decoded, t => t.Type == 16 && t.Text == "div");
        Assert.Contains(decoded, t => t.Type == 16 && t.Text == "text");
        Assert.Contains(decoded, t => t.Type == 13 && t.Text == "hover:");
        Assert.Contains(decoded, t => t.Type == 15 && t.Text.Contains("markup comment"));
        Assert.Contains(decoded, t => t.Type == 15 && t.Text.Contains("csharp comment"));
        Assert.Contains(decoded, t => t.Type == 14 && t.Text == "42");
        Assert.Contains(decoded, t => t.Type == 11 && t.Text == "readonly");

        // Nested CSS inside @media: `.card` as class (2), `::before` as decorator (13), `background-color` as property (7), `#111827` as number (14).
        Assert.Contains(decoded, t => t.Type == 15 && t.Text.Contains("css comment"));
        Assert.Contains(decoded, t => t.Type == 11 && t.Text == "@media");
        Assert.Contains(decoded, t => t.Type == 2 && t.Text == ".card");
        Assert.Contains(decoded, t => t.Type == 13 && t.Text == "::before");
        Assert.Contains(decoded, t => t.Type == 7 && t.Text == "background-color");
        Assert.Contains(decoded, t => t.Type == 14 && t.Text == "#111827");
        Assert.Contains(decoded, t => t.Type == 14 && t.Text == "12px");
    }

    [Fact]
    public async Task AwAuiFormatDocumentRpc_FormatsUnsavedBuffersRespectsIndentAndRejectsSyntaxErrors()
    {
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();

        using var serverTransport = new JsonRpcTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream());
        using var clientTransport = new JsonRpcTransport(serverToClient.Reader.AsStream(), clientToServer.Writer.AsStream());

        var server = new LanguageServer(serverTransport);
        Task<int> serverTask = server.RunAsync();

        static async Task SendAsync(JsonRpcTransport transport, string json)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            await transport.WriteMessageAsync(w => doc.RootElement.WriteTo(w));
        }

        await SendAsync(clientTransport, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
        using (JsonDocument? initResp = await clientTransport.ReadMessageAsync())
        {
            Assert.NotNull(initResp);
            Assert.True(initResp!.RootElement.GetProperty("result").GetProperty("capabilities").GetProperty("documentFormattingProvider").GetBoolean());
        }

        // 1. Format unsaved document directly without didOpen (Rider AsyncDocumentFormattingService path)
        await SendAsync(clientTransport, """{"jsonrpc":"2.0","id":2,"method":"awaui/formatDocument","params":{"uri":"file:///RiderFormat.awaui","text":"<div class=\"card\"><text>Hi</text></div>","tabSize":2,"insertSpaces":true}}""");
        using (JsonDocument? fmtResp = await clientTransport.ReadMessageAsync())
        {
            Assert.NotNull(fmtResp);
            JsonElement res = fmtResp!.RootElement.GetProperty("result");
            Assert.True(res.GetProperty("ok").GetBoolean());
            Assert.True(res.GetProperty("changed").GetBoolean());
            Assert.Equal("<div class=\"card\">\n  <text>Hi</text>\n</div>\n", res.GetProperty("formatted").GetString());
        }

        // 2. Tabs + CRLF preservation + already-formatted idempotency
        await SendAsync(clientTransport, """{"jsonrpc":"2.0","id":3,"method":"awaui/formatDocument","params":{"uri":"file:///RiderTabs.awaui","text":"<div>\r\n\t<text>Hi</text>\r\n</div>\r\n","tabSize":4,"insertSpaces":false}}""");
        using (JsonDocument? tabResp = await clientTransport.ReadMessageAsync())
        {
            Assert.NotNull(tabResp);
            JsonElement res = tabResp!.RootElement.GetProperty("result");
            Assert.True(res.GetProperty("ok").GetBoolean());
            Assert.False(res.GetProperty("changed").GetBoolean());
        }

        // 3. Syntax error returns ok=false without corrupting source text
        const string broken = "<div><text>Unclosed";
        await SendAsync(clientTransport, JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 4,
            method = "awaui/formatDocument",
            @params = new { uri = "file:///Broken.awaui", text = broken, tabSize = 4, insertSpaces = true },
        }));
        using (JsonDocument? errResp = await clientTransport.ReadMessageAsync())
        {
            Assert.NotNull(errResp);
            JsonElement res = errResp!.RootElement.GetProperty("result");
            Assert.False(res.GetProperty("ok").GetBoolean());
            Assert.False(res.GetProperty("changed").GetBoolean());
            Assert.Equal(broken, res.GetProperty("formatted").GetString());
            Assert.False(string.IsNullOrWhiteSpace(res.GetProperty("error").GetString()));
        }

        await SendAsync(clientTransport, """{"jsonrpc":"2.0","id":5,"method":"shutdown","params":null}""");
        using (JsonDocument? _ = await clientTransport.ReadMessageAsync()) { }
        await SendAsync(clientTransport, """{"jsonrpc":"2.0","method":"exit","params":null}""");
        await clientToServer.Writer.CompleteAsync();

        Assert.Equal(0, await serverTask);
    }

    [Fact]
    public void RiderPluginManifest_RegistersNativeAwAuiFormattingService()
    {
        string? repoRoot = FindRepoRoot();
        if (repoRoot is null) return;

        string pluginXmlPath = Path.Combine(repoRoot, "tooling", "rider-awaui", "src", "main", "resources", "META-INF", "plugin.xml");
        string formattingKtPath = Path.Combine(repoRoot, "tooling", "rider-awaui", "src", "main", "kotlin", "com", "awaui", "rider", "lang", "AwAuiFormattingService.kt");

        Assert.True(File.Exists(pluginXmlPath));
        Assert.True(File.Exists(formattingKtPath));

        string pluginXml = File.ReadAllText(pluginXmlPath);
        Assert.Contains("com.awaui.rider.lang.AwAuiFormattingService", pluginXml, StringComparison.Ordinal);
        Assert.Contains("<formattingService", pluginXml, StringComparison.Ordinal);
        Assert.Contains("id=\"AwAUI.Formatting\"", pluginXml, StringComparison.Ordinal);

        string kt = File.ReadAllText(formattingKtPath);
        Assert.Contains("AsyncDocumentFormattingService", kt, StringComparison.Ordinal);
        Assert.Contains("awaui/formatDocument", kt, StringComparison.Ordinal);
        Assert.Contains("getIndentOptionsByFile", kt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToggleView_PreservesContextAcrossMarkupGeneratedCodeAndCodeBehind_AndHandlesLineDirectiveFallback()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-nav-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string csprojPath = Path.Combine(tempDir, "NavDemo.csproj");
            string awauiPath = Path.Combine(tempDir, "Counter.awaui");
            string codeBehindPath = Path.Combine(tempDir, "Counter.awaui.cs");

            File.WriteAllText(csprojPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <RootNamespace>NavDemo</RootNamespace>
                  </PropertyGroup>
                </Project>
                """);

            string awauiText = string.Join("\n", new[]
            {
                "<div class=\"card @GetCardClass()\" title=\"Clicks: @(_clicks)\">",
                "    @if (IsPositive)",
                "    {",
                "        <text>Value: @(_clicks)</text>",
                "    }",
                "    @foreach (var item in Items)",
                "    {",
                "        <text @key=\"item\">@item</text>",
                "    }",
                "    <Button @onclick=\"Increment\">Add</Button>",
                "    <text>@LocalNote</text>",
                "</div>",
                "@code {",
                "    private string LocalNote => \"ok\";",
                "}",
                "<style>",
                "    .card { padding: 8px; }",
                "</style>",
                "",
            });

            string codeBehindText = string.Join("\n", new[]
            {
                "using System.Collections.Generic;",
                "namespace NavDemo;",
                "public partial class Counter",
                "{",
                "    private int _clicks = 1;",
                "    private bool IsPositive => _clicks > 0;",
                "    private readonly List<string> Items = new();",
                "    private string GetCardClass() => \"active\";",
                "    private void Increment() => _clicks++;",
                "}",
                "",
            });

            File.WriteAllText(awauiPath, awauiText);
            File.WriteAllText(codeBehindPath, codeBehindText);

            var service = new AwAuiLanguageService();
            service.SetWorkspaceRoot(tempDir);
            string awauiUri = new Uri(awauiPath).AbsoluteUri;
            string codeBehindUri = new Uri(codeBehindPath).AbsoluteUri;
            service.OpenDocument(awauiUri, awauiText);

            // 1. Cross-partial-class Go-to-Definition from markup constructs to Counter.awaui.cs
            AssertDefinitionPointsTo(service, awauiUri, awauiText, "GetCardClass", codeBehindUri, expectedLine: 7);
            AssertDefinitionPointsTo(service, awauiUri, awauiText, "_clicks", codeBehindUri, expectedLine: 4);
            AssertDefinitionPointsTo(service, awauiUri, awauiText, "IsPositive", codeBehindUri, expectedLine: 5);
            AssertDefinitionPointsTo(service, awauiUri, awauiText, "Items", codeBehindUri, expectedLine: 6);
            AssertDefinitionPointsTo(service, awauiUri, awauiText, "Increment", codeBehindUri, expectedLine: 8);
            // Same-file @code declaration navigation
            AssertDefinitionPointsTo(service, awauiUri, awauiText, "LocalNote", awauiUri, expectedLine: 13);

            // 2. F7 toggle (.awaui -> generated .awaui.g.cs) via JSON-RPC preserves context even from leading whitespace
            var clientToServer = new Pipe();
            var serverToClient = new Pipe();
            using var serverTransport = new JsonRpcTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream());
            using var clientTransport = new JsonRpcTransport(serverToClient.Reader.AsStream(), clientToServer.Writer.AsStream());
            var server = new LanguageServer(serverTransport, service);
            Task<int> serverTask = server.RunAsync();

            static async Task SendAsync(JsonRpcTransport transport, object payload)
            {
                string json = JsonSerializer.Serialize(payload);
                using JsonDocument d = JsonDocument.Parse(json);
                await transport.WriteMessageAsync(w => d.RootElement.WriteTo(w));
            }

            await SendAsync(clientTransport, new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { rootUri = new Uri(tempDir).AbsoluteUri } });
            using (JsonDocument? _ = await clientTransport.ReadMessageAsync()) { }

            // Caret at column 0 of line 9 (`    <button @onclick="Increment">Add</button>`)
            await SendAsync(clientTransport, new
            {
                jsonrpc = "2.0",
                id = 2,
                method = "awaui/navigate/toggleView",
                @params = new { uri = awauiUri, position = new { line = 9, character = 0 }, target = "auto" },
            });
            string generatedUri;
            int generatedLine;
            int generatedCol;
            using (JsonDocument? resp = await clientTransport.ReadMessageAsync())
            {
                Assert.NotNull(resp);
                JsonElement res = resp!.RootElement.GetProperty("result");
                Assert.True(res.GetProperty("found").GetBoolean());
                Assert.Equal("generated", res.GetProperty("kind").GetString());
                Assert.True(res.GetProperty("isGenerated").GetBoolean());
                generatedUri = res.GetProperty("uri").GetString()!;
                generatedLine = res.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32();
                generatedCol = res.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32();

                string genPath = new Uri(generatedUri).LocalPath;
                Assert.True(File.Exists(genPath), $"Expected generated file on disk: {genPath}");
                string[] genLines = File.ReadAllLines(genPath);
                Assert.True(generatedLine > 0 && generatedLine < genLines.Length, $"Expected context-preserving line > 0, got {generatedLine}");
                Assert.Contains("Button", genLines[generatedLine], StringComparison.OrdinalIgnoreCase);
            }

            // 3. F7 toggle BACK (generated .awaui.g.cs -> .awaui) lands right back on line 9!
            await SendAsync(clientTransport, new
            {
                jsonrpc = "2.0",
                id = 3,
                method = "awaui/navigate/toggleView",
                @params = new { uri = generatedUri, position = new { line = generatedLine, character = generatedCol }, target = "auto" },
            });
            using (JsonDocument? backResp = await clientTransport.ReadMessageAsync())
            {
                Assert.NotNull(backResp);
                JsonElement res = backResp!.RootElement.GetProperty("result");
                Assert.True(res.GetProperty("found").GetBoolean());
                Assert.Equal("markup", res.GetProperty("kind").GetString());
                Assert.Equal(awauiUri, res.GetProperty("uri").GetString(), StringComparer.OrdinalIgnoreCase);
                Assert.Equal(9, res.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
            }

            // 4. F7 from <style> block jumps to ScopedStyleSheet in generated C#
            AwAuiNavigationResult styleToggle = service.ToggleView(awauiUri, new LspPosition(16, 6), target: "generated");
            Assert.True(styleToggle.Found);
            Assert.NotNull(styleToggle.Range);
            string[] genAllLines = File.ReadAllLines(new Uri(styleToggle.Uri!).LocalPath);
            Assert.Contains("StyleSheet", genAllLines[styleToggle.Range!.Value.Start.Line], StringComparison.Ordinal);

            // 5. Code-behind toggle (.awaui with caret on `Increment` -> exact declaration in Counter.awaui.cs)
            int incCol = awauiText.Split('\n')[9].IndexOf("Increment", StringComparison.Ordinal);
            AwAuiNavigationResult toCodeBehind = service.ToggleView(awauiUri, new LspPosition(9, incCol + 2), target: "codeBehind");
            Assert.True(toCodeBehind.Found);
            Assert.Equal("codeBehind", toCodeBehind.Kind);
            Assert.Equal(codeBehindUri, toCodeBehind.Uri, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(8, toCodeBehind.Range!.Value.Start.Line);

            // 6. Reverse code-behind toggle (Counter.awaui.cs with caret on `Increment` -> line 9 in Counter.awaui)
            int cbIncCol = codeBehindText.Split('\n')[8].IndexOf("Increment", StringComparison.Ordinal);
            AwAuiNavigationResult fromCodeBehind = service.ToggleView(codeBehindUri, new LspPosition(8, cbIncCol + 2), target: "auto");
            Assert.True(fromCodeBehind.Found);
            Assert.Equal("markup", fromCodeBehind.Kind);
            Assert.Equal(awauiUri, fromCodeBehind.Uri, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(9, fromCodeBehind.Range!.Value.Start.Line);

            // 7. Post-restart / compiler-emitted obj/.../*.g.cs fallback via #line directive
            var freshService = new AwAuiLanguageService();
            freshService.SetWorkspaceRoot(tempDir);
            AwAuiNavigationResult coldReverse = freshService.ToggleView(generatedUri, new LspPosition(generatedLine, generatedCol), target: "auto");
            Assert.True(coldReverse.Found);
            Assert.Equal(awauiUri, coldReverse.Uri, StringComparer.OrdinalIgnoreCase);

            await SendAsync(clientTransport, new { jsonrpc = "2.0", id = 4, method = "shutdown", @params = (object?)null });
            using (JsonDocument? _ = await clientTransport.ReadMessageAsync()) { }
            await SendAsync(clientTransport, new { jsonrpc = "2.0", method = "exit", @params = (object?)null });
            await clientToServer.Writer.CompleteAsync();
            Assert.Equal(0, await serverTask);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void TryLocateElementInMarkup_ResolvesExactLineAndColumnForInspectToSource()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-inspect-loc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string path = Path.Combine(tempDir, "Panel.awaui");
            string content = string.Join("\n", new[]
            {
                "<div class=\"panel\">",
                "    <button class=\"btn\">First</button>",
                "    <button id=\"save-btn\" class=\"btn primary\">Save</button>",
                "    <button class=\"btn\">Third</button>",
                "</div>",
            });
            File.WriteAllText(path, content);

            var service = new AwAuiLanguageService();

            // By id
            LspPosition? byId = service.TryLocateElementInMarkup(path, tag: "button", id: "save-btn", classes: "btn primary", textPreview: "Save");
            Assert.NotNull(byId);
            Assert.Equal(2, byId!.Value.Line);

            // Duplicate tag disambiguated by occurrence index & text
            LspPosition? third = service.TryLocateElementInMarkup(path, tag: "button", id: null, classes: "btn", textPreview: "Third", tagOccurrenceIndex: 2);
            Assert.NotNull(third);
            Assert.Equal(3, third!.Value.Line);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void IdePluginManifests_WireNavigationCommandsAndF7Keybindings()
    {
        string? repoRoot = FindRepoRoot();
        if (repoRoot is null) return;

        // Rider plugin.xml + AwAuiNavigationActions.kt
        string riderXml = File.ReadAllText(Path.Combine(repoRoot, "tooling", "rider-awaui", "src", "main", "resources", "META-INF", "plugin.xml"));
        Assert.Contains("id=\"AwAUI.ToggleCodeView\"", riderXml, StringComparison.Ordinal);
        Assert.Contains("first-keystroke=\"F7\"", riderXml, StringComparison.Ordinal);
        Assert.Contains("id=\"AwAUI.OpenGeneratedCode\"", riderXml, StringComparison.Ordinal);
        Assert.Contains("id=\"AwAUI.OpenCodeBehind\"", riderXml, StringComparison.Ordinal);

        string riderNavKt = File.ReadAllText(Path.Combine(repoRoot, "tooling", "rider-awaui", "src", "main", "kotlin", "com", "awaui", "rider", "lang", "AwAuiNavigationActions.kt"));
        Assert.Contains("awaui/navigate/toggleView", riderNavKt, StringComparison.Ordinal);
        Assert.Contains("isPaused", riderNavKt, StringComparison.Ordinal);

        // Visual Studio AwAuiPackage.vsct + AwAuiPackage.cs
        string vsct = File.ReadAllText(Path.Combine(repoRoot, "tooling", "vs-awaui", "AwAuiPackage.vsct"));
        Assert.Contains("ToggleCodeViewCommandId", vsct, StringComparison.Ordinal);
        Assert.Contains("key1=\"VK_F7\"", vsct, StringComparison.Ordinal);
        Assert.Contains("OpenGeneratedCodeCommandId", vsct, StringComparison.Ordinal);
        Assert.Contains("OpenCodeBehindCommandId", vsct, StringComparison.Ordinal);

        string vsPkg = File.ReadAllText(Path.Combine(repoRoot, "tooling", "vs-awaui", "AwAuiPackage.cs"));
        Assert.Contains("ToggleCodeViewAsync", vsPkg, StringComparison.Ordinal);
        Assert.Contains("NavigateToFilePositionAsync", vsPkg, StringComparison.Ordinal);
    }

    static void AssertDefinitionPointsTo(
        AwAuiLanguageService service,
        string awauiUri,
        string awauiText,
        string symbolName,
        string expectedTargetUri,
        int expectedLine)
    {
        int idx = awauiText.IndexOf(symbolName, StringComparison.Ordinal);
        Assert.True(idx >= 0, $"Symbol '{symbolName}' not found in test fixture.");
        var src = new AwAUI.Markup.Compiler.SourceText(awauiText);
        LspPosition pos = AwAUI.LanguageServer.Workspace.SourceMapper.OffsetToPosition(src, idx + 1);
        IReadOnlyList<LspLocation> defs = service.GetDefinitions(awauiUri, pos);
        Assert.NotEmpty(defs);
        Assert.Contains(defs, d =>
            string.Equals(d.Uri, expectedTargetUri, StringComparison.OrdinalIgnoreCase)
            && d.Range.Start.Line == expectedLine);
    }

    [Fact]
    public void LinkedMarkup_MsBuildProjectionPreservesSourceRootAndAncestorImports()
    {
        var repo = FindRepoRoot();
        Assert.NotNull(repo);
        var targets = Path.Combine(repo!, "src", "Markup", "AwAUI.Markup.Generator", "buildTransitive", "AwAUI.Markup.targets");
        string dir = Path.Combine(Path.GetTempPath(), "awaui-linked-lsp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var host = Directory.CreateDirectory(Path.Combine(dir, "Host")).FullName;
            var screens = Directory.CreateDirectory(Path.Combine(dir, "Shared", "Screens")).FullName;
            var path = Path.Combine(screens, "Page.awaui");
            File.WriteAllText(path, "<div />");
            File.WriteAllText(Path.Combine(dir, "Shared", "_Imports.awaui"), "@using Shared.Models");
            string project = Path.Combine(host, "Host.csproj");
            File.WriteAllText(project, $"""
                <Project>
                  <ItemGroup>
                    <AwAUIMarkupSourceDir Include="../Shared" RootNamespace="Demo.Views" />
                  </ItemGroup>
                  <Import Project="{targets}" />
                  <Target Name="ResolveReferences" />
                </Project>
                """);
            var service = new AwAuiLanguageService();
            service.SetWorkspaceRoot(dir);
            var context = service.Workspace.ReloadProject(project);
            Assert.NotNull(context);
            Assert.Same(context, service.Workspace.GetOrLoadProjectForFile(path));
            Assert.Equal("Demo.Views.Screens", context.InferNamespace(path));
            Assert.Contains("Shared.Models", context.GetImportsForFile(path));
        }
        finally { Directory.Delete(dir, recursive: true); }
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
