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
            File.WriteAllText(csprojPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                </Project>
                """);

            string compPath = Path.Combine(tempDir, "DemoBadge.cs");
            File.WriteAllText(compPath, """
                namespace AwAUI.UI
                {
                    public abstract class Node { }
                    public abstract class Component : Node { }
                }

                namespace DemoApp
                {
                    public enum BadgeTone { Info, Warning, Danger }

                    public sealed class DemoBadge : AwAUI.UI.Component
                    {
                        public BadgeTone Tone { get; set; }
                        public bool? Solid { get; set; }
                        public string Label { get; set; } = string.Empty;
                    }
                }
                """);

            string awauiPath = Path.Combine(tempDir, "BadgePage.awaui");
            string awauiText = """
                <div class="pa">
                    <DemoBadge Tone="" Solid="" Label="" />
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
            Assert.Contains(toneItems, i => i.Label == "Warning");
            Assert.Contains(toneItems, i => i.Label == "Danger");
            Assert.DoesNotContain(toneItems, i => i.Label == "Label");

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
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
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
