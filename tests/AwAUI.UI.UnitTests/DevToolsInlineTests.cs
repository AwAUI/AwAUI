using AwAUI.Diagnostics.Json;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// DevTools 与行内格式化第 3 期（design/27 §3.6）：盒模型面板对行内元素报告逐行片段与起止间距；匹配记录列出 <c>::first-line / ::first-letter</c> 的规则。
/// </summary>
public partial class DevToolsTests
{
    const string InlineCss = """
        root { font-size: 10px; line-height: 10px; color: #000000; background-color: #ffffff; }
        .c { width: 60px; }
        .p { margin: 0 3px; border: 1px solid #0000ff; padding: 2px 4px; }
        .c::first-line { color: #ff0000; }
        .c::first-letter { font-size: 20px; }
        """;

    sealed class InlineTag : ElementNode
    {
        readonly string _tag;

        public InlineTag(string tag, params Node[] children)
        {
            _tag = tag;
            foreach (var c in children) Children.Add(c);
        }

        protected internal override Element CreateElement() => new Element(_tag);
    }

    static Fixture InlineFixture()
    {
        var f = new Fixture(new Div { Id = "c", Class = "c", Children = ["aa ", new InlineTag("b", "bb cc dd") { Id = "b", Class = "p" }, " ee"] }, InlineCss);
        f.Host.Pipeline.InlineFormattingEnabled = true;
        f.Frame();
        return f;
    }

    [Fact]
    public void Box_model_of_an_inline_element_reports_fragments_and_inline_edges()
    {
        var f = InlineFixture();
        var box = f.Client.Call("Layout.getBoxModel", DevToolsClient.Node(f.Id("b"))).AsObject();
        var inline = box["inline"]!.AsObject();
        // 起始侧 3 + 1 + 4 = 8，结束侧相同
        Assert.Equal(8, inline["start"]!.GetDouble());
        Assert.Equal(8, inline["end"]!.GetDouble());
        var frags = inline["fragments"]!.AsArray();
        Assert.True(frags.Count >= 2, box.ToJsonString());
        Assert.True(frags[0]["isStart"]!.GetBoolean());
        Assert.False(frags[0]["isEnd"]!.GetBoolean());
        Assert.True(frags[frags.Count - 1]["isEnd"]!.GetBoolean());
        Assert.False(frags[frags.Count - 1]["isStart"]!.GetBoolean());
        // 四个盒是片段之并：外边距只在行内方向，内边距盒比边框盒各缩 1
        var border = box["border"]!.AsArray();
        var margin = box["margin"]!.AsArray();
        var padding = box["padding"]!.AsArray();
        Assert.Equal(border[0].GetDouble() - 3, margin[0].GetDouble());
        Assert.Equal(border[1].GetDouble(), margin[1].GetDouble());
        Assert.Equal(border[1].GetDouble() + 1, padding[1].GetDouble());
        // 有自己的盒的元素没有 inline 字段
        Assert.Null(f.Client.Call("Layout.getBoxModel", DevToolsClient.Node(f.Id("c"))).AsObject()["inline"]);
    }

    [Fact]
    public void Matched_rules_list_first_line_and_first_letter()
    {
        var f = InlineFixture();
        var r = f.Client.Call("Css.getMatchedRules", DevToolsClient.Node(f.Id("c"))).AsObject();
        var names = r["pseudoElements"]!.AsArray().Select(p => p["name"]!.GetString()).ToList();
        Assert.Contains("first-line", names);
        Assert.Contains("first-letter", names);
    }
}
