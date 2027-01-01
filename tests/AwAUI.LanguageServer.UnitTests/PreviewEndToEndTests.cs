using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AwAUI.LanguageServer.HotReload;
using AwAUI.PreviewWorker;
using AwAUI.UI;
using Xunit;

namespace AwAUI.LanguageServer.UnitTests;

[ComponentSource("Samples/InteractiveCard.awaui")]
[AwAuiPreview("Light Compact", Width = 320, Height = 180, Dark = false)]
[AwAuiPreview("Dark Wide", Width = 480, Height = 240, Dark = true)]
public sealed class PreviewTestCard : Component
{
    private readonly State<int> _clicks = new(0);
    public string Heading { get; set; } = "Preview Card";

    [AwAuiPreview("Custom Factory", Width = 360, Height = 200)]
    public static Node CustomFactory() => new PreviewTestCard { Heading = "From Factory" };

    protected override Node Build() => new Div
    {
        Class = "card-root",
        Style = "width: 100%; height: 100%; padding: 16px; background-color: #2563eb; cursor: pointer;",
        OnClick = _ => _clicks.Value++,
        Children = new NodeList
        {
            new global::AwAUI.UI.Text { Content = $"{Heading}: {_clicks.Value}" },
        },
    };
}

public sealed class PreviewPrivateList : Component
{
    sealed record TipItem(string Text);
    readonly IReadOnlyList<TipItem> _tips = [new("Original")];
    int Count { get; set; }
    protected override Node Build() => new Div { Class = _tips[Count].Text };
}

public class PreviewEndToEndTests
{
    [Fact]
    public void PreviewSession_DiscoversVariants_RendersPng_HandlesPointerClick_InspectsAndEditsProps()
    {
        using var session = new PreviewSession(320, 180, scale: 1.0, useTestTextEngine: true);

        // 1. Discover multi-variant [AwAuiPreview] attributes (factory method + class attributes)
        IReadOnlyList<PreviewVariantDescriptor> variants = session.MountComponentType(typeof(PreviewTestCard));
        Assert.Equal(3, variants.Count);
        Assert.Contains(variants, v => v.Name == "Custom Factory");
        Assert.Contains(variants, v => v.Name == "Light Compact");
        Assert.Contains(variants, v => v.Name == "Dark Wide" && v.Dark);

        // 2. Render frame -> valid PNG bytes with exact dimensions
        PreviewFrameOutput frame1 = session.RenderFrame();
        Assert.Equal(360, frame1.Width);
        Assert.Equal(200, frame1.Height);
        Assert.True(frame1.PngBytes.Length > 64);
        // PNG magic header: 89 50 4E 47
        Assert.Equal(0x89, frame1.PngBytes[0]);
        Assert.Equal(0x50, frame1.PngBytes[1]);
        Assert.Equal(0x4E, frame1.PngBytes[2]);
        Assert.Equal(0x47, frame1.PngBytes[3]);

        // 3. Pointer hover updates CSS cursor to "pointer"
        PreviewFrameOutput hoverFrame = session.HandlePointer("move", 40, 40, -1, 0);
        Assert.Equal("pointer", hoverFrame.Cursor);

        // 4. InspectAt(40, 40) returns hit-tested element + owning component + [ComponentSource] path!
        PreviewInspectResult inspect = session.InspectAt(40, 40);
        Assert.True(inspect.Found);
        Assert.Equal("PreviewTestCard", inspect.ComponentName);
        Assert.Equal("Samples/InteractiveCard.awaui", inspect.SourcePath);

        // 5. Live Prop discovery & live edit
        var props = session.GetProps();
        Assert.Contains(props, p => p.Name == "Heading" && p.CurrentValue == "From Factory");
        PreviewFrameOutput updatedFrame = session.SetProp("Heading", "Live Tweaked");
        Assert.True(updatedFrame.PngBytes.Length > 64);

        // 6. Environment toggle (Dark mode + resize + RTL)
        PreviewFrameOutput darkFrame = session.ApplyEnvironment(400, 220, 1.0, dark: true, highContrast: false, reducedMotion: true, fontScale: 1.25, rtl: true);
        Assert.Equal(400, darkFrame.Width);
        Assert.Equal(220, darkFrame.Height);

        // 7. DesignMode is enabled + Box model padding + Code-to-Design highlight + Visual Tree
        Assert.True(DesignMode.IsInDesignMode);
        Assert.True(inspect.PaddingTop >= 15.5);
        PreviewInspectResult highlighted = session.HighlightElement("div", id: null, className: "card-root");
        Assert.True(highlighted.Found);
        Assert.Equal("div", highlighted.Tag);
        PreviewVisualNode? tree = session.GetVisualTree();
        Assert.NotNull(tree);
        Assert.NotEmpty(tree!.Children);
    }

    [Fact]
    public void StandalonePreview_can_remount_edited_private_record_and_state_counter()
    {
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && File.Exists(a.Location))
            .Select(a => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(a.Location)).ToList();
        var (compiled, remount) = HotPatchCompiler.CompilePreviewEdit("""
            @namespace AwAUI.LanguageServer.UnitTests
            <div id="edited">
                @foreach (var tip in _tips) {
                    <text>@tip.Text</text>
                }
            </div>
            @code {
                sealed record TipItem(string Text);
                readonly IReadOnlyList<TipItem> _tips = [new("Edited")];
                [State] int _count;
                void Increment() => Count++;
            }
            """, Path.Combine(Path.GetTempPath(), "PreviewPrivateList.awaui"), project: null, extraReferences: refs);
        Assert.True(remount, compiled.Error + compiled.GeneratedPatchSource);
        Assert.True(compiled.Ok, compiled.Error + compiled.GeneratedPatchSource);
        using var session = new PreviewSession(320, 160, useTestTextEngine: true);
        session.LoadStandaloneBytesAndMount(compiled.DllBytes!, compiled.PdbBytes, compiled.TargetTypeName!);
        Assert.Null(session.RenderFrame().Error);
        Assert.True(session.HighlightElement("div", id: "edited", className: null).Found);
    }

    [Fact]
    public void StandalonePreview_CompilesUnbuiltFile_AndSupportsDisableProjectCodeSafeMode()
    {
        // Component whose @code constructor deliberately throws unless safe-mode strips @code
        string crashingAwaui = """
            <div id="safe-root" style="padding: 12px; background-color: #16a34a;">
                <text>Standalone Safe Preview</text>
            </div>
            @code {
                public CrashingSample() { throw new InvalidOperationException("DB unavailable in designer"); }
            }
            """;

        string fakePath = Path.Combine(Path.GetTempPath(), "CrashingSample.awaui");
        HotPatchCompileResult compiled = HotPatchCompiler.CompileStandalonePreview(
            crashingAwaui, fakePath, project: null, disableProjectCode: true);

        Assert.True(compiled.Ok, $"Standalone compile failed: {compiled.Error}\n{compiled.GeneratedPatchSource}");
        Assert.NotNull(compiled.DllBytes);

        using var session = new PreviewSession(320, 160, useTestTextEngine: true);
        session.LoadStandaloneBytesAndMount(compiled.DllBytes!, compiled.PdbBytes, compiled.TargetTypeName!);
        PreviewFrameOutput frame = session.RenderFrame();
        Assert.Null(frame.Error);
        Assert.True(frame.PngBytes.Length > 64);

        PreviewInspectResult found = session.HighlightElement("div", id: "safe-root", className: null);
        Assert.True(found.Found);
        Assert.Equal("safe-root", found.Id);
    }

    [Fact]
    public void PreviewWorker_SupportsMultiTabSessionIsolationAndCleanClose()
    {
        var sessions = new Dictionary<string, PreviewSession>(StringComparer.Ordinal);
        try
        {
            HotPatchCompileResult c1 = HotPatchCompiler.CompileStandalonePreview(
                "<div id=\"tab-one\" style=\"padding: 8px;\"><text>Tab One</text></div>",
                Path.Combine(Path.GetTempPath(), "TabOne.awaui"),
                project: null);
            HotPatchCompileResult c2 = HotPatchCompiler.CompileStandalonePreview(
                "<div id=\"tab-two\" style=\"padding: 8px;\"><text>Tab Two</text></div>",
                Path.Combine(Path.GetTempPath(), "TabTwo.awaui"),
                project: null);
            Assert.True(c1.Ok && c2.Ok);

            string r1 = AwAUI.PreviewWorker.Program.HandleCommand(sessions, JsonSerializer.Serialize(new
            {
                id = "1",
                sessionId = "tab-1",
                cmd = "mountBytes",
                dllBase64 = Convert.ToBase64String(c1.DllBytes!),
                componentType = c1.TargetTypeName,
            }));
            string r2 = AwAUI.PreviewWorker.Program.HandleCommand(sessions, JsonSerializer.Serialize(new
            {
                id = "2",
                sessionId = "tab-2",
                cmd = "mountBytes",
                dllBase64 = Convert.ToBase64String(c2.DllBytes!),
                componentType = c2.TargetTypeName,
            }));

            Assert.Equal(2, sessions.Count);
            Assert.Contains("\"type\":\"frame\"", r1);
            Assert.Contains("\"type\":\"frame\"", r2);

            string h1 = AwAUI.PreviewWorker.Program.HandleCommand(sessions, JsonSerializer.Serialize(new
            {
                id = "3",
                sessionId = "tab-1",
                cmd = "highlight",
                elementId = "tab-one",
            }));
            string h2 = AwAUI.PreviewWorker.Program.HandleCommand(sessions, JsonSerializer.Serialize(new
            {
                id = "4",
                sessionId = "tab-2",
                cmd = "highlight",
                elementId = "tab-two",
            }));
            Assert.Contains("\"Found\":true", h1);
            Assert.Contains("\"Found\":true", h2);

            string closed = AwAUI.PreviewWorker.Program.HandleCommand(sessions, JsonSerializer.Serialize(new
            {
                id = "5",
                sessionId = "tab-1",
                cmd = "closeSession",
            }));
            Assert.Contains("\"activeSessions\":1", closed);
            Assert.Single(sessions);
        }
        finally
        {
            foreach (var s in sessions.Values) s.Dispose();
        }
    }

    [Fact]
    public void PreviewSession_IgnoresCompileTimeReferenceAssembliesInReferencePaths()
    {
        // Regression test for issue #16: passing MSBuild ReferencePath entries containing
        // [ReferenceAssembly] DLLs (e.g. Microsoft.NETCore.App.Ref/.../System.Runtime.dll)
        // must never cause BadImageFormatException (0x80131058) during preview loading.
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-refasm-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // Synthesize a real [assembly: ReferenceAssembly] DLL named System.Runtime.dll in a non-/ref/ folder
            // so BOTH the path heuristic AND the PE metadata ReferenceAssemblyAttribute check are exercised!
            string fakeRefDll = Path.Combine(tempDir, "System.Runtime.dll");
            var syntaxTree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(
                "[assembly: System.Runtime.CompilerServices.ReferenceAssembly]");
            var coreRef = Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
            var runtimeRef = Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(
                typeof(System.Runtime.CompilerServices.ReferenceAssemblyAttribute).Assembly.Location);
            var comp = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
                "System.Runtime",
                new[] { syntaxTree },
                new[] { coreRef, runtimeRef },
                new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
            using (FileStream fs = File.Create(fakeRefDll))
            {
                var emitRes = comp.Emit(fs);
                Assert.True(emitRes.Success, string.Join("\n", emitRes.Diagnostics));
            }

            // Also include any real SDK Microsoft.NETCore.App.Ref System.Runtime.dll if present on the machine
            var refPaths = new List<string> { fakeRefDll };
            string? dotnetRoot = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(typeof(object).Assembly.Location)));
            if (!string.IsNullOrEmpty(dotnetRoot))
            {
                string packsDir = Path.Combine(dotnetRoot!, "packs", "Microsoft.NETCore.App.Ref");
                if (Directory.Exists(packsDir))
                {
                    string? sdkRef = Directory.EnumerateFiles(packsDir, "System.Runtime.dll", SearchOption.AllDirectories).FirstOrDefault();
                    if (!string.IsNullOrEmpty(sdkRef))
                        refPaths.Add(sdkRef!);
                }
            }

            // 1. Built-assembly path (LoadAssemblyAndMount)
            using var session1 = new PreviewSession(320, 180, useTestTextEngine: true);
            IReadOnlyList<PreviewVariantDescriptor> variants = session1.LoadAssemblyAndMount(
                typeof(PreviewTestCard).Assembly.Location,
                typeof(PreviewTestCard).FullName!,
                referencePaths: refPaths);
            Assert.NotEmpty(variants);
            PreviewFrameOutput frame1 = session1.RenderFrame();
            Assert.Null(frame1.Error);
            Assert.True(frame1.PngBytes.Length > 64);

            // 2. Standalone in-memory assembly path (LoadStandaloneBytesAndMount)
            HotPatchCompileResult standalone = HotPatchCompiler.CompileStandalonePreview(
                "<div id=\"ref-safe\" style=\"padding: 8px;\"><text>Ref Safe</text></div>",
                Path.Combine(tempDir, "RefSafe.awaui"),
                project: null);
            Assert.True(standalone.Ok, standalone.Error);

            using var session2 = new PreviewSession(320, 180, useTestTextEngine: true);
            session2.LoadStandaloneBytesAndMount(
                standalone.DllBytes!,
                standalone.PdbBytes,
                standalone.TargetTypeName!,
                probeDirectory: tempDir,
                referencePaths: refPaths);
            PreviewFrameOutput frame2 = session2.RenderFrame();
            Assert.Null(frame2.Error);
            Assert.True(frame2.PngBytes.Length > 64);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ProjectContext_RuntimeReferencePaths_ExcludesRefAndRefintPaths()
    {
        var rawRefs = new[]
        {
            "/usr/local/share/dotnet/packs/Microsoft.NETCore.App.Ref/11.0.0/ref/net11.0/System.Runtime.dll",
            @"C:\Users\dev\.nuget\packages\example\1.0.0\ref\net10.0\Example.dll",
            "/workspace/app/obj/Debug/net11.0/refint/App.dll",
            "/workspace/app/bin/Debug/net11.0/AwAUI.Shadcn.dll",
            @"C:\Users\dev\.nuget\packages\awaui.shadcn\0.2.6\lib\net10.0\AwAUI.Shadcn.dll",
        };

        var ctx = new AwAUI.LanguageServer.Workspace.ProjectContext(
            projectPath: Path.Combine(Path.GetTempPath(), "Sample.csproj"),
            rootNamespace: "Sample",
            assemblyName: "Sample",
            targetFramework: "net11.0",
            targetPath: null,
            extraMarkupNamespaces: Array.Empty<string>(),
            builtInMarkupNamespaces: Array.Empty<string>(),
            referencePaths: rawRefs,
            compileFiles: Array.Empty<string>(),
            awauiFiles: Array.Empty<string>(),
            importsFiles: Array.Empty<string>(),
            tailwindStylesheets: Array.Empty<string>(),
            globalStylesheets: Array.Empty<string>());

        Assert.Equal(5, ctx.ReferencePaths.Count);
        Assert.Equal(2, ctx.RuntimeReferencePaths.Count);
        Assert.All(ctx.RuntimeReferencePaths, p => Assert.EndsWith("AwAUI.Shadcn.dll", p, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async System.Threading.Tasks.Task PreviewOrchestrator_And_HotReload_HandleNonStringUriGracefully()
    {
        // Regression for Issue #15: VS 17.12+/VS 2026 SystemTextJsonFormatter serialized Newtonsoft JValue as []
        // before AwAuiRpcService converted params to plain CLR objects; server must return a structured error
        // instead of throwing InvalidOperationException ("requires an element of type 'String', but has type 'Array'").
        var service = new AwAUI.LanguageServer.AwAuiLanguageService();
        using var orchestrator = new AwAUI.LanguageServer.Preview.PreviewOrchestrator(service);
        using var hotReload = new HotReloadCoordinator(service);

        using var badParamsDoc = JsonDocument.Parse("{\"sessionId\":[],\"uri\":[],\"disableProjectCode\":[]}");
        using var idDoc = JsonDocument.Parse("1");

        using var outPreviewOpen = new MemoryStream();
        using (var transport = new AwAUI.LanguageServer.JsonRpcTransport(Stream.Null, outPreviewOpen))
        {
            await orchestrator.HandleAsync("awaui/preview/open", hasId: true, idDoc.RootElement, badParamsDoc.RootElement, transport, default);
        }
        string openReply = System.Text.Encoding.UTF8.GetString(outPreviewOpen.ToArray());
        Assert.Contains("\"type\":\"error\"", openReply);
        Assert.DoesNotContain("Internal error", openReply);

        using var outPreviewUpdate = new MemoryStream();
        using (var transport = new AwAUI.LanguageServer.JsonRpcTransport(Stream.Null, outPreviewUpdate))
        {
            await orchestrator.HandleAsync("awaui/preview/update", hasId: true, idDoc.RootElement, badParamsDoc.RootElement, transport, default);
        }
        string updateReply = System.Text.Encoding.UTF8.GetString(outPreviewUpdate.ToArray());
        Assert.Contains("\"result\"", updateReply);

        using var outHotReload = new MemoryStream();
        using (var transport = new AwAUI.LanguageServer.JsonRpcTransport(Stream.Null, outHotReload))
        {
            await hotReload.HandleAsync("awaui/hotReload/applyFile", hasId: true, idDoc.RootElement, badParamsDoc.RootElement, transport, default);
        }
        string hrReply = System.Text.Encoding.UTF8.GetString(outHotReload.ToArray());
        Assert.Contains("\"ok\":false", hrReply);
    }

    [Fact]
    public void CSharpPreviewDiscovery_DetectsClassAndStaticFactoryAttributes()
    {
        const string componentSource = """
            using AwAUI.UI;

            namespace Demo.Components;

            [AwAuiPreview("Default", Width = 360, Height = 200)]
            public sealed class ProfileBadge : Component
            {
                protected override Node Build() => new Div { Children = [new Text("Hi")] };
            }
            """;

        Assert.True(AwAUI.LanguageServer.Preview.CSharpPreviewDiscovery.HasPreviewAttribute(componentSource));
        var compCandidate = AwAUI.LanguageServer.Preview.CSharpPreviewDiscovery.FindPreviewType(componentSource, "ProfileBadge.cs");
        Assert.NotNull(compCandidate);
        Assert.True(compCandidate!.HasPreviewAttribute);
        Assert.Equal("Demo.Components.ProfileBadge", compCandidate.FullTypeName);

        const string staticFactorySource = """
            using AwAUI.UI;

            namespace Demo
            {
                namespace Previews
                {
                    public static class BannerPreviews
                    {
                        [AwAUI.UI.AwAuiPreviewAttribute("Hero", Width = 480, Height = 180)]
                        public static Node Hero() => new Div { Children = [new Text("Hero")] };
                    }
                }
            }
            """;

        Assert.True(AwAUI.LanguageServer.Preview.CSharpPreviewDiscovery.HasPreviewAttribute(staticFactorySource));
        var factoryCandidate = AwAUI.LanguageServer.Preview.CSharpPreviewDiscovery.FindPreviewType(staticFactorySource, "BannerPreviews.cs");
        Assert.NotNull(factoryCandidate);
        Assert.True(factoryCandidate!.HasPreviewAttribute);
        Assert.Equal("Demo.Previews.BannerPreviews", factoryCandidate.FullTypeName);

        const string plainHelper = """
            namespace Demo;
            public static class MathHelper { public static int Add(int a, int b) => a + b; }
            """;
        Assert.False(AwAUI.LanguageServer.Preview.CSharpPreviewDiscovery.HasPreviewAttribute(plainHelper));
        Assert.Null(AwAUI.LanguageServer.Preview.CSharpPreviewDiscovery.FindPreviewType(plainHelper, "Other.cs"));
    }

    [Fact]
    public void StandaloneCSharpPreview_CompilesAndRendersPureCSharpComponentAndStaticFactory()
    {
        const string csharpComponent = """
            using AwAUI.UI;

            namespace PureCSharpDemo;

            [AwAuiPreview("Light Card", Width = 340, Height = 160, Dark = false)]
            [AwAuiPreview("Dark Card", Width = 420, Height = 220, Dark = true)]
            public sealed class PureCSharpCard : Component
            {
                public string Title { get; set; } = "Hello Pure C#";

                protected override Node Build() => new Div
                {
                    Id = "cs-card-root",
                    Style = "width: 100%; height: 100%; padding: 14px; background-color: #1d4ed8;",
                    Children = new NodeList
                    {
                        new Text(Title),
                    },
                };
            }
            """;

        string compPath = Path.Combine(Path.GetTempPath(), "PureCSharpCard.cs");
        HotPatchCompileResult compiledComp = HotPatchCompiler.CompileStandaloneCSharpPreview(csharpComponent, compPath, project: null);
        Assert.True(compiledComp.Ok, $"Pure C# component compile failed: {compiledComp.Error}");
        Assert.Equal("PureCSharpDemo.PureCSharpCard", compiledComp.TargetTypeName);
        Assert.NotNull(compiledComp.DllBytes);

        using (var session = new PreviewSession(320, 180, useTestTextEngine: true))
        {
            IReadOnlyList<PreviewVariantDescriptor> variants = session.LoadStandaloneBytesAndMount(
                compiledComp.DllBytes!,
                compiledComp.PdbBytes,
                compiledComp.TargetTypeName!);

            Assert.Equal(2, variants.Count);
            Assert.Contains(variants, v => v.Name == "Light Card" && !v.Dark);
            Assert.Contains(variants, v => v.Name == "Dark Card" && v.Dark);

            PreviewFrameOutput frame = session.RenderFrame();
            Assert.Null(frame.Error);
            Assert.Equal(340, frame.Width);
            Assert.Equal(160, frame.Height);
            Assert.True(frame.PngBytes.Length > 64);

            PreviewInspectResult found = session.HighlightElement("div", id: "cs-card-root", className: null);
            Assert.True(found.Found);
            Assert.Equal("cs-card-root", found.Id);
        }

        // Also test a pure C# static preview host class (does not inherit Component) with a static [AwAuiPreview] factory method.
        const string staticPreviewHost = """
            using AwAUI.UI;

            namespace PureCSharpDemo;

            public static class StaticBadgePreviews
            {
                [AwAuiPreview("Pill", Width = 280, Height = 120)]
                public static Node Pill() => new Div
                {
                    Id = "static-pill",
                    Style = "padding: 8px 16px; background-color: #059669; border-radius: 999px;",
                    Children = new NodeList { new Text("Static Factory Preview") },
                };
            }
            """;

        string hostPath = Path.Combine(Path.GetTempPath(), "StaticBadgePreviews.cs");
        HotPatchCompileResult compiledHost = HotPatchCompiler.CompileStandaloneCSharpPreview(staticPreviewHost, hostPath, project: null);
        Assert.True(compiledHost.Ok, $"Static preview host compile failed: {compiledHost.Error}");
        Assert.Equal("PureCSharpDemo.StaticBadgePreviews", compiledHost.TargetTypeName);

        using (var session = new PreviewSession(320, 180, useTestTextEngine: true))
        {
            IReadOnlyList<PreviewVariantDescriptor> variants = session.LoadStandaloneBytesAndMount(
                compiledHost.DllBytes!,
                compiledHost.PdbBytes,
                compiledHost.TargetTypeName!);

            Assert.Single(variants);
            Assert.Equal("Pill", variants[0].Name);

            PreviewFrameOutput frame = session.RenderFrame();
            Assert.Null(frame.Error);
            Assert.Equal(280, frame.Width);
            Assert.Equal(120, frame.Height);
            Assert.True(frame.PngBytes.Length > 64);

            PreviewInspectResult found = session.HighlightElement("div", id: "static-pill", className: null);
            Assert.True(found.Found);
            Assert.Equal("static-pill", found.Id);
        }
    }

    [Fact]
    public async System.Threading.Tasks.Task PreviewOrchestrator_CheckPreviewable_DetectsCSharpPreviewFiles()
    {
        var service = new AwAUI.LanguageServer.AwAuiLanguageService();
        using var orchestrator = new AwAUI.LanguageServer.Preview.PreviewOrchestrator(service);

        string csUri = new Uri(Path.Combine(Path.GetTempPath(), "PreviewCheckSample.cs")).AbsoluteUri;
        string withAttrJson = await orchestrator.CheckPreviewableAsync(
            csUri,
            "using AwAUI.UI; namespace Demo; [AwAuiPreview] public sealed class PreviewCheckSample : Component { protected override Node Build() => new Div(); }",
            default);
        using (var doc = JsonDocument.Parse(withAttrJson))
        {
            Assert.True(doc.RootElement.GetProperty("previewable").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("hasPreviewAttribute").GetBoolean());
            Assert.Equal("Demo.PreviewCheckSample", doc.RootElement.GetProperty("componentType").GetString());
        }

        string plainJson = await orchestrator.CheckPreviewableAsync(
            csUri,
            "namespace Demo; public static class Helper { }",
            default);
        using (var doc = JsonDocument.Parse(plainJson))
        {
            Assert.False(doc.RootElement.GetProperty("previewable").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("hasPreviewAttribute").GetBoolean());
        }
    }
}
