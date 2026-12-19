using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.Syntax;
using AwAUI.Markup.Compiler.Transforms;

namespace AwAUI.Markup.UnitTests;

static class TestUtil
{
    /// <summary>
    /// 生成代码中带缓存的事件处理器赋值（<c>EventHandlers.Wrap&lt;T&gt;(ref __hsN, ref __hrN, handler)</c>）的正则：
    /// <paramref name="prefix"/> 是到 <c>Wrap&lt;T&gt;(</c> 为止的文本，<paramref name="handler"/> 是处理器表达式与结尾。
    /// </summary>
    public static string CachedHandler(string prefix, string handler)
        => System.Text.RegularExpressions.Regex.Escape(prefix) + @"ref __hs\d+, ref __hr\d+, " + System.Text.RegularExpressions.Regex.Escape(handler);

    /// <summary>
    /// 把 CRLF 换成 LF。测试源文件中的原始字符串字面量带有检出时的换行符（Windows 上 git 的 autocrlf 会检出为 CRLF），
    /// 断言逐字比较文本（代码块、样式块、快照）的测试用它固定输入的换行符。CRLF 源本身另有专门的测试覆盖。
    /// </summary>
    public static string Lf(string text) => text.Replace("\r\n", "\n");

    /// <summary>把（任意换行符的）文本统一成 CRLF，用于验证 CRLF 源与 LF 源得到相同的结果。</summary>
    public static string Crlf(string text) => Lf(text).Replace("\n", "\r\n");

    /// <summary>解析并断言没有任何诊断（含检查器的诊断）。</summary>
    public static DocumentSyntax ParseClean(string text)
    {
        var a = MarkupCompiler.Analyze(text);
        Assert.True(a.Diagnostics.Count == 0, "unexpected diagnostics:\n" + string.Join("\n", a.Diagnostics));
        CheckSpans(a.Tree);
        return a.Tree.Root;
    }

    /// <summary>解析、规范化空白并断言没有诊断。</summary>
    public static DocumentSyntax ParseNormalized(string text) => WhitespaceNormalizer.Normalize(ParseClean(text));

    public static IReadOnlyList<MarkupDiagnostic> Diagnose(string text, string? path = null) =>
        MarkupCompiler.Analyze(text, path).Diagnostics;

    /// <summary>规范化后去掉空白文本的顶层节点。</summary>
    public static List<SyntaxNode> Items(DocumentSyntax doc) => doc.Items.ToList();

    public static T Single<T>(DocumentSyntax doc) where T : SyntaxNode =>
        Assert.IsType<T>(Assert.Single(WhitespaceNormalizer.Normalize(doc).Items));

    /// <summary>
    /// 语法树的区间不变式：每个节点的区间在文本范围内；子节点按源顺序、互不重叠、包含在父节点区间内。
    /// </summary>
    public static void CheckSpans(MarkupSyntaxTree tree)
    {
        Assert.Equal(new TextSpan(0, tree.Source.Length), tree.Root.Span);
        CheckNode(tree.Root, tree.Source.Length);
    }

    static void CheckNode(SyntaxNode node, int length)
    {
        Assert.True(node.Span.End <= length, $"{node} exceeds text length {length}");
        int prevEnd = node.Span.Start;
        foreach (var child in node.ChildNodes())
        {
            Assert.True(node.Span.Contains(child.Span), $"{child} not inside parent {node}");
            Assert.True(child.Span.Start >= prevEnd, $"{child} overlaps previous sibling (prev end {prevEnd}) in {node}");
            prevEnd = child.Span.End;
            CheckNode(child, length);
        }
    }

    public static string Dump(SyntaxNode node) => SyntaxPrinter.Print(node);
}
