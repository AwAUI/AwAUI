using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AwAUI.Markup.UnitTests;

public class TailwindCompressionTests
{
    const string Option = "AwAUITailwindCompressGeneratedCss";
    static readonly string LargeCss = "@import \"tailwindcss/utilities.css\"; .label::before { content: \""
        + string.Concat(Enumerable.Repeat("中文🦊e\u0301", 4096)) + "\"; }";

    static GeneratorHarness Harness(string css, string configuration = "Release") =>
        new GeneratorHarness { AssemblyName = "CssApp" }
            .Property("Configuration", configuration)
            .Property("AwAUITailwindRegister", "false")
            .TailwindStylesheet("Styles/app.css", css)
            .CSharp("Classes.cs", "class Classes { const string Value = \"flex grid\"; }");

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public void Opt_in_round_trips_the_exact_generated_string_and_caches_only_one_copy(string minify)
    {
        var plain = Harness(LargeCss).Property("AwAUITailwindMinify", minify).Run();
        var compressed = Harness(LargeCss).Property("AwAUITailwindMinify", minify).Property(Option, "true").Run();
        Assert.DoesNotContain("DeflateStream", plain.Generated("TailwindStyles."));
        string source = compressed.Generated("TailwindStyles.");
        Assert.Contains("DeflateStream", source);
        Assert.Contains("RegisterOrUpdate(Css, SourceName)", source);
        using var original = plain.Load();
        using var loaded = compressed.Load();
        var expected = original.Type("TestApp.TailwindStyles");
        var actual = loaded.Type("TestApp.TailwindStyles");
        var getter = actual.GetProperty("Css")!.GetMethod!.CreateDelegate<Func<string>>();
        var texts = new string[16];
        Parallel.For(0, texts.Length, i => texts[i] = getter());
        Assert.All(texts, css => Assert.Same(getter(), css));
        Assert.Contains("中文🦊e\u0301", getter());
        Assert.Equal(expected.GetProperty("Css")!.GetValue(null), getter());
        Assert.Equal(expected.GetField("SourceName")!.GetValue(null), actual.GetField("SourceName")!.GetValue(null));
        Assert.Equal((string[])expected.GetProperty("Candidates")!.GetValue(null)!, (string[])actual.GetProperty("Candidates")!.GetValue(null)!);
    }

    [Theory]
    [InlineData("Debug", null)]
    [InlineData("Custom", null)]
    [InlineData("Release", "AwAUIHotReloadHooks")]
    [InlineData("Release", "HotReloadEnabled")]
    [InlineData("Release", "DotNetWatchBuild")]
    [InlineData("Release", "AwAUITailwindRuntime")]
    public void Runtime_and_editable_builds_keep_the_literal_getter(string configuration, string? property)
    {
        var h = Harness(LargeCss, configuration).Property(Option, "true");
        if (property != null) h.Property(property, "true");
        string source = h.Run().Generated("TailwindStyles.");
        Assert.DoesNotContain("DeflateStream", source);
        Assert.Contains("get => @\"", source);
        Assert.Contains("中文🦊", source);
        if (property == "AwAUITailwindRuntime") Assert.Contains("CreateRuntime()", source);
    }

    const string RuntimeOption = "AwAUITailwindCompressRuntimeCss";

    [Fact]
    public void Runtime_compression_is_independent_and_preserves_the_original_entry_and_factory()
    {
        static string Generate(bool runtime, bool ordinary, bool optIn) => Harness(LargeCss)
            .Property("AwAUITailwindRuntime", runtime.ToString())
            .Property(Option, ordinary.ToString())
            .Property(RuntimeOption, optIn.ToString()).Run().Generated("TailwindStyles.");
        string literal = Generate(true, false, false);
        string compressed = Generate(true, false, true);
        Assert.DoesNotContain("DeflateStream", literal);
        Assert.Contains("DeflateStream", compressed);
        Assert.Equal(literal, Generate(true, true, false));
        Assert.Equal(compressed, Generate(true, true, true));
        Assert.Equal(Generate(false, false, false), Generate(false, false, true));
        const string entry = "public static string EntryCss";
        Assert.Contains("CreateRuntime()", compressed);
        Assert.Equal(literal[literal.IndexOf(entry, StringComparison.Ordinal)..],
            compressed[compressed.IndexOf(entry, StringComparison.Ordinal)..]);
    }

    [Theory]
    [InlineData("Debug", null)]
    [InlineData("Custom", null)]
    [InlineData("Release", "DotNetWatchBuild")]
    [InlineData("Release", "AwAUIHotReloadHooks")]
    [InlineData("Release", "HotReloadEnabled")]
    public void Runtime_compression_never_changes_editable_getters(string configuration, string? property)
    {
        var h = Harness(LargeCss, configuration).Property("AwAUITailwindRuntime", "true").Property(RuntimeOption, "true");
        if (property != null) h.Property(property, "true");
        string source = h.Run().Generated("TailwindStyles.");
        Assert.DoesNotContain("DeflateStream", source);
        Assert.Contains("CreateRuntime()", source);
    }

    [Fact]
    public void A_target_without_DeflateStream_keeps_the_literal_and_registration()
    {
        var h = Harness(LargeCss).Property(Option, "true").Property("AwAUITailwindRegister", "true");
        var compilation = h.CreateCompilation();
        var deflate = compilation.GetTypeByMetadataName("System.IO.Compression.DeflateStream")!;
        var reference = compilation.GetMetadataReference(deflate.ContainingAssembly)!;
        var target = compilation.RemoveReferences(reference);
        Assert.Null(target.GetTypeByMetadataName("System.IO.Compression.DeflateStream"));
        var run = h.CreateDriver().RunGenerators(target).GetRunResult();
        string source = run.GeneratedTrees.Single(t => t.FilePath.Contains("TailwindStyles.", StringComparison.Ordinal)).GetText().ToString();
        Assert.DoesNotContain("DeflateStream", source);
        Assert.Contains("get => @\"", source);
        Assert.Contains("[global::System.Runtime.CompilerServices.ModuleInitializer]", source);
    }

    [Fact]
    public void Custom_entry_name_cannot_collide_with_the_compression_cache()
    {
        var h = Harness(LargeCss).Property(Option, "true")
            .TailwindStylesheet("Styles/custom.css", LargeCss, "__TailwindCss");
        var result = h.Run();
        result.AssertNoErrors();
        using var loaded = result.Load();
        var first = loaded.Type("TestApp.TailwindStyles_app").GetProperty("Css")!;
        var second = loaded.Type("TestApp.__TailwindCss").GetProperty("Css")!;
        Assert.Equal(first.GetValue(null), second.GetValue(null));
    }

    [Fact]
    public void Small_files_and_older_language_versions_fall_back_to_the_original_source()
    {
        const string small = ".box { color: red; }";
        Assert.Equal(Harness(small).Run().Generated("TailwindStyles."),
            Harness(small).Property(Option, "true").Run().Generated("TailwindStyles."));
        var h = Harness(LargeCss).Property(Option, "true");
        h.LanguageVersion = LanguageVersion.CSharp8;
        var result = h.Run();
        result.AssertNoErrors();
        Assert.DoesNotContain("DeflateStream", result.Generated("TailwindStyles."));
    }
}
