using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// CSS 引擎新增特性的 UI 接入：<c>attr()</c> 随属性变化重算、字体度量单位按文本引擎换算并随字体变化失效、
/// <c>@counter-style</c> 驱动列表标记并随样式表变化、<c>@scope</c> 根的 class 变化重算子树、系统颜色随强调色与强制颜色变化。
/// TestTextEngine：方块字体，前进宽度 1em，x-height 与 cap-height 为 0.8em。
/// </summary>
public class CssValueGapsPipelineTests
{
    static ComputedStyle Style(PipelineHarness h, string id) => h.El(id).ComputedStyle!;

    [Fact]
    public void Attr_values_follow_attribute_changes()
    {
        var w = new State<string>("20");
        var h = new PipelineHarness(new Lambda
        {
            Render = () =>
            {
                var a = new Div { Id = "a", Class = "bar" };
                a.Attributes["data-w"] = w.Value;
                var b = new Div { Id = "b", Class = "bar" };
                b.Attributes["data-w"] = "35";
                return new Div { Children = [a, b] };
            },
        }, ".bar { width: attr(data-w px, 1px); height: 5px }");
        Assert.Equal(new Rect(0, 0, 20, 5), h.Box("a"));
        Assert.Equal(new Rect(0, 5, 35, 5), h.Box("b"));   // 同样匹配结果的兄弟不共享计算样式
        w.Value = "50";
        h.Frame();
        Assert.Equal(new Rect(0, 0, 50, 5), h.Box("a"));
        w.Value = "oops";
        h.Frame();
        Assert.Equal(1f, h.Box("a").Width);
    }

    [Fact]
    public void Attr_of_a_reflected_field_restyles_when_the_field_changes()
    {
        // 输入框的值是反射属性（不经属性表）：样式表用 attr(value …) 时，值变化也要重算元素自身
        var h = new PipelineHarness(new Input { Id = "in", Class = "in", Value = "12" }, ".in { width: attr(value px, 1px) }");
        Assert.Equal("12px", Style(h, "in").GetPropertyValueText("width"));
        ((InputElement)h.El("in")).SetValue("40");
        h.Frame();
        Assert.Equal("40px", Style(h, "in").GetPropertyValueText("width"));
    }

    [Fact]
    public void Font_metric_units_use_the_text_engine()
    {
        var h = new PipelineHarness(new Div { Id = "d", Class = "d" }, ".d { box-sizing: content-box; font-size: 10px; width: 2ch; height: 1ex; padding-left: 1ic; margin-left: 1cap }");
        Assert.Equal(new Rect(8, 0, 30, 8), h.Box("d"));   // ch = 10、ex = 8、ic = 10、cap = 8
        Assert.True((Style(h, "d").Flags & ComputedStyleFlags.DependsOnFontMetrics) != 0);
    }

    sealed class SwitchableMetrics : CssFontMetricsProvider
    {
        public double XHeight = 0.5;

        public override CssFontMetrics GetMetrics(FontFamilyList families, float weight, CssFontStyle style, float fontSize)
            => new(XHeight * fontSize, 0.5 * fontSize, 0.7 * fontSize, fontSize);
    }

    [Fact]
    public void Text_layout_invalidation_restyles_font_metric_dependents()
    {
        var h = new PipelineHarness(new Div { Children = [new Div { Id = "x", Class = "x" }, new Div { Id = "y", Class = "y" }] },
            ".x { font-size: 10px; height: 2ex; width: 10px } .y { height: 3px; width: 10px }", deferMount: true);
        var metrics = new SwitchableMetrics();
        h.Pipeline.StyleEngine.Environment.FontMetrics = metrics;
        h.MountNow();
        h.Frame();
        Assert.Equal(10f, h.Box("x").Height);
        var y = Style(h, "y");
        metrics.XHeight = 0.9;
        h.Pipeline.InvalidateTextLayout();
        h.Frame();
        Assert.Equal(18f, h.Box("x").Height);
        Assert.Same(y, Style(h, "y"));   // 不依赖字体度量的元素不重算
    }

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

    static string? MarkerText(PipelineHarness h, string id) => h.Pipeline.GetMarker(h.El(id))?.Text;

    [Fact]
    public void Counter_style_rules_drive_markers_and_counter_text()
    {
        var h = new PipelineHarness(new Tag("ol", "o", new Tag("li", "a", new Text("A")), new Tag("li", "b", new Text("B"))),
            "root { font-size: 10px } @counter-style thumbs { system: cyclic; symbols: '+' '-'; suffix: ' ' } ol { list-style-type: thumbs }"
            + " li::before { content: counter(list-item, upper-armenian) ':' }");
        Assert.Equal("+ ", MarkerText(h, "a"));
        Assert.Equal("- ", MarkerText(h, "b"));
        Assert.Equal("Բ:", h.Pipeline.GetGenerated(h.El("b")).Before?.Text);

        // 样式表变化：计数器样式重新定义后标记文字更新
        h.Pipeline.AddStyleSheet("@counter-style thumbs { system: fixed; symbols: x y; prefix: '<'; suffix: '> ' }");
        h.Frame();
        Assert.Equal("<x> ", MarkerText(h, "a"));
        Assert.Equal("<y> ", MarkerText(h, "b"));
    }

    [Fact]
    public void Scope_root_class_changes_restyle_the_subtree()
    {
        var on = new State<bool>(false);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Class = on.Value ? "card" : "plain",
                Children = [new Div { Children = [new Div { Id = "t", Class = "title", Style = "height: 5px" }] }],
            },
        }, "@scope (.card) to (.stop) { .title { color: #ff0000 } }");
        Assert.NotEqual(Color.Parse("#ff0000"), Style(h, "t").ResolveColor(Style(h, "t").Color));
        on.Value = true;
        h.Frame();
        Assert.Equal(Color.Parse("#ff0000"), Style(h, "t").ResolveColor(Style(h, "t").Color));
    }

    [Fact]
    public void System_colors_follow_accent_and_forced_colors()
    {
        var h = new PipelineHarness(new Div { Id = "d", Class = "d" }, ".d { color: AccentColor; background-color: Canvas; height: 4px }");
        var d = Style(h, "d");
        Assert.True(h.Pipeline.StyleEngine.UsesSystemColors);
        Assert.Equal(Color.Parse("#0075ff"), d.ResolveColor(d.Color));
        Assert.True(h.Pipeline.SetAccentColor(new Color(1, 0, 0)));
        h.Frame();
        d = Style(h, "d");
        Assert.Equal(Color.Parse("#ff0000"), d.ResolveColor(d.Color));
        Assert.False(h.Pipeline.SetAccentColor(new Color(1, 0, 0)));
        // 没有媒体查询：强制颜色仍然重算（系统颜色换成高对比调色板）
        Assert.True(h.Pipeline.SetForcedColors(true));
        h.Frame();
        d = Style(h, "d");
        Assert.Equal(Color.Parse("#37006e"), d.ResolveColor(d.Color));
    }

    [Fact]
    public void Forced_colors_without_system_colors_or_media_queries_do_not_restyle()
    {
        var h = new PipelineHarness(new Div { Id = "d", Style = "height: 4px; color: red" }, defaultSheet: false);
        Assert.False(h.Pipeline.SetForcedColors(true));
        Assert.False(h.Pipeline.SetAccentColor(new Color(0, 1, 0)));
    }
}
