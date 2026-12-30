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

public class CrossFileStateTests
{
    static string CreateProject(string rootDir, string projectName = "StateDemoApp")
    {
        Directory.CreateDirectory(rootDir);
        string uiDll = typeof(AwAUI.UI.Component).Assembly.Location;
        string csprojPath = Path.Combine(rootDir, projectName + ".csproj");
        File.WriteAllText(csprojPath, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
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
        return csprojPath;
    }

    static LspPosition FindPosition(string text, string needle, int offsetWithinNeedle = 0)
    {
        string normalized = text.Replace("\r\n", "\n");
        string[] lines = normalized.Split('\n');
        for (int line = 0; line < lines.Length; line++)
        {
            int col = lines[line].IndexOf(needle, StringComparison.Ordinal);
            if (col >= 0)
                return new LspPosition(line, col + offsetWithinNeedle);
        }
        throw new InvalidOperationException($"Needle '{needle}' not found in test text.");
    }

    [Fact]
    public void InternalComponent_ProjectsHelperAndComponentRef_AndNavigatesStateBothWays()
    {
        string dir = Path.Combine(Path.GetTempPath(), "awaui-ide-cross-" + Guid.NewGuid().ToString("N"));
        try
        {
            CreateProject(dir);
            var path = Path.Combine(dir, "Page.awaui");
            const string code = """
                using AwAUI.UI;
                namespace StateDemoApp;
                internal abstract class PageBase : Component { }
                internal partial class Page : PageBase
                {
                    [State] private int _count;
                    private readonly Ref<Child> _child = new();
                    private Node Wrap(params Node[] children) => new Div();
                }
                internal class Child : Component
                {
                    public Ref<Element>? Ref { get; set; }
                    protected override Node Build() => new Div();
                }
                """;
            const string text = """
                <Wrap>
                    <Child @ref="_child" />
                    <text>@Count</text>
                </Wrap>
                """;
            File.WriteAllText(path, text);
            File.WriteAllText(path + ".cs", code);
            var svc = new AwAuiLanguageService();
            svc.SetWorkspaceRoot(dir);
            var uri = new Uri(path).AbsoluteUri;
            Assert.Empty(svc.OpenDocument(uri, text));
            var field = FindPosition(code, "_count", 2);
            var use = FindPosition(text, "@Count", 2);
            var toSource = svc.ToggleView(uri, use, target: "codeBehind");
            Assert.Equal(field.Line, toSource.Range!.Value.Start.Line);
            var toView = svc.ToggleView(new Uri(path + ".cs").AbsoluteUri, field, target: "auto");
            Assert.Equal(use.Line, toView.Range!.Value.Start.Line);
            var generated = svc.ToggleView(uri, use, target: "generated");
            string result = File.ReadAllText(new Uri(generated.Uri!).LocalPath);
            Assert.Contains("Wrap(", result);
            Assert.Contains("SetRef", result);
            Assert.DoesNotContain("public partial class Page", result);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void CodeBehindState_DiagnosticsCompletionsHoverAndDefinition_WorkAcrossAwauiMarkupAndCodeBlock()
    {
        // Regression test for Issue #340:
        // [State] / [Motion] / [Computed] declared in .awaui.cs must be recognized in .awaui
        // markup expressions, event handlers, @bind, and @code without false-positive CS0103.
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-issue340-basic-" + Guid.NewGuid().ToString("N"));
        try
        {
            CreateProject(tempDir);

            string codeBehindPath = Path.Combine(tempDir, "CounterPage.awaui.cs");
            string codeBehindText = """
                using AwAUI.UI;

                namespace StateDemoApp;

                public partial class CounterPage
                {
                    /// <summary>Current counter value.</summary>
                    [State]
                    private int _count;

                    [State]
                    private string m_title = "Hello";

                    [State]
                    private bool active = true;

                    [State]
                    private int Score;

                    [State(10)]
                    public partial int Step { get; set; }

                    [State]
                    private string? _note;

                    [Motion]
                    private float _offsetX;

                    [Computed]
                    private int ComputeDoubled() => Count * 2;

                    [Computed(Name = "Summary")]
                    private string BuildSummary() => $"{Title}:{Count}";
                }
                """;
            File.WriteAllText(codeBehindPath, codeBehindText);

            string awauiPath = Path.Combine(tempDir, "CounterPage.awaui");
            string awauiText = """
                <div>
                    <text>@Title: @Count (@Doubled) / @Summary / @ScoreValue / @(Count + Step)</text>
                    @if (Active)
                    {
                        <text>@Note</text>
                    }
                    <div @onclick="() => Count += Step">Inc</div>
                    <input @bind="Title" />
                </div>

                @code {
                    void ResetAll()
                    {
                        Count = 0;
                        Title = "Reset";
                        Note = null;
                        _ = OffsetXMotion;
                    }
                }
                """;
            File.WriteAllText(awauiPath, awauiText);

            var svc = new AwAuiLanguageService();
            svc.SetWorkspaceRoot(tempDir);
            string uri = new Uri(awauiPath).AbsoluteUri;

            // 1. Diagnostics: zero errors/warnings on valid cross-file [State]/[Motion]/[Computed] usages
            IReadOnlyList<LspDiagnostic> diags = svc.OpenDocument(uri, awauiText);
            Assert.Empty(diags);

            // 2. Hover on Count includes property signature and XML summary from backing field _count
            LspHover? countHover = svc.GetHover(uri, FindPosition(awauiText, "@Count", 2));
            Assert.NotNull(countHover);
            Assert.Contains("Count", countHover!.Contents);
            Assert.Contains("int", countHover.Contents);
            Assert.Contains("Current counter value.", countHover.Contents);

            LspHover? stepHover = svc.GetHover(uri, FindPosition(awauiText, "Count + Step", "Count + ".Length + 1));
            Assert.NotNull(stepHover);
            Assert.Contains("Step", stepHover!.Contents);

            // 3. Go to Definition maps generated properties back to real declarations in CounterPage.awaui.cs
            var countDefs = svc.GetDefinitions(uri, FindPosition(awauiText, "@Count", 2));
            LspLocation countDef = Assert.Single(countDefs);
            Assert.EndsWith("CounterPage.awaui.cs", countDef.Uri, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(8, countDef.Range.Start.Line); // private int _count;

            var stepDefs = svc.GetDefinitions(uri, FindPosition(awauiText, "Count + Step", "Count + ".Length + 1));
            LspLocation stepDef = Assert.Single(stepDefs);
            Assert.EndsWith("CounterPage.awaui.cs", stepDef.Uri, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(20, stepDef.Range.Start.Line); // public partial int Step { get; set; }

            var doubledDefs = svc.GetDefinitions(uri, FindPosition(awauiText, "@Doubled", 2));
            LspLocation doubledDef = Assert.Single(doubledDefs);
            Assert.EndsWith("CounterPage.awaui.cs", doubledDef.Uri, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(29, doubledDef.Range.Start.Line); // private int ComputeDoubled()

            var motionDefs = svc.GetDefinitions(uri, FindPosition(awauiText, "OffsetXMotion", 2));
            LspLocation motionDef = Assert.Single(motionDefs);
            Assert.EndsWith("CounterPage.awaui.cs", motionDef.Uri, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(26, motionDef.Range.Start.Line); // private float _offsetX;

            // 4. Find References crosses .awaui and .awaui.cs without leaking synthetic .AwAUIReactive.g.cs
            var countRefs = svc.GetReferences(uri, FindPosition(awauiText, "@Count", 2), includeDeclaration: true);
            Assert.Contains(countRefs, r => r.Uri.EndsWith("CounterPage.awaui", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(countRefs, r => r.Uri.EndsWith("CounterPage.awaui.cs", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(countRefs, r => r.Uri.EndsWith(".AwAUIReactive.g.cs", StringComparison.OrdinalIgnoreCase));

            // 5. Rename safety: field-backed generated property refuses rename (does not corrupt _count),
            //    while C# partial property Step can be prepared for rename.
            Assert.Null(svc.PrepareRename(uri, FindPosition(awauiText, "@Count", 2)));
            LspPrepareRenameResult? stepPrep = svc.PrepareRename(uri, FindPosition(awauiText, "Count + Step", "Count + ".Length + 1));
            Assert.NotNull(stepPrep);
            Assert.Equal("Step", stepPrep!.Placeholder);

            // 5. Semantic tokens mark Count as reactive property (type=7, modification bit 8)
            int[] sem = svc.GetSemanticTokens(uri);
            LspPosition countPos = FindPosition(awauiText, "@Count", 1);
            bool foundReactiveCountToken = false;
            int line = 0, col = 0;
            for (int i = 0; i + 4 < sem.Length; i += 5)
            {
                int dLine = sem[i];
                int dCol = sem[i + 1];
                int len = sem[i + 2];
                int type = sem[i + 3];
                int mods = sem[i + 4];
                line += dLine;
                col = dLine == 0 ? col + dCol : dCol;
                if (line == countPos.Line && col == countPos.Character && len == "Count".Length)
                {
                    Assert.Equal(7, type); // property
                    Assert.True((mods & 8) != 0, "Expected reactive modification semantic token modifier.");
                    foundReactiveCountToken = true;
                }
            }
            Assert.True(foundReactiveCountToken, "Expected semantic token for cross-file [State] property Count.");

            // 6. Completions: markup (@, @Co, @onclick, @bind, member access) and @code block
            string bareAtDoc = "<div>\n    <text>@</text>\n</div>\n";
            svc.UpdateDocument(uri, bareAtDoc);
            var bareAtItems = svc.GetCompletions(uri, new LspPosition(1, "    <text>@".Length));
            Assert.Contains(bareAtItems, c => c.Label == "Count" && c.Kind == 10);
            Assert.Contains(bareAtItems, c => c.Label == "Title" && c.Kind == 10);
            Assert.Contains(bareAtItems, c => c.Label == "Doubled" && c.Kind == 10);
            Assert.Contains(bareAtItems, c => c.Label == "Summary" && c.Kind == 10);

            string prefixDoc = "<div>\n    <text>@Co</text>\n    <div @onclick=\"() => Co\"></div>\n    <input @bind=\"Ti\" />\n    <text>@Title.</text>\n</div>\n@code {\n    void Test()\n    {\n        Co\n    }\n}\n";
            svc.UpdateDocument(uri, prefixDoc);

            var markupPrefixItems = svc.GetCompletions(uri, new LspPosition(1, "    <text>@Co".Length));
            Assert.Contains(markupPrefixItems, c => c.Label == "Count");

            var eventItems = svc.GetCompletions(uri, new LspPosition(2, "    <div @onclick=\"() => Co".Length));
            Assert.Contains(eventItems, c => c.Label == "Count");

            var bindItems = svc.GetCompletions(uri, new LspPosition(3, "    <input @bind=\"Ti".Length));
            Assert.Contains(bindItems, c => c.Label == "Title");

            var memberItems = svc.GetCompletions(uri, new LspPosition(4, "    <text>@Title.".Length));
            Assert.Contains(memberItems, c => c.Label == "Length");

            var codeItems = svc.GetCompletions(uri, new LspPosition(9, "        Co".Length));
            Assert.Contains(codeItems, c => c.Label == "Count");

            // 7. Negative checks: real C# errors are still reported
            string badRef = awauiText.Replace("@Count", "@MissingStateProp");
            var badRefDiags = svc.UpdateDocument(uri, badRef);
            Assert.Contains(badRefDiags, d => d.Code == "CS0103" && d.Source == "awaui-csharp");

            string badType = awauiText.Replace("Count = 0;", "Count = \"wrong\";");
            var badTypeDiags = svc.UpdateDocument(uri, badType);
            Assert.Contains(badTypeDiags, d => d.Code == "CS0029" && d.Source == "awaui-csharp");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CodeBehindState_CoexistsWithAwauiCodeBlockState_WithoutDuplicateSymbolErrors()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-issue340-coexist-" + Guid.NewGuid().ToString("N"));
        try
        {
            CreateProject(tempDir);

            File.WriteAllText(Path.Combine(tempDir, "HybridPage.awaui.cs"), """
                using AwAUI.UI;

                namespace StateDemoApp;

                public partial class HybridPage
                {
                    [State]
                    private int _serverCount;

                    [Computed]
                    private int ComputeServerDouble() => ServerCount * 2;
                }
                """);

            string awauiPath = Path.Combine(tempDir, "HybridPage.awaui");
            string awauiText = """
                <div>
                    <text>@ServerCount / @ServerDouble / @LocalCount / @LocalTag</text>
                </div>

                @code {
                    [State]
                    private int _localCount;

                    [State("init")]
                    public partial string LocalTag { get; set; }

                    void Sync()
                    {
                        ServerCount = LocalCount;
                        LocalTag = ServerDouble.ToString();
                    }
                }
                """;
            File.WriteAllText(awauiPath, awauiText);

            var svc = new AwAuiLanguageService();
            svc.SetWorkspaceRoot(tempDir);
            string uri = new Uri(awauiPath).AbsoluteUri;

            IReadOnlyList<LspDiagnostic> diags = svc.OpenDocument(uri, awauiText);
            Assert.Empty(diags);

            // Completions inside @code see both code-behind and @code [State] properties
            LspPosition syncBodyPos = FindPosition(awauiText, "ServerCount = LocalCount;", "Server".Length);
            var serverCompletions = svc.GetCompletions(uri, syncBodyPos);
            Assert.Contains(serverCompletions, c => c.Label == "ServerCount");
            Assert.Contains(serverCompletions, c => c.Label == "ServerDouble");

            LspPosition localPos = FindPosition(awauiText, "ServerCount = LocalCount;", "ServerCount = Local".Length);
            var localCompletions = svc.GetCompletions(uri, localPos);
            Assert.Contains(localCompletions, c => c.Label == "LocalCount");
            Assert.Contains(localCompletions, c => c.Label == "LocalTag");

            // Real type error still caught
            var badDiags = svc.UpdateDocument(uri, awauiText.Replace("ServerCount = LocalCount;", "ServerCount = LocalTag;"));
            Assert.Contains(badDiags, d => d.Code == "CS0029" && d.Source == "awaui-csharp");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ExternalStoreAndInheritedComponentState_AndGenericCodeBehind_AreRecognized()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-issue340-store-generic-" + Guid.NewGuid().ToString("N"));
        try
        {
            CreateProject(tempDir);

            File.WriteAllText(Path.Combine(tempDir, "AppStore.cs"), """
                using AwAUI.UI;

                namespace StateDemoApp;

                public partial class AppStore : ReactiveStore
                {
                    [State]
                    public int _total;

                    [Computed]
                    public int ComputeNext() => Total + 1;
                }

                public abstract partial class BaseView : Component
                {
                    [State]
                    protected string _banner = "Base";
                }

                // Non-partial class with [State] must not break projection of valid classes
                public class BrokenNonPartial
                {
                    [State]
                    private int _ignored;
                }
                """);

            string childPath = Path.Combine(tempDir, "ChildView.awaui");
            string childText = """
                @inherits BaseView
                <div>
                    <text>@Banner: @_store.Total (@_store.Next)</text>
                </div>

                @code {
                    private readonly AppStore _store = new();
                }
                """;
            File.WriteAllText(childPath, childText);

            File.WriteAllText(Path.Combine(tempDir, "ListPanel.awaui.cs"), """
                using AwAUI.UI;

                namespace StateDemoApp;

                public partial class ListPanel<TItem>
                {
                    [State]
                    private TItem? _selected;
                }
                """);

            string genericPath = Path.Combine(tempDir, "ListPanel.awaui");
            string genericText = """
                @typeparam TItem
                <div>
                    <text>@Selected</text>
                </div>
                """;
            File.WriteAllText(genericPath, genericText);

            var svc = new AwAuiLanguageService();
            svc.SetWorkspaceRoot(tempDir);

            string childUri = new Uri(childPath).AbsoluteUri;
            Assert.Empty(svc.OpenDocument(childUri, childText));

            string memberProbe = childText.Replace("@_store.Total", "@_store.");
            svc.UpdateDocument(childUri, memberProbe);
            var storeMembers = svc.GetCompletions(childUri, FindPosition(memberProbe, "@_store.", "@_store.".Length));
            Assert.Contains(storeMembers, c => c.Label == "Total");
            Assert.Contains(storeMembers, c => c.Label == "Next");

            string genericUri = new Uri(genericPath).AbsoluteUri;
            Assert.Empty(svc.OpenDocument(genericUri, genericText));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task IncrementalUpdates_WatchedCodeBehindChangesAndAwauiEdits_UpdateDiagnosticsAndCompletions_EndToEnd()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "awaui-issue340-incremental-" + Guid.NewGuid().ToString("N"));
        try
        {
            CreateProject(tempDir);

            string codeBehindPath = Path.Combine(tempDir, "LivePage.awaui.cs");
            string awauiPath = Path.Combine(tempDir, "LivePage.awaui");

            // Start WITHOUT a code-behind file at all (creating .awaui.cs later must trigger projection)
            string awauiText = """
                <div>
                    <text>@Count</text>
                    <div @onclick="() => Count++">+1</div>
                </div>
                """;
            File.WriteAllText(awauiPath, awauiText);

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

            // 1. initialize + initialized
            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteNumber("id", 1);
                w.WriteString("method", "initialize");
                w.WriteStartObject("params");
                w.WriteString("rootUri", new Uri(tempDir).AbsoluteUri);
                w.WriteEndObject();
                w.WriteEndObject();
            });
            using (JsonDocument? initResp = await clientTransport.ReadMessageAsync())
                Assert.NotNull(initResp);

            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteString("method", "initialized");
                w.WriteStartObject("params");
                w.WriteEndObject();
                w.WriteEndObject();
            });

            // 2. didOpen LivePage.awaui -> CS0103 because _count does not exist yet
            string awauiUri = new Uri(awauiPath).AbsoluteUri;
            string codeBehindUri = new Uri(codeBehindPath).AbsoluteUri;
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

            using (JsonDocument? openDiag = await clientTransport.ReadMessageAsync())
            {
                Assert.NotNull(openDiag);
                var codes = ReadDiagnosticCodes(openDiag!);
                Assert.Contains("CS0103", codes);
            }

            // 3. Create LivePage.awaui.cs with [State] private int _count; -> CS0103 clears immediately
            File.WriteAllText(codeBehindPath, """
                using AwAUI.UI;

                namespace StateDemoApp;

                public partial class LivePage
                {
                    [State]
                    private int _count;
                }
                """);
            await SendWatchedFileChangeAsync(clientTransport, codeBehindUri, type: 1);

            using (JsonDocument? addedDiag = await clientTransport.ReadMessageAsync())
            {
                Assert.NotNull(addedDiag);
                Assert.Empty(ReadDiagnosticCodes(addedDiag!));
            }

            // 4. Rename _count -> _total in LivePage.awaui.cs -> CS0103 returns for Count, Total appears in completions
            File.WriteAllText(codeBehindPath, """
                using AwAUI.UI;

                namespace StateDemoApp;

                public partial class LivePage
                {
                    [State]
                    private int _total;
                }
                """);
            await SendWatchedFileChangeAsync(clientTransport, codeBehindUri, type: 2);

            using (JsonDocument? renamedDiag = await clientTransport.ReadMessageAsync())
            {
                Assert.NotNull(renamedDiag);
                Assert.Contains("CS0103", ReadDiagnosticCodes(renamedDiag!));
            }

            // 5. Incremental textDocument/didChange in LivePage.awaui replacing Count -> Total clears CS0103
            LspPosition firstCount = FindPosition(awauiText, "Count");
            LspPosition secondCount = FindPosition(awauiText, "Count++");
            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteString("method", "textDocument/didChange");
                w.WriteStartObject("params");
                w.WriteStartObject("textDocument");
                w.WriteString("uri", awauiUri);
                w.WriteNumber("version", 2);
                w.WriteEndObject();
                w.WriteStartArray("contentChanges");
                // Apply from bottom to top so earlier positions remain valid
                WriteChange(w, secondCount.Line, secondCount.Character, secondCount.Line, secondCount.Character + "Count".Length, "Total");
                WriteChange(w, firstCount.Line, firstCount.Character, firstCount.Line, firstCount.Character + "Count".Length, "Total");
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteEndObject();
            });

            using (JsonDocument? editedDiag = await clientTransport.ReadMessageAsync())
            {
                Assert.NotNull(editedDiag);
                Assert.Empty(ReadDiagnosticCodes(editedDiag!));
            }

            // Verify completion via LSP returns Total and not Count
            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteNumber("id", 2);
                w.WriteString("method", "textDocument/completion");
                w.WriteStartObject("params");
                w.WriteStartObject("textDocument");
                w.WriteString("uri", awauiUri);
                w.WriteEndObject();
                w.WriteStartObject("position");
                w.WriteNumber("line", firstCount.Line);
                w.WriteNumber("character", firstCount.Character + "Tot".Length);
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
            });

            using (JsonDocument? compResp = await clientTransport.ReadMessageAsync())
            {
                Assert.NotNull(compResp);
                var labels = compResp!.RootElement.GetProperty("result")
                    .EnumerateArray()
                    .Select(e => e.GetProperty("label").GetString())
                    .ToList();
                Assert.Contains("Total", labels);
                Assert.DoesNotContain("Count", labels);
            }

            // 6. Change _total type from int to string -> Total++ immediately reports CS0023
            File.WriteAllText(codeBehindPath, """
                using AwAUI.UI;

                namespace StateDemoApp;

                public partial class LivePage
                {
                    [State]
                    private string _total = "";
                }
                """);
            await SendWatchedFileChangeAsync(clientTransport, codeBehindUri, type: 2);

            using (JsonDocument? typeChangedDiag = await clientTransport.ReadMessageAsync())
            {
                Assert.NotNull(typeChangedDiag);
                Assert.Contains("CS0023", ReadDiagnosticCodes(typeChangedDiag!));
            }

            // 7. Delete LivePage.awaui.cs -> CS0103 returns immediately
            File.Delete(codeBehindPath);
            await SendWatchedFileChangeAsync(clientTransport, codeBehindUri, type: 3);

            using (JsonDocument? deletedDiag = await clientTransport.ReadMessageAsync())
            {
                Assert.NotNull(deletedDiag);
                Assert.Contains("CS0103", ReadDiagnosticCodes(deletedDiag!));
            }

            // 8. shutdown + exit
            await clientTransport.WriteMessageAsync(w =>
            {
                w.WriteStartObject();
                w.WriteString("jsonrpc", "2.0");
                w.WriteNumber("id", 3);
                w.WriteString("method", "shutdown");
                w.WriteEndObject();
            });
            using (JsonDocument? shutdownResp = await clientTransport.ReadMessageAsync())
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
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    static Task SendWatchedFileChangeAsync(JsonRpcTransport transport, string uri, int type) =>
        transport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteString("method", "workspace/didChangeWatchedFiles");
            w.WriteStartObject("params");
            w.WriteStartArray("changes");
            w.WriteStartObject();
            w.WriteString("uri", uri);
            w.WriteNumber("type", type);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndObject();
        });

    static void WriteChange(Utf8JsonWriter w, int startLine, int startChar, int endLine, int endChar, string text)
    {
        w.WriteStartObject();
        w.WriteStartObject("range");
        w.WriteStartObject("start");
        w.WriteNumber("line", startLine);
        w.WriteNumber("character", startChar);
        w.WriteEndObject();
        w.WriteStartObject("end");
        w.WriteNumber("line", endLine);
        w.WriteNumber("character", endChar);
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteString("text", text);
        w.WriteEndObject();
    }

    static List<string?> ReadDiagnosticCodes(JsonDocument msg)
    {
        Assert.Equal("textDocument/publishDiagnostics", msg.RootElement.GetProperty("method").GetString());
        return msg.RootElement.GetProperty("params").GetProperty("diagnostics")
            .EnumerateArray()
            .Select(d => d.GetProperty("code").GetString())
            .ToList();
    }
}
