using AwAUI.Graphics;

namespace AwAUI.UI.UnitTests;

/// <summary>半透明合成槽的离屏图层以元素的墨迹定界：盒外的阴影、溢出内容与轮廓不能被边框盒裁掉，墨迹变化时边界随之更新。</summary>
public class VisualSlotLayerBoundsTests
{
    const string Css = """
        #host { display: block; width: 200px; height: 160px; position: relative }
        #box { position: absolute; left: 60px; top: 50px; width: 60px; height: 40px; background-color: #2563eb }
        #kid { display: block; width: 20px; height: 20px; background-color: #f59e0b }
        """;

    static PipelineHarness Mount(string css)
    {
        var h = new PipelineHarness(new Div { Id = "host", Children = { new Div { Id = "box", Children = { new Div { Id = "kid" } } } } }, Css + css, 200, 160, defaultSheet: false);
        h.Pipeline.BuildLayerTree = false; // 与桌面 UIHost 一致
        return h;
    }

    static void AssertSame(PipelineHarness expected, PipelineHarness actual)
    {
        using var e = expected.Render();
        using var a = actual.Render();
        AssertSame(e, a);
    }

    static void AssertSame(Bitmap expected, Bitmap actual)
    {
        byte[] e = expected.ToRgbaUnpremultiplied(), a = actual.ToRgbaUnpremultiplied();
        int width = expected.Size.Width, worst = 0, at = 0;
        for (int i = 0; i < e.Length; i++)
            if (Math.Abs(e[i] - a[i]) is var d && d > worst) (worst, at) = (d, i / 4);
        Assert.True(worst <= 1, $"worst difference {worst} at ({at % width},{at / width})");
    }

    [Theory]
    [InlineData("#box { box-shadow: 0 6px 12px 4px #000 }")]
    [InlineData("#kid { position: relative; left: 70px; top: -30px }")]
    [InlineData("#box { outline: 4px solid #dc2626; outline-offset: 6px }")]
    [InlineData("#box { filter: drop-shadow(12px 14px 3px #000) }")]
    [InlineData("#box { box-shadow: 0 6px 12px #000; transform: translate(30px, -20px) rotate(20deg) scale(1.3) }")]
    [InlineData("#box { box-shadow: 0 6px 12px #000; transform: perspective(200px) rotateY(35deg) translateX(20px) }")]
    public void Slot_opacity_paints_the_same_pixels_as_css_opacity(string css)
    {
        var reference = Mount(css + "#box { opacity: 0.5 }");
        reference.Frame();

        var slotted = Mount(css);
        slotted.Frame();
        slotted.El("box").SetVisualOverride(new VisualProps { Opacity = 0.5f });
        slotted.Frame();
        AssertSame(reference, slotted);

        // 槽已录制后只改透明度：纯合成帧，不重录
        slotted.El("box").SetVisualOverride(new VisualProps { Opacity = 1f, TranslateX = 1 });
        slotted.Frame();
        long before = slotted.Pipeline.PureCompositeFrameCount;
        slotted.El("box").SetVisualOverride(new VisualProps { Opacity = 0.5f });
        slotted.Frame();
        if (!css.Contains("perspective")) Assert.Equal(before + 1, slotted.Pipeline.PureCompositeFrameCount);
        AssertSame(reference, slotted);
    }

    [Fact]
    public void Descendant_slot_moving_out_of_a_translucent_slot_on_a_composite_only_frame_is_not_clipped()
    {
        var h = Mount("");
        h.Frame();
        h.El("box").SetVisualOverride(new VisualProps { Opacity = 0.5f });
        h.El("kid").SetVisualOverride(new VisualProps { TranslateX = 1 });
        h.Frame();

        long before = h.Pipeline.PureCompositeFrameCount;
        h.El("kid").SetVisualOverride(new VisualProps { TranslateX = 90, TranslateY = -30 });
        h.Frame();
        Assert.Equal(before + 1, h.Pipeline.PureCompositeFrameCount);

        var reference = Mount("#box { opacity: 0.5 } #kid { transform: translate(90px, -30px) }");
        reference.Frame();
        AssertSame(reference, h);
    }

    [Fact]
    public void Shadow_growing_on_a_descendant_updates_the_layer_of_a_translucent_slot()
    {
        const string Rule = "#kid:hover { box-shadow: 0 0 6px 24px #000 }";
        var h = Mount(Rule);
        h.Frame();
        h.El("box").SetVisualOverride(new VisualProps { Opacity = 0.5f });
        h.Frame();
        h.Move(70, 60);
        h.Frame();

        var reference = Mount(Rule + "#box { opacity: 0.5 }");
        reference.Frame();
        reference.Move(70, 60);
        reference.Frame();
        AssertSame(reference, h);
    }
}
