using System.Collections.Immutable;
using AwAUI.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace AwAUI.UI.UnitTests;

/// <summary>纯 C# <c>[Inject]</c> 只读 <c>partial</c> 属性源生成器测试（Issue #54）。</summary>
public class InjectGeneratorTests
{
    static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
    {
        var refs = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path) && seen.Add(Path.GetFileName(path)))
                refs.Add(MetadataReference.CreateFromFile(path));
        }
        Add(typeof(Component).Assembly.Location);
        Add(typeof(Point).Assembly.Location);
        Add(typeof(AwAUI.Platform.PhysicalKey).Assembly.Location);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (var p in tpa.Split(Path.PathSeparator)) Add(p);
        }
        else
        {
            Add(typeof(object).Assembly.Location);
        }
        return refs.ToImmutableArray();
    });

    static (string[] generated, ImmutableArray<Diagnostic> diagnostics, ImmutableArray<Diagnostic> compileErrors) Run(
        string source, string path = "Test.cs", bool includeGlue = true)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create("InjectGenTest",
            new[] { CSharpSyntaxTree.ParseText(source, parse, path: path) },
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var generators = includeGlue
            ? new ISourceGenerator[] { new ComponentInjectGenerator().AsSourceGenerator(), new ComponentGlueGenerator().AsSourceGenerator() }
            : new ISourceGenerator[] { new ComponentInjectGenerator().AsSourceGenerator() };

        GeneratorDriver driver = CSharpGeneratorDriver.Create(generators, parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
        var result = driver.GetRunResult();
        var generated = result.GeneratedTrees.Select(t => t.GetText().ToString()).ToArray();
        var errors = output.GetDiagnostics().Where(d => d.Severity == RoslynSeverity.Error).ToImmutableArray();
        return (generated, diagnostics, errors);
    }

    const string Usings = "using System;\nusing AwAUI.UI;\n";

    [Fact]
    public void Single_required_partial_property_uses_single_fast_path_and_is_excluded_from_props()
    {
        var (gen, diags, errors) = Run(Usings + """
            namespace MyApp;
            public interface ILogger { void Log(string msg); }
            public partial class Panel : Component
            {
                public string Title { get; set; } = "";
                [Inject] protected partial ILogger Logger { get; }
                protected override Node Build() { Logger.Log(Title); return new Div(); }
            }
            """);

        Assert.Empty(diags);
        Assert.Empty(errors);
        var injectCode = Assert.Single(gen, g => g.Contains("__GetInjectedSingleRequired"));
        Assert.Contains("protected partial global::MyApp.ILogger Logger", injectCode);
        Assert.Contains("get => this.__GetInjectedSingleRequired<global::MyApp.ILogger>();", injectCode);
        var glueCode = Assert.Single(gen, g => g.Contains("PropsEqual("));
        Assert.Contains("this.Title", glueCode);
        Assert.DoesNotContain("Logger", glueCode);
    }

    [Fact]
    public void Optional_reference_and_nullable_struct_and_multiple_slots_emit_correctly()
    {
        var (gen, diags, errors) = Run(Usings + """
            namespace MyApp;
            public interface ILogger { }
            public interface IAnalytics { }
            public partial class Dashboard : Component
            {
                [Inject] protected partial ILogger Logger { get; }
                [Inject] private partial IAnalytics? Analytics { get; }
                [Inject] public partial int? ThemeId { get; }
                protected override Node Build() => new Div();
            }
            """);

        Assert.Empty(diags);
        Assert.Empty(errors);
        var injectCode = Assert.Single(gen, g => g.Contains("__GetInjectedRequired"));
        Assert.Contains("protected partial global::MyApp.ILogger Logger", injectCode);
        Assert.Contains("get => this.__GetInjectedRequired<global::MyApp.ILogger>(0, 3);", injectCode);
        Assert.Contains("private partial global::MyApp.IAnalytics? Analytics", injectCode);
        Assert.Contains("get => this.__GetInjectedOptional<global::MyApp.IAnalytics>(1, 3);", injectCode);
        Assert.Contains("public partial int? ThemeId", injectCode);
        Assert.Contains("get => this.__GetInjectedOptionalStruct<int>(2, 3);", injectCode);
    }

    [Fact]
    public void Nested_generic_partial_component_generates_cleanly()
    {
        var (gen, diags, errors) = Run(Usings + """
            namespace MyApp;
            public interface IRepo<T> { }
            public partial class Outer
            {
                public partial class Inner<TItem> : Component
                {
                    [Inject] protected partial IRepo<TItem>? Repo { get; }
                    protected override Node Build() => new Div();
                }
            }
            """);

        Assert.Empty(diags);
        Assert.Empty(errors);
        var injectCode = Assert.Single(gen, g => g.Contains("__GetInjectedSingleOptional"));
        Assert.Contains("partial class Outer", injectCode);
        Assert.Contains("partial class Inner<TItem>", injectCode);
        Assert.Contains("get => this.__GetInjectedSingleOptional<global::MyApp.IRepo<TItem>>();", injectCode);
    }

    [Theory]
    [InlineData("[Inject] public ILogger Logger { get; set; } = default!;")]
    [InlineData("[Inject] protected ILogger Logger { get; } = default!;")]
    [InlineData("[Inject] protected partial ILogger Logger { get; set; }")]
    [InlineData("[Inject] protected partial ILogger Logger { get; init; }")]
    [InlineData("[Inject] protected static partial ILogger Logger { get; }")]
    public void Rejects_non_partial_or_writable_or_static_inject_properties_with_AW1015(string memberDecl)
    {
        var (_, diags, _) = Run(Usings + $$"""
            namespace MyApp;
            public interface ILogger { }
            public partial class BadComponent : Component
            {
                {{memberDecl}}
                protected override Node Build() => new Div();
            }
            """, includeGlue: false);

        Assert.Contains(diags, d => d.Id == "AW1015" && d.Severity == RoslynSeverity.Error);
    }

    [Fact]
    public void Rejects_inject_on_non_component_and_non_partial_class_with_AW1015()
    {
        var (_, diagsNonComp, _) = Run(Usings + """
            namespace MyApp;
            public interface ILogger { }
            public partial class PlainService
            {
                [Inject] protected partial ILogger Logger { get; }
            }
            """, includeGlue: false);
        Assert.Contains(diagsNonComp, d => d.Id == "AW1015");

        var (_, diagsNonPartial, _) = Run(Usings + """
            namespace MyApp;
            public interface ILogger { }
            public class NonPartialComponent : Component
            {
                [Inject] protected partial ILogger Logger { get; }
                protected override Node Build() => new Div();
            }
            """, includeGlue: false);
        Assert.Contains(diagsNonPartial, d => d.Id == "AW1015");
    }
}
