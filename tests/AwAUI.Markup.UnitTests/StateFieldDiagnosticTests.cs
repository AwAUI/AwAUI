extern alias markupgen;

using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace AwAUI.Markup.UnitTests;

public sealed class StateFieldDiagnosticTests
{
    [Fact]
    public async Task OnlyUserStateAccessProducesWarnings()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            using AwAUI.UI;
            namespace AwAUI.UI { public class StateAttribute : System.Attribute { } }
            class Page
            {
            #line 10 "Page.awaui"
                [State] int _count;
                int Summary => _count;
                void Increment() => this._count++;
                void Reset() => _count = 0;
                System.Action Handler() => () => _count += 2;
                Page() { _count = 1; }
                string Name => nameof(this._count);
                int Shadow(int _count) => _count;
                int Read(Page other) => other._count;
                void Correct() => Count++;
                string Literal => "_count";
            #line hidden
                int Count { get => _count; set => _count = value; }
            }
            """, path: "Page.awaui.g.cs");
        var compilation = CSharpCompilation.Create("Test", new[] { tree },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.DoesNotContain(compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        var analyzer = new markupgen::AwAUI.Markup.Generator.StateFieldAnalyzer();
        var diagnostics = await compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(analyzer))
            .GetAnalyzerDiagnosticsAsync();
        Assert.Equal(new[] { 11, 12, 13, 14 }, diagnostics.Select(d => d.Location.GetMappedLineSpan().StartLinePosition.Line + 1).OrderBy(n => n));
        Assert.All(diagnostics, d =>
        {
            Assert.Equal("AW1010", d.Id);
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Contains("'Count'", d.GetMessage());
        });
    }
}
