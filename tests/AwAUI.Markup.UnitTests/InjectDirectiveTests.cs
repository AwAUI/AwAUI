using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.Analysis;
using AwAUI.Markup.Compiler.CodeGen;
using AwAUI.Markup.Compiler.Formatting;
using AwAUI.Markup.Compiler.Syntax;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace AwAUI.Markup.UnitTests;

/// <summary><c>@inject</c> 指令的解析、校验、格式化与代码生成（Issue #54）。</summary>
public class InjectDirectiveTests
{
    [Theory]
    [InlineData("IFoo Foo", "IFoo", "IFoo", "Foo", false)]
    [InlineData("ILogger<HomePage> Logger", "ILogger<HomePage>", "ILogger<HomePage>", "Logger", false)]
    [InlineData("Dictionary<string, List<int>> Map", "Dictionary<string, List<int>>", "Dictionary<string, List<int>>", "Map", false)]
    [InlineData("IAnalytics? Analytics", "IAnalytics?", "IAnalytics", "Analytics", true)]
    [InlineData("ILogger<HomePage>? Logger", "ILogger<HomePage>?", "ILogger<HomePage>", "Logger", true)]
    [InlineData("(string Host, int Port) Config", "(string Host, int Port)", "(string Host, int Port)", "Config", false)]
    [InlineData("global::MyApp.IService Svc", "global::MyApp.IService", "global::MyApp.IService", "Svc", false)]
    [InlineData("IService[] Services", "IService[]", "IService[]", "Services", false)]
    [InlineData("IService @event", "IService", "IService", "@event", false)]
    public void TryParseInjectDirective_accepts_valid_forms(
        string value, string expectedRaw, string expectedCore, string expectedName, bool expectedOptional)
    {
        Assert.True(MarkupValidator.TryParseInjectDirective(
            value, out string rawType, out string coreType, out string propName, out bool isOptional, out _, out _));
        Assert.Equal(expectedRaw, rawType);
        Assert.Equal(expectedCore, coreType);
        Assert.Equal(expectedName, propName);
        Assert.Equal(expectedOptional, isOptional);
    }

    [Theory]
    [InlineData("")]
    [InlineData("IFoo")]
    [InlineData("ILogger<HomePage>")]
    [InlineData("IFoo 123")]
    [InlineData("IFoo class")]
    [InlineData("IFoo Bar Baz")]
    [InlineData("Dictionary<string, int Map")]
    [InlineData("? Foo")]
    [InlineData("IFoo?? Foo")]
    public void TryParseInjectDirective_rejects_invalid_forms(string value)
    {
        Assert.False(MarkupValidator.TryParseInjectDirective(value, out _, out _, out _, out _, out _, out _));
    }

    [Fact]
    public void Single_inject_emits_zero_array_single_fast_path()
    {
        var result = MarkupCompiler.Compile(
            "@inject ILogger Logger;\n<div>@Logger</div>",
            "Home.awaui",
            new CSharpEmitOptions { LineDirectiveMode = LineDirectiveMode.None });

        Assert.Empty(result.Diagnostics);
        Assert.Contains("protected ILogger Logger", result.GeneratedCode);
        Assert.Contains("this.__GetInjectedSingleRequired<ILogger>()", result.GeneratedCode);
        Assert.Contains("MethodImplOptions.AggressiveInlining", result.GeneratedCode);
        Assert.DoesNotContain("__GetInjectedRequired<", result.GeneratedCode);
    }

    [Fact]
    public void Single_optional_inject_emits_optional_fast_path_with_nullable_enable()
    {
        var result = MarkupCompiler.Compile(
            "@inject IAnalytics? Analytics\n<div>@(Analytics != null)</div>",
            "Home.awaui",
            new CSharpEmitOptions { LineDirectiveMode = LineDirectiveMode.None });

        Assert.Empty(result.Diagnostics);
        Assert.Contains("#nullable enable", result.GeneratedCode);
        Assert.Contains("protected IAnalytics? Analytics", result.GeneratedCode);
        Assert.Contains("this.__GetInjectedSingleOptional<IAnalytics>()", result.GeneratedCode);
    }

    [Fact]
    public void Multiple_injects_emit_indexed_slots_in_declaration_order()
    {
        var result = MarkupCompiler.Compile("""
            @inject ILogger<Home> Logger
            @inject IAnalytics? Analytics
            @inject IClock Clock
            <div />
            """,
            "Home.awaui",
            new CSharpEmitOptions { LineDirectiveMode = LineDirectiveMode.None });

        Assert.Empty(result.Diagnostics);
        Assert.Contains("this.__GetInjectedRequired<ILogger<Home>>(0, 3)", result.GeneratedCode);
        Assert.Contains("this.__GetInjectedOptional<IAnalytics>(1, 3)", result.GeneratedCode);
        Assert.Contains("this.__GetInjectedRequired<IClock>(2, 3)", result.GeneratedCode);
    }

    [Fact]
    public void Inject_emits_valid_csharp_7_3_when_nullable_restore_disabled()
    {
        var result = MarkupCompiler.Compile(
            "@inject IFoo Foo\n<div />",
            "Legacy.awaui",
            new CSharpEmitOptions { LineDirectiveMode = LineDirectiveMode.None, EmitNullableRestore = false });

        Assert.Empty(result.Diagnostics);
        var tree = CSharpSyntaxTree.ParseText(result.GeneratedCode, new CSharpParseOptions(LanguageVersion.CSharp7_3));
        Assert.DoesNotContain(tree.GetDiagnostics(), d => d.Severity == RoslynSeverity.Error);
    }

    [Fact]
    public void Formatter_preserves_inject_directives()
    {
        string input = "@using System\n@inject ILogger Logger\n@inject IClock? Clock\n\n<div />\n";
        var tree = MarkupCompiler.Analyze(input, "Page.awaui").Tree;
        Assert.Empty(tree.Diagnostics);
        Assert.Equal(input, MarkupFormatter.Format(tree));
    }

    [Fact]
    public void EndToEnd_inject_works_in_markup_code_codebehind_and_bind_without_becoming_a_prop()
    {
        var result = new GeneratorHarness { RootNamespace = "App" }
            .CSharp("InjectPage.awaui.cs", """
                using AwAUI.UI;
                namespace App;
                public interface IGreetingService { string GetGreeting(); }
                public interface IAnalytics { void Track(string name); }
                public sealed class EditorStore { public State<string> Draft { get; } = new("init"); }
                public partial class InjectPage
                {
                    protected string FromCodeBehind() => Greeter.GetGreeting() + (Analytics is null ? "" : "!");
                }
                """)
            .Awaui("InjectPage.awaui", """
                @inject IGreetingService Greeter
                @inject IAnalytics? Analytics
                @inject EditorStore Store
                <div>
                    <text>@FromCodeBehind()</text>
                    <input @bind="Store.Draft" />
                </div>
                @code {
                    public string Title { get; set; } = "";
                    void Ping() => Analytics?.Track(Greeter.GetGreeting());
                }
                """)
            .Run();

        result.AssertNoErrors();
        string generated = result.Generated("InjectPage.awaui");
        Assert.Contains("this.__GetInjectedRequired<IGreetingService>(0, 3)", generated);
        Assert.Contains("this.__GetInjectedOptional<IAnalytics>(1, 3)", generated);
        Assert.Contains("this.__GetInjectedRequired<EditorStore>(2, 3)", generated);
        // @bind="Store.Draft" 应被识别为 State<string> 绑定
        Assert.Contains("Binding.Get(", generated);
        Assert.Contains("Binding.Set(", generated);
        // @inject 属性不是 Prop，不出现在 PropsEqual / AdoptProps 中
        int propsStart = generated.IndexOf("PropsEqual(", StringComparison.Ordinal);
        Assert.True(propsStart > 0);
        string propsSection = generated.Substring(propsStart);
        Assert.Contains("this.Title", propsSection);
        Assert.DoesNotContain("this.Greeter", propsSection);
        Assert.DoesNotContain("this.Analytics", propsSection);
        Assert.DoesNotContain("this.Store", propsSection);
    }

    [Fact]
    public void Sealed_component_inject_emits_private_property_without_cs0628()
    {
        // Issue #303: sealed 组件上的 @inject 生成 private 属性，避免 CS0628 告警
        var direct = MarkupCompiler.Compile(
            "@inject ILogger Logger\n<div>@Logger</div>",
            "SealedDirect.awaui",
            new CSharpEmitOptions
            {
                LineDirectiveMode = LineDirectiveMode.None,
                ClassInfo = new ComponentClassInfo(Array.Empty<ComponentPropDeclaration>(), baseHasGlue: false, isSealed: true),
            });
        Assert.Empty(direct.Diagnostics);
        Assert.Contains("private ILogger Logger", direct.GeneratedCode);
        Assert.DoesNotContain("protected ILogger Logger", direct.GeneratedCode);

        var result = new GeneratorHarness { RootNamespace = "App" }
            .CSharp("SealedInjectPage.awaui.cs", """
                namespace App;
                public interface IMainViewModel { string Title { get; } }
                public sealed partial class SealedInjectPage
                {
                    string ReadTitle() => VM.Title;
                }
                """)
            .Awaui("SealedInjectPage.awaui", """
                @inject IMainViewModel VM
                <div><text>@ReadTitle()</text></div>
                """)
            .Run();

        result.AssertNoErrors();
        Assert.DoesNotContain(result.AllDiagnostics, d => d.Id == "CS0628");
        string generated = result.Generated("SealedInjectPage.awaui");
        Assert.Matches(@"private\s+(?:#line[^\n]*\n\s*)?IMainViewModel VM", generated);
        Assert.DoesNotMatch(@"protected\s+(?:#line[^\n]*\n\s*)?IMainViewModel VM", generated);
    }
}
