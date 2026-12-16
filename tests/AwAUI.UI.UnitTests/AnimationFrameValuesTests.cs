using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.UI.UnitTests;

public class AnimationFrameValuesTests
{
    const string Css = """
        @keyframes pulse {
            from { opacity: .2; transform: translateX(0px) scale(1); background-color: red; width: 10px }
            50% { opacity: .6; transform: translateX(50px) scale(1.1); background-color: orange; width: 20px }
            to { opacity: 1; transform: translateX(100px) scale(1.2); background-color: blue; width: 30px }
        }
        .tile { animation: pulse 1s linear infinite; height: 8px; position: absolute }
        """;

    sealed class Scene
    {
        public readonly ManualUIClock Clock = new();
        public readonly PipelineHarness H;
        public RenderPipeline Pipeline => H.Pipeline;
        public Element Tile => H.El("tile0");
        public int Iterations;

        public Scene(int count, bool stagger, bool reuse, bool listen = false, string extra = "")
        {
            var top = new Div { Style = "position: relative; width: 800px; height: 240px" };
            if (listen) top.OnAnimationIteration = _ => Iterations++;
            for (int i = 0; i < count; i++)
            {
                var delay = stagger ? $"animation-delay: -{i}ms;" : "";
                top.Children.Add(new Div
                {
                    Class = "tile", Id = $"tile{i}",
                    Style = $"left: {i % 20 * 34}px; top: {i / 20 * 22 + 6}px; {delay}",
                });
            }
            H = new PipelineHarness(top, Css + extra, 800, 240, deferMount: true);
            Pipeline.BuildLayerTree = false;
            Pipeline.ReuseRootDisplayListBuffer = reuse;
            H.Root.Clock = Clock;
            H.MountNow();
            H.Root.RunFrame();
        }

        public void Step(TimeSpan elapsed)
        {
            Clock.Advance(elapsed);
            H.Root.RunFrame();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_hundred_tiles_run_layout_paint_and_raster_without_frame_allocations(bool stagger)
    {
        var scene = new Scene(200, stagger, reuse: true);
        var p = scene.Pipeline;
        // 同线程测完整软件重放；并行线程池的调度开销不由本测试的分配计数器覆盖。
        using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(800, 240), 1);
        var options = new RenderOptions(Color.White, visualSlots: p.VisualSlots);
        var dt = TimeSpan.FromTicks(166667);
        const int warmup = 96, frames = 72;
        int layouts = 0, paints = 0;
        long maxAllocated = 0;
        for (int i = -warmup; i < frames; i++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            scene.Step(dt);
            target.Render(p.Frame, options);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            if (i < 0) continue;
            maxAllocated = Math.Max(maxAllocated, allocated);
            if (p.LastTimings.LayoutRan) layouts++;
            if (p.LastTimings.Repainted) paints++;
        }
        Assert.Equal(200, p.AnimatedElementCount);
        Assert.Equal(frames, layouts);
        Assert.Equal(frames, paints);
        Assert.True(p.Frame.CommandCount >= 200);
        Assert.Equal(0, maxAllocated);
    }

    [Fact]
    public void Deferred_frames_match_full_styles_for_pixels_hits_snapshots_and_bubbling()
    {
        var scene = new Scene(2, true, true, listen: true);
        var reference = new Scene(2, true, false, listen: true);
        var tile = scene.Tile;
        scene.Step(TimeSpan.FromMilliseconds(250));
        reference.Step(TimeSpan.FromMilliseconds(250));
        Assert.NotNull(tile.Render!.AnimatedLeaf);
        var quarter = tile.ComputedStyle!;
        var saved = reference.Tile.ComputedStyle!;
        Assert.Same(quarter, tile.ComputedStyle);
        Assert.Equal(quarter.Width, scene.Pipeline.GetAnimationState(tile)!.CurrentStyle!.Width);
        foreach (int dt in new[] { 137, 113, 250, 250, 17 })
        {
            scene.Step(TimeSpan.FromMilliseconds(dt));
            reference.Step(TimeSpan.FromMilliseconds(dt));
            Assert.Equal(reference.H.Box("tile0"), scene.H.Box("tile0"));
            using var a = scene.H.Render();
            using var b = reference.H.Render();
            Assert.True(a.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b.ToRgbaUnpremultiplied()));
            for (int x = 0; x < 160; x++)
            {
                var point = new Point(x, 10);
                Assert.Equal(reference.Pipeline.HitTest(point)?.Id, scene.Pipeline.HitTest(point)?.Id);
            }
        }
        Assert.Equal(2, scene.Iterations);
        Assert.Equal(reference.Iterations, scene.Iterations);
        Assert.Equal(saved.Width, quarter.Width);
        Assert.Equal(saved.Opacity, quarter.Opacity);
        Assert.Equal(saved.Transform, quarter.Transform);
        Assert.Equal(saved.BackgroundColor, quarter.BackgroundColor);
        Assert.NotEqual(quarter.Width, tile.ComputedStyle!.Width);
    }

    [Fact]
    public void Finishing_animation_restores_static_layout_and_color()
    {
        const string extra = ".tile { animation-iteration-count: 1; width: 42px; background-color: lime }";
        var scene = new Scene(1, false, true, extra: extra);
        var reference = new Scene(1, false, false, extra: extra);
        foreach (int dt in new[] { 325, 500, 175 })
        {
            scene.Step(TimeSpan.FromMilliseconds(dt));
            reference.Step(TimeSpan.FromMilliseconds(dt));
            Assert.Equal(reference.H.Box("tile0"), scene.H.Box("tile0"));
            using var a = scene.H.Render();
            using var b = reference.H.Render();
            Assert.True(a.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b.ToRgbaUnpremultiplied()));
        }
        Assert.Null(scene.Tile.Render!.AnimatedLeaf);
        Assert.Equal(42f, scene.Tile.BoundingRect.Width);
    }

    [Fact]
    public void Resizing_a_flex_leaf_moves_its_sibling_and_restyles_cleanly()
    {
        var clock = new ManualUIClock();
        var running = new State<bool>(true);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Style = "display:flex; flex-direction:row; width:300px; height:50px",
                Children =
                {
                    new Div { Id = "a", Class = running.Value ? "tile" : "", Style = "position:relative; width:40px; height:10px" },
                    new Div { Id = "b", Style = "width:20px;height:10px" },
                },
            },
        }, Css, 300, 50, deferMount: true);
        h.Pipeline.ReuseRootDisplayListBuffer = true;
        h.Pipeline.BuildLayerTree = false;
        h.Root.Clock = clock;
        h.MountNow();
        h.Root.RunFrame();
        clock.Advance(TimeSpan.FromMilliseconds(250));
        h.Root.RunFrame();
        Assert.NotNull(h.El("a").Render!.AnimatedLeaf);
        Assert.Equal(15f, h.Box("b").X);
        h.Pipeline.SetViewport(new Size(320, 50), 2);
        clock.Advance(TimeSpan.FromMilliseconds(250));
        h.Root.RunFrame();
        Assert.Equal(20f, h.Box("b").X);
        running.Value = false;
        h.Root.RunFrame();
        Assert.Equal(40f, h.Box("b").X);
        Assert.Null(h.El("a").Render!.AnimatedLeaf);
    }
}
