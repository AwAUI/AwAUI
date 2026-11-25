using AwAUI.Graphics;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 全局失效的两种粒度：<see cref="RenderPipeline.InvalidateAll"/> 保留文本布局（只重算样式与绘制），
/// <see cref="RenderPipeline.InvalidateTextLayout"/> 才重建全部段落（字体变化）。
/// </summary>
public class InvalidationTests
{
    const string Css = "text { font-size: 10px; color: #112233; } div { padding: 2px; }";

    // 这些测试断言首帧的精确重算次数与级联结果；进程级的 AppStyleSheets（其他测试类会全局登记）会在帧开始时
    // 以 Author 来源加入级联，导致首帧多一次全量重算、并可能用同名选择器覆盖断言的颜色，故显式排除。
    static PipelineHarness Harness(State<string> text) => new(new Lambda
    {
        Render = () => new Div { Children = [new Text(text.Value) { Id = "t" }] },
    }, Css, includeAppStyleSheets: false);

    [Fact]
    public void Full_invalidation_restyles_and_repaints_without_rebuilding_paragraphs()
    {
        var text = new State<string>("hello");
        var h = Harness(text);
        Assert.True(h.Pipeline.LastTimings.ParagraphsBuilt > 0, "挂载时建段落");
        var width = h.Box("t").Width;
        using var before = h.Render();

        h.Pipeline.InvalidateAll();
        h.Frame();

        Assert.False(h.Pipeline.LastTimings.LayoutRan, "文本布局未变时不应重新布局");
        Assert.Equal(0, h.Pipeline.LastTimings.ParagraphsBuilt);
        Assert.True(h.Pipeline.LastTimings.Repainted, "全量失效仍然重绘");
        Assert.Equal(width, h.Box("t").Width, 3);
        using var after = h.Render();
        Assert.True(before.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(after.ToRgbaUnpremultiplied()), "像素应一致");
    }

    [Fact]
    public void Full_invalidation_still_relayouts_when_a_style_change_requires_it()
    {
        var wide = new State<bool>(false);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Text("hello") { Id = "t", Style = wide.Value ? "font-size: 20px" : "font-size: 10px" },
        }, Css, includeAppStyleSheets: false);

        var before = h.Box("t").Height;

        h.Pipeline.InvalidateAll();
        wide.Value = true;
        h.Frame();

        Assert.True(h.Pipeline.LastTimings.LayoutRan);
        Assert.Equal(1, h.Pipeline.LastTimings.ParagraphsBuilt);
        // 字号翻倍：段落行高随之增高
        Assert.True(h.Box("t").Height > before, $"字号变大后行高应增大（{before} → {h.Box("t").Height}）");
    }

    [Fact]
    public void Text_layout_invalidation_rebuilds_every_paragraph()
    {
        var h = Harness(new State<string>("hello"));
        Assert.True(h.Pipeline.LastTimings.ParagraphsBuilt > 0);

        h.Pipeline.InvalidateTextLayout();
        h.Frame();

        Assert.True(h.Pipeline.LastTimings.ParagraphsBuilt > 0);
        Assert.True(h.Pipeline.LastTimings.LayoutRan);
        Assert.True(h.Pipeline.LastTimings.Repainted);
    }

    [Fact]
    public void Full_invalidation_without_style_input_changes_skips_the_cascade()
    {
        var h = Harness(new State<string>("hello"));
        h.Pipeline.InvalidateAll();
        h.Frame();

        Assert.Equal(0, h.Pipeline.LastTimings.StyledElements);
        Assert.Equal(0, h.Pipeline.LastTimings.ParagraphsBuilt);
        Assert.True(h.Pipeline.LastTimings.Repainted);
    }

    [Fact]
    public void Full_invalidation_restyles_after_a_media_environment_change()
    {
        const string css = ".a { color: #000000; } @media (prefers-color-scheme: dark) { .a { color: #ffffff; } }";
        var h = new PipelineHarness(new Lambda { Render = () => new Text("x") { Id = "t", Class = "a" } }, css, includeAppStyleSheets: false);
        var media = h.Pipeline.StyleEngine.Environment.Media;
        media.ColorScheme = AwAUI.Css.Media.MediaColorScheme.Dark;
        h.Pipeline.StyleEngine.EnvironmentChanged();
        h.Pipeline.InvalidateAll();
        h.Frame();

        Assert.True(h.Pipeline.LastTimings.StyledElements > 0, "环境变化后仍然全量重算样式");
        var style = h.El("t").ComputedStyle!;
        Assert.Equal(Color.White, style.ResolveColor(style.Color));
    }
}
