using System.Collections.Immutable;
using System.Globalization;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.CodeGen;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace AwAUI.Markup.UnitTests;

/// <summary>
/// 双向源码映射（design/17）：生成 C# 的每个构造都能映射回 <c>.awaui</c> 中的精确区间，
/// 增强型 <c>#line</c> 与既有行级指令并存，编辑态的不完整表达式仍生成合法 C#。
/// </summary>
public class SourceMappingTests
{
    const string RealisticDocument = """
        <div class="row" tabindex="0" title="@row.Title" @onclick="Select">
          <Grid<int> Items="rows">
            <span>@row.Name</span>
          </Grid>
          Hi @row.Name
          @if (ok)
          {
            <text>yes</text>
          }
          else
          {
            <text>no</text>
          }
          <div>@foreach (var item in rows) { <span @key="item.Id">@item.Name</span> }</div>
          <input @bind="draft" @bind:event="change" />
        </div>
        @code {
            int Count;
        }
        """;

    static MarkupCompilation Compile(string text, CSharpEmitOptions? options = null) =>
        MarkupCompiler.Compile(text, "M.awaui", options ?? new CSharpEmitOptions { EmitLineDirectives = false });

    static string SourceText(MarkupCompilation c, TextSpan span) =>
        c.Analysis.Tree.Source.Text.Substring(span.Start, span.Length);

    static string GeneratedText(MarkupCompilation c, TextSpan span) =>
        c.GeneratedCode.Substring(span.Start, span.Length);

    static SourceMapping Single(MarkupCompilation c, SourceMappingKind kind, string sourceText)
    {
        var matches = c.SourceMappings.Where(m => m.Kind == kind && SourceText(c, m.AwauiSpan) == sourceText).ToList();
        Assert.True(matches.Count >= 1, $"no {kind} mapping for '{sourceText}'");
        return matches[0];
    }

    [Fact]
    public void Mappings_cover_every_construct_and_stay_within_bounds()
    {
        var c = Compile(RealisticDocument);
        Assert.False(c.HasErrors, string.Join("\n", c.Diagnostics));
        Assert.NotEmpty(c.SourceMappings);

        foreach (var m in c.SourceMappings)
        {
            Assert.InRange(m.AwauiSpan.Start, 0, c.Analysis.Tree.Source.Length);
            Assert.InRange(m.AwauiSpan.End, m.AwauiSpan.Start, c.Analysis.Tree.Source.Length);
            Assert.InRange(m.GeneratedSpan.Start, 0, c.GeneratedCode.Length);
            Assert.InRange(m.GeneratedSpan.End, m.GeneratedSpan.Start, c.GeneratedCode.Length);
            Assert.InRange(m.GeneratedLine, 1, c.GeneratedCode.Count(ch => ch == '\n') + 1);
            Assert.True(m.GeneratedColumn >= 1);
            // 行号/列号必须指向 GeneratedSpan.Start
            int lineStart = m.GeneratedSpan.Start - (m.GeneratedColumn - 1);
            Assert.True(lineStart >= 0);
            Assert.Equal('\n', lineStart == 0 ? '\n' : c.GeneratedCode[lineStart - 1]);
        }

        var kinds = c.SourceMappings.Select(m => m.Kind).ToHashSet();
        foreach (var kind in Enum.GetValues<SourceMappingKind>())
            Assert.Contains(kind, kinds);
    }

    [Fact]
    public void Mapping_tokens_refer_to_the_same_source_construct()
    {
        var c = Compile(RealisticDocument);

        // 组件名与源写法完全一致
        var grid = Single(c, SourceMappingKind.ElementName, "Grid");
        Assert.Equal("Grid", GeneratedText(c, grid.GeneratedSpan));

        // 内建元素名翻译为运行时类型（大小写不同），结束标签名指向同一个类型名
        var divStart = c.SourceMappings.First(m => m.Kind == SourceMappingKind.ElementName && SourceText(c, m.AwauiSpan) == "div");
        Assert.Equal("Div", GeneratedText(c, divStart.GeneratedSpan));
        var divEnd = c.SourceMappings.First(m => m.Kind == SourceMappingKind.EndElementName && SourceText(c, m.AwauiSpan) == "div");
        Assert.Equal("Div", GeneratedText(c, divEnd.GeneratedSpan));

        // 属性名记录源中的原始写法，生成区间是翻译后的成员名
        var tabindex = Single(c, SourceMappingKind.AttributeName, "tabindex");
        Assert.Equal("tabindex", tabindex.SourceName);
        Assert.Equal("TabIndex", GeneratedText(c, tabindex.GeneratedSpan));
        var onclick = c.SourceMappings.First(m => m.Kind == SourceMappingKind.AttributeName && m.SourceName == "@onclick");
        Assert.EndsWith("OnClick", GeneratedText(c, onclick.GeneratedSpan), StringComparison.Ordinal);

        // 文本、表达式与属性值表达式逐字一致
        var text = c.SourceMappings.First(m => m.Kind == SourceMappingKind.Text && SourceText(c, m.AwauiSpan) == "Hi ");
        Assert.Equal("Hi ", GeneratedText(c, text.GeneratedSpan));
        var expression = c.SourceMappings.First(m => m.Kind == SourceMappingKind.Expression && SourceText(c, m.AwauiSpan) == "row.Name");
        Assert.Equal("row.Name", GeneratedText(c, expression.GeneratedSpan));
        var attributeValue = c.SourceMappings.First(m => m.Kind == SourceMappingKind.AttributeValueExpression && SourceText(c, m.AwauiSpan) == "row.Title");
        Assert.Contains("row.Title", GeneratedText(c, attributeValue.GeneratedSpan));

        // 泛型实参
        var typeArgument = Single(c, SourceMappingKind.TypeArgument, "int");
        Assert.Equal("int", GeneratedText(c, typeArgument.GeneratedSpan));

        // 控制流关键字：源区间含 @，生成区间是 C# 关键字
        var ifKeyword = c.SourceMappings.First(m => m.Kind == SourceMappingKind.ControlFlowKeyword && SourceText(c, m.AwauiSpan) == "@if");
        Assert.Equal("if", GeneratedText(c, ifKeyword.GeneratedSpan));
        var foreachKeyword = c.SourceMappings.First(m => m.Kind == SourceMappingKind.ControlFlowKeyword && SourceText(c, m.AwauiSpan) == "@foreach");
        Assert.Equal("foreach", GeneratedText(c, foreachKeyword.GeneratedSpan));
        var elseKeyword = c.SourceMappings.First(m => m.Kind == SourceMappingKind.ControlFlowKeyword && SourceText(c, m.AwauiSpan) == "else");
        Assert.Equal("else", GeneratedText(c, elseKeyword.GeneratedSpan));

        // 指令参数与代码块
        var parameter = Single(c, SourceMappingKind.AttributeParameter, "event");
        Assert.Equal("event", parameter.SourceName);
        var codeBlock = c.SourceMappings.First(m => m.Kind == SourceMappingKind.CodeBlock);
        Assert.Equal("int Count;", GeneratedText(c, codeBlock.GeneratedSpan).Trim());
    }

    [Fact]
    public void Source_name_is_recorded_for_translated_attributes()
    {
        var c = Compile("""<div tabindex="1" aria-label="x" data-id="@id" />""");
        var names = c.SourceMappings
            .Where(m => m.Kind == SourceMappingKind.AttributeName)
            .Select(m => (m.SourceName, Generated: GeneratedText(c, m.GeneratedSpan)))
            .ToList();
        Assert.Contains(("tabindex", "TabIndex"), names);
        Assert.Contains(("aria-label", "AriaLabel"), names);
        Assert.Contains(("data-id", "data-id"), names); // 透传属性保留 HTML 名字，生成在 Attributes["data-id"] 中
    }

    [Fact]
    public void Emit_source_mappings_can_be_disabled()
    {
        var c = Compile(RealisticDocument, new CSharpEmitOptions { EmitLineDirectives = false, EmitSourceMappings = false });
        Assert.Empty(c.SourceMappings);
        Assert.NotEmpty(c.GeneratedCode);
    }

    [Fact]
    public void Classic_output_matches_the_existing_snapshot()
    {
        // 默认（LineDirectiveMode.Classic）必须与改动前的快照逐字节一致
        // 快照按 LF 源生成；样例的换行符随检出而变（Windows 上为 CRLF），这里固定为 LF
        var analysis = MarkupCompiler.Analyze(TestUtil.Lf(Samples.Counter), "CounterLines.awaui");
        string expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Snapshots", "CounterLines.g.cs.txt"))
            .Replace("\r\n", "\n");
        string actual = CSharpEmitter.Emit(analysis, new CSharpEmitOptions { Namespace = "MyApp" });
        Assert.Equal(expected, actual);

        // EmitLineDirectives 是兼容别名：true → Classic，false → None
        string byAlias = CSharpEmitter.Emit(analysis, new CSharpEmitOptions { Namespace = "MyApp", EmitLineDirectives = true });
        string byMode = CSharpEmitter.Emit(analysis, new CSharpEmitOptions { Namespace = "MyApp", LineDirectiveMode = LineDirectiveMode.Classic });
        Assert.Equal(actual, byAlias);
        Assert.Equal(actual, byMode);
        string none = CSharpEmitter.Emit(analysis, new CSharpEmitOptions { Namespace = "MyApp", EmitLineDirectives = false });
        Assert.DoesNotContain("#line ", none);
        Assert.Equal(none, CSharpEmitter.Emit(analysis,
            new CSharpEmitOptions { Namespace = "MyApp", LineDirectiveMode = LineDirectiveMode.None }));
    }

    [Fact]
    public void Enhanced_line_directives_are_valid_and_compile()
    {
        const string document = """
            <div class="a" tabindex="0">Hi @name</div>
            @code {
                string name = "x";
            }
            """;
        var c = Compile(document, new CSharpEmitOptions { Namespace = "N", LineDirectiveMode = LineDirectiveMode.Enhanced });
        Assert.Contains("#line (", c.GeneratedCode);

        var tree = CSharpSyntaxTree.ParseText(c.GeneratedCode, new CSharpParseOptions(LanguageVersion.CSharp10), path: "E.g.cs");
        var syntaxDiagnostics = tree.GetDiagnostics().ToList();
        Assert.True(syntaxDiagnostics.Count == 0, string.Join("\n", syntaxDiagnostics));

        var spanDirectives = tree.GetRoot().DescendantNodes(descendIntoTrivia: true)
            .OfType<LineSpanDirectiveTriviaSyntax>().ToList();
        Assert.NotEmpty(spanDirectives);
        // 指令的起始行列必须落在源文件内
        foreach (var d in spanDirectives)
        {
            Assert.True(d.GetLocation().GetLineSpan().StartLinePosition.Line >= 0);
            Assert.True(d.Span.Start >= 0);
        }

        // 增强型指令必须把生成代码的列精确映射回源列（起始列 + 区间长度）
        int sourceIndex = document.IndexOf("@name", StringComparison.Ordinal) + 1;
        var sourcePosition = c.Analysis.Tree.Source.GetLinePosition(sourceIndex);
        int generatedIndex = c.GeneratedCode.IndexOf("name",
            c.GeneratedCode.IndexOf("Node.From(", StringComparison.Ordinal), StringComparison.Ordinal);
        var mappedSpan = tree.GetMappedLineSpan(new Microsoft.CodeAnalysis.Text.TextSpan(generatedIndex, 4));
        var mapped = mappedSpan.StartLinePosition;
        Assert.Equal(sourcePosition.Line - 1, mapped.Line);
        Assert.Equal(sourcePosition.Column - 1, mapped.Character);
        // 结束位置（排他）必须刚好覆盖 `name` 的 4 个字符：起始列 + 4
        Assert.Equal(sourcePosition.Line - 1, mappedSpan.EndLinePosition.Line);
        Assert.Equal(sourcePosition.Column - 1 + 4, mappedSpan.EndLinePosition.Character);

        var compilation = CSharpCompilation.Create("SourceMappingEnhanced",
            new[] { tree },
            References(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Disable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == RoslynSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    [Theory]
    [InlineData("@item.", "item")]
    [InlineData("@item?.", "item")]
    [InlineData("@item!.", "item")]
    [InlineData("@items[0].", "items[0]")]
    public void Incomplete_member_access_emits_compilable_csharp(string expression, string emitted)
    {
        var c = Compile("<div>" + expression + "</div>",
            new CSharpEmitOptions { EmitLineDirectives = false, EmitNullableRestore = false });
        // 悬空的成员访问符被去掉，前缀本身是合法表达式
        Assert.Contains($"Node.From({emitted})", c.GeneratedCode);
        Assert.DoesNotContain($"Node.From({emitted}.)", c.GeneratedCode);

        var tree = CSharpSyntaxTree.ParseText(c.GeneratedCode, new CSharpParseOptions(LanguageVersion.CSharp7_3));
        Assert.Empty(tree.GetDiagnostics());
    }

    [Fact]
    public void Mixed_string_attribute_expressions_record_bidirectional_source_mappings()
    {
        const string source = "<div class=\"card @(isActive ? \"on\" : \"off\")\" title=\"Count: @_clicks\"></div>";
        var c = Compile(source, new CSharpEmitOptions { EmitLineDirectives = true, LineDirectiveMode = LineDirectiveMode.Enhanced });

        var exprMappings = c.SourceMappings.Where(m => m.Kind == SourceMappingKind.AttributeValueExpression).ToList();
        Assert.Contains(exprMappings, m =>
            source.Substring(m.AwauiSpan.Start, m.AwauiSpan.Length) == "isActive ? \"on\" : \"off\""
            && c.GeneratedCode.Substring(m.GeneratedSpan.Start, m.GeneratedSpan.Length) == "isActive ? \"on\" : \"off\"");
        Assert.Contains(exprMappings, m =>
            source.Substring(m.AwauiSpan.Start, m.AwauiSpan.Length) == "_clicks"
            && c.GeneratedCode.Substring(m.GeneratedSpan.Start, m.GeneratedSpan.Length) == "_clicks");
    }

    static ImmutableArray<MetadataReference> References()
    {
        var refs = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path) && seen.Add(Path.GetFileName(path)))
                refs.Add(MetadataReference.CreateFromFile(path!));
        }
        Add(typeof(AwAUI.UI.Component).Assembly.Location);
        Add(typeof(AwAUI.Point).Assembly.Location);
        Add(typeof(AwAUI.Platform.PhysicalKey).Assembly.Location);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (var p in tpa.Split(Path.PathSeparator)) Add(p);
        }
        return refs.ToImmutableArray();
    }
}
