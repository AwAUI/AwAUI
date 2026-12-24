using AwAUI.Graphics;
using AwAUI.Render;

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

    static void AssertSame(Bitmap expected, Bitmap actual, string what = "", int tolerance = 1)
    {
        byte[] e = expected.ToRgbaUnpremultiplied(), a = actual.ToRgbaUnpremultiplied();
        int width = expected.Size.Width, worst = 0, at = 0;
        for (int i = 0; i < e.Length; i++)
            if (Math.Abs(e[i] - a[i]) is var d && d > worst) (worst, at) = (d, i / 4);
        Assert.True(worst <= tolerance, $"{what} worst difference {worst} at ({at % width},{at / width})");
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

    [Theory]
    [InlineData("")]
    [InlineData("#box { opacity: 0.5 }")]
    [InlineData("#host { opacity: 0.5 } #box { opacity: 0.6 }")]
    [InlineData("#box { filter: drop-shadow(8px 8px 2px #000) }")]
    [InlineData("#host { background-color: #fde68a } #box { mix-blend-mode: multiply }")]
    [InlineData("#box { mask-image: linear-gradient(#000, #0008); mask-clip: no-clip }")]
    [InlineData("#box { transform: perspective(300px) rotateY(20deg) }")]
    [InlineData("#box { opacity: 0.5; transform: perspective(300px) rotateY(20deg); filter: drop-shadow(8px 8px 2px #000) }")]
    [InlineData("#host { transform-style: preserve-3d } #box { transform: rotateY(20deg) }")]
    [InlineData("#host { transform-style: preserve-3d } #box { transform: rotateY(20deg); filter: drop-shadow(8px 8px 2px #000) }")]
    [InlineData("#wrap { display: contents } #box { opacity: 0.5 }")]
    [InlineData("#box { font-size: 10px } #wrap { display: inline; filter: drop-shadow(8px 8px 2px #000) } #kid { display: inline-block }")]
    [InlineData("#box { font-size: 10px } #wrap { display: inline; filter: drop-shadow(8px 8px 2px #000) } #mid { display: inline-block }")]
    public void Descendant_slot_moving_out_of_a_css_layer_is_not_clipped(string css)
    {
        var h = MountWrapped(css);
        h.Frame();
        h.El("kid").SetVisualOverride(new VisualProps { TranslateX = 1 });
        h.Frame();
        using var target = new IncrementalTarget(h);
        // 3D 图层经过重采样，边缘像素随图层大小与损伤范围变化（只用 CSS 把图层撑大也会相差 28 级）；被裁掉的内容相差 70 级以上
        int tolerance = css.Contains("rotateY") ? 32 : 1;

        // 逐步移出，移回，再走一遍：第二遍落在已录制的范围内，只走纯合成帧
        for (int pass = 0; pass < 2; pass++)
        {
            long before = h.Pipeline.PureCompositeFrameCount;
            (int X, int Y)[] path = [(20, 0), (60, -10), (90, -30), (110, 40), (10, 5)];
            foreach (var (x, y) in path)
            {
                h.El("kid").SetVisualOverride(new VisualProps { TranslateX = x, TranslateY = y });
                h.Frame();
                var reference = MountWrapped(css + $" #kid {{ transform: translate({x}px, {y}px) }}");
                reference.Frame();
                using var expected = reference.Render();
                using var full = h.Render();
                AssertSame(expected, full, $"full redraw, pass {pass}, at {x},{y}", tolerance);
                AssertSame(full, target.Update(), $"partial redraw, pass {pass}, at {x},{y}", tolerance);
            }
            if (pass == 1 && !css.Contains("inline")) Assert.Equal(before + path.Length, h.Pipeline.PureCompositeFrameCount);
        }
    }

    /// <summary>背景滤镜读取下面已画好的像素：纯合成帧的损伤触及读取范围时也要整片重画，磨砂元素随槽移动后按新位置算。</summary>
    [Theory]
    [InlineData("icon")]
    [InlineData("panel")]
    [InlineData("panel then icon")]
    public void Backdrop_filter_is_redrawn_whole_on_composite_only_frames(string moving)
    {
        const string Css = """
            div { display: block; position: absolute }
            #host { width: 200px; height: 160px; background-image: linear-gradient(90deg, #dc2626, #facc15 30%, #2563eb 60%, #16a34a) }
            #slide { left: 20px; top: 60px; width: 130px; height: 60px }
            #panel { inset: 0; backdrop-filter: blur(6px); background-color: #ffffff40 }
            #icon { left: 40px; top: 70px; width: 24px; height: 24px; background-color: #111827 }
            """;
        var h = new PipelineHarness(new Div { Id = "host", Children = { new Div { Id = "slide", Children = { new Div { Id = "panel" } } }, new Div { Id = "icon" } } },
            Css, 200, 160, defaultSheet: false);
        h.Pipeline.BuildLayerTree = false;
        h.Frame();
        h.El("slide").SetVisualOverride(new VisualProps { TranslateX = 1 });
        h.El("icon").SetVisualOverride(new VisualProps { TranslateX = 1 });
        h.Frame();
        using var target = new IncrementalTarget(h);

        long before = h.Pipeline.PureCompositeFrameCount;
        int frames = 0;
        if (moving.Contains("panel"))
            foreach (int y in (int[])[-8, -25, -45]) Step("slide", 10, y);
        if (moving.Contains("icon"))
            foreach (int x in (int[])[6, 14, 60, 90]) Step("icon", x, -x / 2);
        Assert.Equal(before + frames, h.Pipeline.PureCompositeFrameCount);

        void Step(string id, int x, int y)
        {
            h.El(id).SetVisualOverride(new VisualProps { TranslateX = x, TranslateY = y });
            h.Frame();
            frames++;
            using var full = h.Render();
            AssertSame(full, target.Update(), $"{id} at {x},{y}");
        }
    }

    /// <summary>录制时在视口外的后代，随槽滑进来时必须画出来并能命中，无论移动的是它的哪一层祖先。</summary>
    [Theory]
    [InlineData("track", "")]
    [InlineData("track", "#host { overflow: hidden }")]
    [InlineData("track", "#track { transform: scale(0.5) rotate(8deg) }")]
    [InlineData("outer", "")]
    [InlineData("outer then track", "")]
    [InlineData("track then outer", "")]
    public void Culled_descendants_are_painted_when_a_slot_slides_them_into_view(string moving, string css)
    {
        // 每 50px 一块、共 40 块的轨道，远宽于 200px 的视口
        PipelineHarness Track(string extra)
        {
            var track = new Div { Id = "track" };
            for (int i = 0; i < 40; i++)
                track.Children.Add(new Div { Id = "t" + i, Style = $"left: {i * 50}px; background-color: rgb({i * 37 % 256}, {i * 91 % 256}, {i * 53 % 256})" });
            var h = new PipelineHarness(new Div { Id = "host", Children = { new Div { Id = "outer", Children = { track } }, new Div { Id = "other" } } },
                "div { display: block; position: absolute } #host { width: 200px; height: 160px } #track > div { top: 10px; width: 40px; height: 40px } #other { top: 120px; width: 10px; height: 10px } "
                + css + extra, 200, 160, defaultSheet: false);
            h.Pipeline.BuildLayerTree = false;
            return h;
        }

        var slotted = Track("");
        slotted.Frame();
        slotted.El("outer").SetVisualOverride(new VisualProps { TranslateX = 1 });
        slotted.El("track").SetVisualOverride(new VisualProps { TranslateX = 1 });
        slotted.Frame();
        using var target = new IncrementalTarget(slotted);

        float outer = 1, inner = 1;
        int steps = 0;
        string other = "transparent";
        long before = slotted.Pipeline.PureCompositeFrameCount;
        foreach (string id in moving.Split(" then "))
            for (int i = 0; i < 12; i++, steps++)
            {
                if (id == "outer") outer -= 70;
                else inner -= 70;
                slotted.El(id).SetVisualOverride(new VisualProps { TranslateX = id == "outer" ? outer : inner });
                // 中途插入一次无关的重绘：外层单元复用缓存，不能丢掉「录制时的范围」
                if (i == 5) slotted.El("other").SetStyleOverride("background-color", other = steps > 12 ? "#111" : "#222");
                slotted.Frame();

                var reference = Track($"#other {{ background-color: {other} }}");
                reference.Frame();
                reference.El("outer").SetVisualOverride(new VisualProps { TranslateX = outer });
                reference.El("track").SetVisualOverride(new VisualProps { TranslateX = inner });
                reference.Frame();
                using var expected = reference.Render();
                using var full = slotted.Render();
                AssertSame(expected, full, $"{id} step {i}");
                AssertSame(full, target.Update(), $"partial, {id} step {i}");
                foreach (int x in (int[])[20, 75, 130, 185])
                    Assert.Equal(reference.Pipeline.HitTest(new Point(x, 30))?.Id, slotted.Pipeline.HitTest(new Point(x, 30))?.Id);
            }
        long pure = slotted.Pipeline.PureCompositeFrameCount - before;
        Assert.True(pure >= steps * 2 / 3, $"only {pure} of {steps} frames were composite-only");
    }

    [Fact]
    public void Slot_leaving_a_parent_that_finished_fading_in_stays_on_composite_only_frames()
    {
        var h = Mount("");
        h.El("box").SetStyleOverride("opacity", "0.5");
        h.El("kid").SetVisualOverride(new VisualProps { TranslateX = 1 });
        h.Frame();
        h.El("box").SetStyleOverride("opacity", "1");
        h.Frame();

        long before = h.Pipeline.PureCompositeFrameCount;
        foreach (int x in (int[])[30, 60, 90])
        {
            h.El("kid").SetVisualOverride(new VisualProps { TranslateX = x });
            h.Frame();
        }
        Assert.Equal(before + 3, h.Pipeline.PureCompositeFrameCount);

        var reference = Mount("#kid { transform: translateX(90px) }");
        reference.Frame();
        AssertSame(reference, h);
    }

    static PipelineHarness MountWrapped(string css)
    {
        var kid = new Div { Id = "kid" };
        var h = new PipelineHarness(new Div { Id = "host", Children = { new Div { Id = "box", Children = { new Div { Id = "wrap", Children = { new Div { Id = "mid", Children = { kid } } } } } } } },
            Css + "#wrap, #mid { display: block } " + css, 200, 160, defaultSheet: false);
        h.Pipeline.BuildLayerTree = false;
        return h;
    }

    /// <summary>与窗口一样保留上一帧的像素，只重画管线报告的损伤区域（外扩与 UIHost.ComputeDamage 相同）。</summary>
    sealed class IncrementalTarget : IDisposable
    {
        readonly PipelineHarness _h;
        readonly SoftwareRenderBackend _backend = new() { UseNativeGlyphRasterization = false };
        readonly BitmapRenderTarget _target;

        public IncrementalTarget(PipelineHarness h)
        {
            _h = h;
            _target = (BitmapRenderTarget)_backend.CreateOffscreenTarget(new PixelSize(200, 160), 1);
            Draw(null);
        }

        public Bitmap Update()
        {
            Draw(_h.Pipeline.LastDamage is { } d ? PixelRect.FromLTRB((int)MathF.Floor(d.Left) - 1, (int)MathF.Floor(d.Top) - 1, (int)MathF.Ceiling(d.Right) + 1, (int)MathF.Ceiling(d.Bottom) + 1) : null);
            return _target.Bitmap;
        }

        void Draw(PixelRect? damage) => _target.Render(_h.Pipeline.Frame, new RenderOptions(Color.White, damage, visualSlots: _h.Pipeline.VisualSlots));

        public void Dispose()
        {
            _target.Dispose();
            _backend.Dispose();
        }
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
