using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AwAUI.LanguageServer;
using Xunit;

namespace AwAUI.LanguageServer.UnitTests;

public class LanguageServerTests
{
    [Fact]
    public async Task JsonRpcTransport_RoundTripsUtf8Payloads()
    {
        using var stream = new MemoryStream();
        using var writerTransport = new JsonRpcTransport(Stream.Null, stream);

        await writerTransport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteNumber("id", 1);
            w.WriteString("method", "initialize");
            w.WriteString("note", "你好 AwAUI 🚀");
            w.WriteEndObject();
        });

        await writerTransport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteString("method", "initialized");
            w.WriteEndObject();
        });

        stream.Position = 0;
        using var readerTransport = new JsonRpcTransport(stream, Stream.Null);

        using JsonDocument? first = await readerTransport.ReadMessageAsync();
        Assert.NotNull(first);
        Assert.Equal(1, first!.RootElement.GetProperty("id").GetInt32());
        Assert.Equal("initialize", first.RootElement.GetProperty("method").GetString());
        Assert.Equal("你好 AwAUI 🚀", first.RootElement.GetProperty("note").GetString());

        using JsonDocument? second = await readerTransport.ReadMessageAsync();
        Assert.NotNull(second);
        Assert.Equal("initialized", second!.RootElement.GetProperty("method").GetString());

        using JsonDocument? eof = await readerTransport.ReadMessageAsync();
        Assert.Null(eof);
    }

    [Fact]
    public void LanguageService_ValidDocument_HasNoDiagnostics()
    {
        var service = new AwAuiLanguageService();
        string source = """
            @using System

            <div class="p-4">
                <text>Hello</text>
            </div>

            <style>
                .p-4 {
                    padding: 16px;
                }
            </style>
            """;

        IReadOnlyList<LspDiagnostic> diagnostics = service.OpenDocument("file:///Counter.awaui", source);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void LanguageService_BrokenMarkup_ReportsMarkupDiagnostics()
    {
        var service = new AwAuiLanguageService();
        string source = """
            <div>
                <unknown-tag />
            """;

        IReadOnlyList<LspDiagnostic> diagnostics = service.OpenDocument("file:///Broken.awaui", source);
        Assert.Contains(diagnostics, d => d.Code == "AW4001");
        Assert.Contains(diagnostics, d => d.Code == "AW4002");
    }

    [Fact]
    public void LanguageService_InvalidCssInStyleBlock_ReportsCssDiagnosticsWithDocumentLines()
    {
        var service = new AwAuiLanguageService();
        string source = """
            <div>
                <text>Styled</text>
            </div>
            <style>
                .box {
                    not-a-real-prop: 10px;
                    color: ???;
                }
            </style>
            """;

        IReadOnlyList<LspDiagnostic> diagnostics = service.OpenDocument("file:///Styled.awaui", source);
        Assert.Contains(diagnostics, d => d.Source == "awaui-css" && d.Code == "AW2002" && d.Range.Start.Line == 5);
        Assert.Contains(diagnostics, d => d.Source == "awaui-css" && d.Code == "AW2003" && d.Range.Start.Line == 6);
    }

    [Fact]
    public void LanguageService_CompletionsAndHover_AreContextAware()
    {
        var service = new AwAuiLanguageService();
        string source = """
            @code {
                int count = 0;
            }
            <div class="flex ">
                <Button @onclick="Inc" />
            </div>
            <style>
                .box {
                    display: flex;
                    
                }
            </style>
            """;

        service.OpenDocument("file:///Sample.awaui", source);

        // Directive completion
        service.UpdateDocument("file:///Dir.awaui", "@");
        var dirCompletions = service.GetCompletions("file:///Dir.awaui", new LspPosition(0, 1));
        Assert.Contains(dirCompletions, c => c.Label == "@code");
        Assert.Contains(dirCompletions, c => c.Label == "@using");
        Assert.Contains(dirCompletions, c => c.Label == "@inject");
        Assert.DoesNotContain(dirCompletions, c => c.Label == "@try");
        Assert.DoesNotContain(dirCompletions, c => c.Label == "@page");
        Assert.DoesNotContain(dirCompletions, c => c.Label == "@else");

        // Tag completion
        service.UpdateDocument("file:///Tag.awaui", "<");
        var tagCompletions = service.GetCompletions("file:///Tag.awaui", new LspPosition(0, 1));
        Assert.Contains(tagCompletions, c => c.Label == "div");
        Assert.Contains(tagCompletions, c => c.Label == "Button");

        // Attribute completion inside <div ...>
        service.UpdateDocument("file:///Attr.awaui", "<div ");
        var attrCompletions = service.GetCompletions("file:///Attr.awaui", new LspPosition(0, 5));
        Assert.Contains(attrCompletions, c => c.Label == "class");
        Assert.Contains(attrCompletions, c => c.Label == "@onclick");
        Assert.Contains(attrCompletions, c => c.Label == "@bind");
        Assert.DoesNotContain(attrCompletions, c => c.Label == "@ondblclick");
        Assert.DoesNotContain(attrCompletions, c => c.Label == "@onchange");

        service.UpdateDocument("file:///InputAttr.awaui", "<input @");
        var inputAttrCompletions = service.GetCompletions("file:///InputAttr.awaui", new LspPosition(0, 8));
        Assert.Contains(inputAttrCompletions, c => c.Label == "@oninput");
        Assert.Contains(inputAttrCompletions, c => c.Label == "@onchange");
        Assert.Contains(inputAttrCompletions, c => c.Label == "@onsubmit");

        // Tailwind completion inside class="..."
        var twCompletions = service.GetCompletions("file:///Sample.awaui", new LspPosition(3, 17));
        Assert.Contains(twCompletions, c => c.Label == "items-center");

        // CSS property completion inside <style>
        var cssCompletions = service.GetCompletions("file:///Sample.awaui", new LspPosition(9, 8));
        Assert.Contains(cssCompletions, c => c.Label == "display");
        Assert.Contains(cssCompletions, c => c.Label == "padding");

        // Hover on @code directive
        LspHover? codeHover = service.GetHover("file:///Sample.awaui", new LspPosition(0, 2));
        Assert.NotNull(codeHover);
        Assert.Contains("@code", codeHover!.Contents);

        // Hover on <div> element
        LspHover? divHover = service.GetHover("file:///Sample.awaui", new LspPosition(3, 2));
        Assert.NotNull(divHover);
        Assert.Contains("<div>", divHover!.Contents);

        // Hover on CSS property inside <style>
        LspHover? cssHover = service.GetHover("file:///Sample.awaui", new LspPosition(8, 10));
        Assert.NotNull(cssHover);
        Assert.Contains("display", cssHover!.Contents);
    }

    [Fact]
    public async Task LanguageServer_EndToEndSession_HandlesLifecycleAndRequests()
    {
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

        // 1. initialize
        await clientTransport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteNumber("id", 1);
            w.WriteString("method", "initialize");
            w.WriteStartObject("params");
            w.WriteEndObject();
            w.WriteEndObject();
        });

        using JsonDocument? initResp = await clientTransport.ReadMessageAsync();
        Assert.NotNull(initResp);
        Assert.Equal(1, initResp!.RootElement.GetProperty("id").GetInt32());
        Assert.True(initResp.RootElement.GetProperty("result").GetProperty("capabilities").GetProperty("hoverProvider").GetBoolean());

        // 2. initialized
        await clientTransport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteString("method", "initialized");
            w.WriteEndObject();
        });

        // 3. didOpen -> triggers publishDiagnostics
        string docUri = "file:///TestComponent.awaui";
        string docText = """
            @code {
                int n = 1;
            }
            <div>
                <unknown />
            </div>
            """;

        await clientTransport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteString("method", "textDocument/didOpen");
            w.WriteStartObject("params");
            w.WriteStartObject("textDocument");
            w.WriteString("uri", docUri);
            w.WriteString("languageId", "awaui");
            w.WriteNumber("version", 1);
            w.WriteString("text", docText);
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
        });

        using JsonDocument? diagNotif = await clientTransport.ReadMessageAsync();
        Assert.NotNull(diagNotif);
        Assert.Equal("textDocument/publishDiagnostics", diagNotif!.RootElement.GetProperty("method").GetString());
        var diags = diagNotif.RootElement.GetProperty("params").GetProperty("diagnostics");
        Assert.True(diags.GetArrayLength() > 0);

        // 4. completion
        await clientTransport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteNumber("id", 2);
            w.WriteString("method", "textDocument/completion");
            w.WriteStartObject("params");
            w.WriteStartObject("textDocument");
            w.WriteString("uri", docUri);
            w.WriteEndObject();
            w.WriteStartObject("position");
            w.WriteNumber("line", 0);
            w.WriteNumber("character", 1);
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
        });

        using JsonDocument? compResp = await clientTransport.ReadMessageAsync();
        Assert.NotNull(compResp);
        Assert.Equal(2, compResp!.RootElement.GetProperty("id").GetInt32());
        Assert.True(compResp.RootElement.GetProperty("result").GetArrayLength() > 0);

        // 5. hover
        await clientTransport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteNumber("id", 3);
            w.WriteString("method", "textDocument/hover");
            w.WriteStartObject("params");
            w.WriteStartObject("textDocument");
            w.WriteString("uri", docUri);
            w.WriteEndObject();
            w.WriteStartObject("position");
            w.WriteNumber("line", 3);
            w.WriteNumber("character", 2);
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
        });

        using JsonDocument? hoverResp = await clientTransport.ReadMessageAsync();
        Assert.NotNull(hoverResp);
        Assert.Equal(3, hoverResp!.RootElement.GetProperty("id").GetInt32());
        string hoverValue = hoverResp.RootElement.GetProperty("result").GetProperty("contents").GetProperty("value").GetString()!;
        Assert.Contains("<div>", hoverValue);

        // 6. shutdown + exit
        await clientTransport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteNumber("id", 4);
            w.WriteString("method", "shutdown");
            w.WriteEndObject();
        });

        using JsonDocument? shutdownResp = await clientTransport.ReadMessageAsync();
        Assert.NotNull(shutdownResp);
        Assert.Equal(4, shutdownResp!.RootElement.GetProperty("id").GetInt32());

        await clientTransport.WriteMessageAsync(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteString("method", "exit");
            w.WriteEndObject();
        });

        int exitCode = await serverTask;
        Assert.Equal(0, exitCode);
    }

    [Fact]
    public void LanguageService_SupportsInjectDirectiveCompletionAndZeroDiagnostics()
    {
        var service = new AwAuiLanguageService();
        string validDoc = """
            @using System
            @inject IServiceProvider Services

            <div>
                <text>@Services</text>
            </div>
            """;

        IReadOnlyList<LspDiagnostic> diagnostics = service.OpenDocument("file:///Injected.awaui", validDoc);
        Assert.Empty(diagnostics);

        service.OpenDocument("file:///Draft.awaui", "@in\n<div />\n");
        IReadOnlyList<LspCompletionItem> completions = service.GetCompletions("file:///Draft.awaui", new LspPosition(0, 3));
        Assert.Contains(completions, c => c.Label == "@inject");
    }

    [Fact]
    public void ProjectWorkspace_ResolvesNuGetMvvmFromProjectAssetsInFallback_AndAvoidsCS1503AndCS0628()
    {
        // Issue #303:
        // 1. 当项目仅通过 obj/project.assets.json（例如 NativeAOT / bin 未拷贝完整或 MSBuild 降级）引用外部 MVVM 包时，
        //    语言服务应从 project.assets.json 补齐编译期引用，识别 ObservableObject : INotifyPropertyChanged，不误报 CS1503。
        // 2. sealed partial 组件中使用 @inject 不触发 CS0628。
        string tempRoot = Path.Combine(Path.GetTempPath(), "awaui_lsp_303_" + Guid.NewGuid().ToString("N"));
        try
        {
            string pkgRoot = Path.Combine(tempRoot, "packages");
            string mvvmLibDir = Path.Combine(pkgRoot, "test.mvvm", "1.0.0", "lib", "net11.0");
            Directory.CreateDirectory(mvvmLibDir);
            string mvvmDll = Path.Combine(mvvmLibDir, "Test.Mvvm.dll");

            // 编译一个独立的外部程序集，提供 ObservableObject : INotifyPropertyChanged
            var tpaRefs = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(File.Exists)
                .Select(p => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(p))
                .ToList();
            var mvvmComp = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
                "Test.Mvvm",
                new[]
                {
                    Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                        using System.ComponentModel;
                        namespace Test.Mvvm;
                        public class ObservableObject : INotifyPropertyChanged
                        {
                            public event PropertyChangedEventHandler? PropertyChanged;
                            protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
                        }
                        """),
                },
                tpaRefs,
                new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
            using (FileStream fs = File.Create(mvvmDll))
            {
                var emit = mvvmComp.Emit(fs);
                Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
            }

            // 定位仓库内已编译的 AwAUI.UI.dll，放入临时 NuGet 包缓存以启用 Roslyn 语义诊断
            string repoUiDll = Directory.EnumerateFiles(
                    Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "AwAUI.UI", "bin")),
                    "AwAUI.UI.dll",
                    SearchOption.AllDirectories)
                .First();
            string uiLibDir = Path.Combine(pkgRoot, "awaui.ui", "1.0.0", "lib", "net11.0");
            Directory.CreateDirectory(uiLibDir);
            File.Copy(repoUiDll, Path.Combine(uiLibDir, "AwAUI.UI.dll"), overwrite: true);

            // 构造不含 bin/ 的项目目录 + obj/project.assets.json，并让 ResolveReferences 失败以走 EvaluateFallback 路径
            string projDir = Path.Combine(tempRoot, "App");
            string objDir = Path.Combine(projDir, "obj");
            Directory.CreateDirectory(objDir);
            string csprojPath = Path.Combine(projDir, "App.csproj");
            File.WriteAllText(csprojPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <ImplicitUsings>disable</ImplicitUsings>
                  </PropertyGroup>
                  <Target Name="ResolveReferences">
                    <Error Text="Simulated ResolveReferences failure for fallback test" />
                  </Target>
                </Project>
                """);

            string escapedPkgRoot = JsonEncodedText.Encode(pkgRoot + Path.DirectorySeparatorChar).ToString();
            File.WriteAllText(Path.Combine(objDir, "project.assets.json"), $$"""
                {
                  "version": 3,
                  "targets": {
                    "net11.0": {
                      "Test.Mvvm/1.0.0": {
                        "type": "package",
                        "compile": {
                          "lib/net11.0/Test.Mvvm.dll": {}
                        }
                      },
                      "AwAUI.UI/1.0.0": {
                        "type": "package",
                        "compile": {
                          "lib/net11.0/AwAUI.UI.dll": {}
                        }
                      }
                    }
                  },
                  "libraries": {
                    "Test.Mvvm/1.0.0": {
                      "type": "package",
                      "path": "test.mvvm/1.0.0"
                    },
                    "AwAUI.UI/1.0.0": {
                      "type": "package",
                      "path": "awaui.ui/1.0.0"
                    }
                  },
                  "packageFolders": {
                    "{{escapedPkgRoot}}": {}
                  }
                }
                """);

            string bridgePath = Path.Combine(projDir, "Bridge.cs");
            string codeBehindPath = Path.Combine(projDir, "Test.awaui.cs");
            string awauiPath = Path.Combine(projDir, "Test.awaui");

            File.WriteAllText(bridgePath, """
                using System.ComponentModel;
                using Test.Mvvm;
                namespace Demo;
                public static class Bridge
                {
                    public static bool Bind(INotifyPropertyChanged source, string name) => source is not null && name.Length > 0;
                }
                public sealed class Vm : ObservableObject
                {
                    public bool Flag { get; set; }
                }
                """);
            File.WriteAllText(codeBehindPath, """
                namespace Demo;
                public sealed partial class Test { }
                """);
            string awauiSource = """
                @namespace Demo
                @inject Vm ViewModel
                @code {
                    bool Bound => Bridge.Bind(ViewModel, nameof(Vm.Flag));
                }
                <div>@Bound</div>
                """;
            File.WriteAllText(awauiPath, awauiSource);

            var service = new AwAuiLanguageService();
            service.SetWorkspaceRoot(projDir);
            string uri = new Uri(awauiPath).AbsoluteUri;
            IReadOnlyList<LspDiagnostic> diags = service.OpenDocument(uri, awauiSource);

            Assert.DoesNotContain(diags, d => d.Code == "CS1503");
            Assert.DoesNotContain(diags, d => d.Code == "CS0628");
            Assert.Empty(diags);

            // #355: imported type + short injected name in @code, including incremental edits.
            string injected = awauiSource.Replace("@inject Vm ViewModel", "@using Demo\n@inject Vm VM")
                .Replace("Bridge.Bind(ViewModel,", "Bridge.Bind(VM,");
            Assert.Empty(service.UpdateDocument(uri, injected));
            Assert.Contains(service.UpdateDocument(uri, injected.Replace("@inject Vm VM", "@inject Vm Other")),
                d => d.Code == "CS0103" && d.Message.Contains("VM"));
            Assert.Empty(service.UpdateDocument(uri, injected));

            // 反向校验：确保 Roslyn 语义诊断确实在工作（传错类型应报 CS1503）
            string invalidSource = awauiSource.Replace("Bridge.Bind(ViewModel,", "Bridge.Bind(123,");
            IReadOnlyList<LspDiagnostic> invalidDiags = service.UpdateDocument(uri, invalidSource);
            Assert.Contains(invalidDiags, d => d.Code == "CS1503" && d.Source == "awaui-csharp");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
