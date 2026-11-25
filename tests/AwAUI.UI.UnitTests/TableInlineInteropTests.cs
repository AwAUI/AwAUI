using AwAUI.Graphics;
using AwAUI.Layout;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 表格布局与行内格式化上下文同时开启（design/27）：块容器走行内格式化的路径时，子表格仍换成包装盒、散落的表格部件仍补匿名表格；
/// 单元格是行内格式化上下文的根，内部的行内元素与文字同行。几何与只开表格布局时一致（只是行内内容不再纵向堆叠）。
/// TestTextEngine：每字符 1em；字号与行高都是 10px。
/// </summary>
public class TableInlineInteropTests
{
    sealed class Tag : ElementNode
    {
        readonly string _tag;

        public Tag(string tag, string? id = null, params Node[] children)
        {
            _tag = tag;
            Id = id;
            foreach (var c in children) Children.Add(c);
        }

        protected internal override Element CreateElement() => new Element(_tag);
    }

    static Tag T(string tag, string? id, params Node[] children) => new(tag, id, children);

    static Tag Td(string? id, params Node[] children) => new("td", id, children);

    static Tag Tr(params Node[] children) => new("tr", null, children);

    static Tag Styled(Tag t, string style)
    {
        t.Style = style;
        return t;
    }

    const string Base = "root { font-size: 10px; line-height: 10px }";
    const string Compact = Base + " table { border-spacing: 0 } td, th, caption { padding: 0 }";

    static PipelineHarness Both(Node node, string css)
    {
        var h = new PipelineHarness(node, css, deferMount: true, inlineFormatting: true);
        h.Pipeline.TableLayoutEnabled = true;
        h.MountNow();
        h.Frame();
        return h;
    }

    static Rect R(float x, float y, float w, float h) => new(x, y, w, h);

    [Fact]
    public void Table_inside_a_block_with_text_gets_its_wrapper()
    {
        var h = Both(new Div
        {
            Id = "host",
            Children =
            [
                "intro",
                T("table", "t", Tr(Td("a", "aaaa"), Td("b", "b")), Tr(Td("c", "c"), Td("d", "dddddd"))),
            ],
        }, Compact);
        // 文字一行（匿名段落），表格在它下面，列跨行对齐
        Assert.Equal(R(0, 10, 100, 20), h.Box("t"));
        Assert.Equal(R(0, 10, 40, 10), h.Box("a"));
        Assert.Equal(R(40, 10, 60, 10), h.Box("b"));
        Assert.Equal(R(0, 20, 40, 10), h.Box("c"));
        Assert.Equal(R(40, 20, 60, 10), h.Box("d"));
        var hostNode = RenderBox.Get(h.El("host")).Layout!;
        Assert.Contains(Enumerable.Range(0, hostNode.ChildCount).Select(hostNode.GetChild), n => n.Style.Display == Display.TableWrapper);
    }

    [Fact]
    public void Loose_table_cells_in_a_block_get_an_anonymous_table()
    {
        var h = Both(new Div
        {
            Id = "host",
            Children =
            [
                Styled(T("div", "c1", "x"), "display: table-cell"),
                Styled(T("div", "c2", "yy"), "display: table-cell"),
                T("div", "after", "z"),
            ],
        }, Base);
        Assert.Equal(R(0, 0, 10, 10), h.Box("c1"));
        Assert.Equal(R(10, 0, 20, 10), h.Box("c2"));
        Assert.Equal(R(0, 10, 400, 10), h.Box("after"));
    }

    [Fact]
    public void Inline_table_sits_in_the_text_line_with_table_layout()
    {
        var table = Styled(T("table", "t", Tr(Td("a", "aaaa"), Td("b", "b")), Tr(Td("c", "c"), Td("d", "dd"))), "display: inline-table");
        var h = Both(new Div { Id = "host", Children = ["xy ", table, " z"] }, Compact);
        // 表格是一个原子行内盒："xy " 之后（x = 30），列跨行对齐：第一列 40、第二列 20
        var t = h.Box("t");
        Assert.Equal(30f, t.X);
        Assert.Equal(60f, t.Width);
        Assert.Equal(20f, t.Height);
        Assert.Equal(h.Box("a").X, h.Box("c").X);
        Assert.Equal(h.Box("b").X, h.Box("d").X);
        Assert.Equal(t.X + 40, h.Box("b").X);
        Assert.Equal(h.Box("a").Y + 10, h.Box("c").Y);
    }

    [Fact]
    public void Inline_elements_in_a_cell_flow_with_the_text()
    {
        var h = Both(T("table", "t", Tr(Td("a", "ab ", T("b", "bold", "cd"), " ef"))), Compact);
        // 单元格里的文字与 <b> 同一行："ab cd ef" 共 8 个字符
        Assert.Equal(R(0, 0, 80, 10), h.Box("a"));
        var bold = h.Box("bold");
        Assert.Equal(0f, bold.Y);
        Assert.Equal(30f, bold.X);
        Assert.Equal(20f, bold.Width);
    }
}
