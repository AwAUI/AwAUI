using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.UI.UnitTests;

public class AnimationTranslationTests
{
    const string Css = """
        #parent { width: 150px; height: 72px; overflow: hidden; }
        #tile { position: absolute; left: 8px; top: 8px; width: 20px; height: 20px; background: red; border-radius: 3px; }
        @keyframes slide { from { transform: translateX(0px) } to { transform: translateX(96px) } }
        .moving { animation: slide 1s linear 2; }
        """;

    sealed class Scene
    {
        public readonly ManualUIClock Clock = new();
        public readonly State<string> Class = new("moving");
        public readonly State<bool> Visible = new(true);
        public readonly PipelineHarness H;
        public readonly List<string> Events = new();
        public RenderPipeline P => H.Pipeline;
        public Element Tile => H.El("tile");

        public Scene(bool slots, string extra = "", bool child = false, VisualBindCallback? bind = null)
        {
            H = new PipelineHarness(new Lambda
            {
                Render = () =>
                {
                    var parent = new Div { Id = "parent" };
                    if (!Visible.Value) return parent;
                    var tile = new Div
                    {
                        Id = "tile", Class = Class.Value, BindVisual = bind,
                        OnAnimationStart = _ => Events.Add("start"),
                        OnAnimationIteration = _ => Events.Add("iteration"),
                        OnAnimationCancel = _ => Events.Add("cancel"),
                        OnAnimationEnd = _ => Events.Add("end"),
                    };
                    if (child) tile.Children.Add(new Div { Style = "width:4px;height:4px;background:blue;" });
                    parent.Children.Add(tile);
                    return parent;
                },
            }, Css + extra, 180, 90, 2, deferMount: true);
            P.BuildLayerTree = false;
            P.ReuseRootDisplayListBuffer = slots;
            H.Root.Clock = Clock;
            H.MountNow();
            Step(0);
        }

        public void Step(int ms)
        {
            Clock.Advance(TimeSpan.FromMilliseconds(ms));
            H.Root.RunFrame();
        }
    }

    static void SamePixels(Scene actual, Scene expected)
    {
        using var a = actual.H.Render();
        using var b = expected.H.Render();
        Assert.True(a.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b.ToRgbaUnpremultiplied()));
    }

    [Fact]
    public void Reading_a_deferred_sample_preserves_earlier_public_snapshots()
    {
        var scene = new Scene(true);
        var reference = new Scene(false);
        var tile = scene.Tile;
        var state = scene.P.GetAnimationState(tile)!;
        scene.Step(250);
        reference.Step(250);
        Assert.NotNull(tile.Render!.PendingTranslation);
        var quarter = tile.ComputedStyle!;
        var animationQuarter = state.CurrentStyle!;
        Assert.Same(quarter, tile.ComputedStyle);
        Assert.True(quarter.IsAnimatedSample);
        Assert.Equal(reference.Tile.ComputedStyle!.Transform, quarter.Transform);
        Assert.Equal(quarter.Transform, animationQuarter.Transform);
        Assert.Null(tile.Render.PendingTranslation);
        var saved = quarter.Transform;
        for (int i = 0; i < 10; i++)
        {
            scene.Step(50);
            reference.Step(50);
            SamePixels(scene, reference);
        }
        Assert.Equal(saved, quarter.Transform);
        Assert.Equal(saved, animationQuarter.Transform);
        Assert.NotEqual(saved, state.CurrentStyle!.Transform);
        Assert.Equal(reference.Tile.ComputedStyle!.Transform, state.CurrentStyle.Transform);
        Assert.Equal(state.CurrentStyle.Transform, tile.ComputedStyle!.Transform);
        scene.Step(1250);
        Assert.False(tile.ComputedStyle!.IsAnimatedSample);
        Assert.True(tile.ComputedStyle.Transform.IsNone);
        Assert.Equal(saved, animationQuarter.Transform);
    }

    [Theory]
    [InlineData("transform:translate(175%,47%);", "transform-origin:13.25% 83.125%; transform-box:content-box; padding:1.5px;")]
    [InlineData("transform:translateX(61.35px);", "transform-origin:85.5px 0px; left:10.75px;")]
    [InlineData("transform:translateY(48.3px);", "transform-origin:0px 0px;top:3.25px;")]
    public void Fractional_translation_survives_mask_rotation_and_matches_full_matrix(string to, string style)
    {
        string from = to[..to.IndexOf('(')] + (to.StartsWith("transform:translate(", StringComparison.Ordinal) ? "(0%,0%);" : "(0px);");
        string css = "#tile {" + style + "} @keyframes slide {from{" + from + "}to{" + to + "}}";
        var scene = new Scene(true, css);
        var reference = new Scene(false, css);
        using var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(PixelSize.FromSize(scene.P.Viewport, 2), 2);
        var retained = scene.P.Frame;
        for (int frame = 0; frame < 64; frame++)
        {
            scene.Step(17);
            reference.Step(17);
            Assert.Same(retained, scene.P.Frame);
            var box = scene.Tile.Render!;
            Assert.Equal(reference.Tile.Render!.Transform, box.Transform);
            Assert.Equal(reference.Tile.Render.Ink, box.Ink);
            Assert.Equal(reference.P.LastDamage, scene.P.LastDamage);
            target.Render(scene.P.Frame, new RenderOptions(Color.White, visualSlots: scene.P.VisualSlots));
            using var expected = reference.H.Render();
            Assert.True(expected.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(target.Bitmap.ToRgbaUnpremultiplied()), $"frame {frame}");
        }
    }

    [Fact]
    public void Scroll_anchor_and_ink_scans_do_not_materialize_translated_tiles()
    {
        const int count = 96;
        var parent = new Div { Id = "list", Style = "width:400px;height:240px;overflow:auto;" };
        for (int i = 0; i < count; i++)
            parent.Children.Add(new Div { Id = $"t{i}", Class = "moving", Style = $"position:absolute;left:{i%12*24}px;top:{i/12*24}px;width:18px;height:18px;background:red;border-radius:3px;" });
        var h = new PipelineHarness(parent, Css, deferMount: true);
        var clock = new ManualUIClock();
        h.Root.Clock = clock;
        h.Pipeline.BuildLayerTree = false;
        h.Pipeline.ReuseRootDisplayListBuffer = true;
        h.MountNow();
        h.Root.RunFrame();
        var frame = h.Pipeline.Frame;
        Assert.InRange(frame.CommandCount, count * 3, count * 3 + 16);
        for (int i = 0; i < 25; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(17));
            h.Root.RunFrame();
            Assert.Same(frame, h.Pipeline.Frame);
        }
        for (int i = 0; i < count; i++) Assert.NotNull(h.El($"t{i}").Render!.PendingTranslation);
        Assert.NotNull(h.El("t1").ComputedStyle);
        Assert.Null(h.El("t1").Render!.PendingTranslation);
        Assert.NotNull(h.El("t2").Render!.PendingTranslation);
    }

    [Theory]
    [InlineData("#tile { background:rgba(20,40,60,.42);border-radius:6px;left:8.5px; }")]
    [InlineData("#tile { border:2px solid green; padding:3px; transform-box:content-box; } @keyframes slide {from{transform:translateY(0%)}to{transform:translateY(100%)}}")]
    [InlineData("#tile { box-shadow: 3px 1px 2px #444; }")]
    [InlineData("@keyframes slide {from{transform:translateX(0px)}50%{transform:translateX(15px)}to{transform:rotate(55deg)}}")]
    [InlineData("@keyframes slide {from{transform:translateX(0px);opacity:1}to{transform:translateX(30px);opacity:0.4}}")]
    public void Direct_and_fallback_paint_match_after_repeated_samples(string css)
    {
        var scene = new Scene(true, css);
        var reference = new Scene(false, css);
        foreach (int ms in new[] { 13, 230, 257, 17, 330, 153, 77, 923 })
        {
            scene.Step(ms);
            reference.Step(ms);
            SamePixels(scene, reference);
            Assert.Equal(reference.Tile.ComputedStyle!.Transform, scene.Tile.ComputedStyle!.Transform);
            Assert.Equal(reference.Tile.ComputedStyle.Opacity, scene.Tile.ComputedStyle.Opacity);
        }
        Assert.Equal(reference.Events, scene.Events);
    }

    [Theory]
    [InlineData("")]
    [InlineData("@keyframes slide { from {transform:translateX(0%)} to {transform:translateX(480%)} }")]
    [InlineData("@keyframes slide { from {transform:translate(0px,0px)} to {transform:translate(96px,40px)} }")]
    public void Retained_translation_matches_full_raster_damage_and_hits(string css)
    {
        var scene = new Scene(true, css);
        var reference = new Scene(false, css);
        var p = scene.P;
        using var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(PixelSize.FromSize(p.Viewport, 2), 2);
        target.Render(p.Frame, new RenderOptions(Color.White, visualSlots: p.VisualSlots));
        var style = scene.Tile.ComputedStyle!;
        Assert.NotEqual(0u, scene.Tile.Render!.TranslationSlot);
        Assert.Equal(0u, reference.Tile.Render!.TranslationSlot);
        foreach (int ms in new[] { 17, 483, 499, 1, 123, 377 })
        {
            var previous = p.Frame;
            long version = p.FrameVersion;
            scene.Step(ms);
            reference.Step(ms);
            Assert.Same(previous, p.Frame);
            Assert.Equal(version + 1, p.FrameVersion);
            Assert.False(p.LastFramePureComposite);
            Assert.False(p.LastTimings.LayoutRan);
            Assert.Equal(0, p.LastTimings.RecordedElements);
            Assert.Equal(0, p.LastTimings.ReusedElements);
            Assert.True(p.LastDamage is { IsEmpty: false });
            var d = p.LastDamage!.Value;
            int x = Math.Max(0, (int)Math.Floor(d.Left * 2) - 1), y = Math.Max(0, (int)Math.Floor(d.Top * 2) - 1);
            var damage = new PixelRect(x, y, (int)Math.Ceiling(d.Right * 2) + 1 - x, (int)Math.Ceiling(d.Bottom * 2) + 1 - y);
            target.Render(p.Frame, new RenderOptions(Color.White, damage, visualSlots: p.VisualSlots));
            using var expected = reference.H.Render();
            Assert.True(target.Bitmap.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(expected.ToRgbaUnpremultiplied()), $"step {ms}");
            for (int i = 0; i < 150; i += 5)
            for (int j = 0; j < 72; j += 5)
                Assert.Equal(reference.P.HitTest(new Point(i, j))?.Id, p.HitTest(new Point(i, j))?.Id);
        }
        Assert.NotSame(style, scene.Tile.ComputedStyle);
        Assert.NotEqual("tile", p.HitTest(new Point(12, 12))?.Id);
        scene.Step(500);
        reference.Step(500);
        SamePixels(scene, reference);
        Assert.Equal(new[] { "start", "iteration", "end" }, scene.Events);
        Assert.Equal(0u, scene.Tile.Render!.TranslationSlot);
        Assert.Equal("tile", p.HitTest(new Point(12, 12))?.Id);
    }

    [Theory]
    [InlineData("#tile { opacity: .5; }")]
    [InlineData("#parent { opacity: .5; }")]
    [InlineData("#tile { filter: blur(1px); }")]
    [InlineData("#tile { transform-style: preserve-3d; }")]
    [InlineData("@keyframes slide { from { transform:rotate(0deg) } to { transform:rotate(80deg) } }")]
    [InlineData("", true)]
    public void Unsupported_effects_and_subtrees_use_regular_paint(string css, bool child = false)
    {
        var scene = new Scene(true, css, child);
        var reference = new Scene(false, css, child);
        scene.Step(250);
        reference.Step(250);
        Assert.Equal(0u, scene.Tile.Render!.TranslationSlot);
        SamePixels(scene, reference);
    }

    [Fact]
    public void Visual_override_and_css_translation_are_each_applied_once()
    {
        var x = new State<float>(6);
        VisualBindCallback bind = (ref VisualProps props) => props.TranslateX = x.Value;
        var scene = new Scene(true, bind: bind);
        x.Value = 12;
        scene.Step(500);
        Assert.Equal(0u, scene.Tile.Render!.TranslationSlot);
        Assert.NotEqual(0u, scene.Tile.Render.VisualSlotId);
        Assert.Equal("tile", scene.P.HitTest(new Point(71, 15))?.Id);
        using var bitmap = scene.H.Render();
        ColorAssert.Near(Color.Parse("#ff0000"), bitmap.GetPixel(144, 32));
        ColorAssert.Near(Color.White, bitmap.GetPixel(120, 32));
    }

    [Fact]
    public void Cancel_detach_and_reattach_invalidate_old_generations()
    {
        var scene = new Scene(true);
        var slots = scene.P.VisualSlots;
        uint first = scene.Tile.Render!.TranslationSlot;
        uint generation = slots.GetRef(first).Generation;
        scene.Step(250);
        scene.Class.Value = "";
        scene.Step(0);
        Assert.Contains("cancel", scene.Events);
        Assert.False(slots.TryGet(first, generation, out _));
        scene.Class.Value = "moving";
        scene.Step(0);
        Assert.Equal(first, scene.Tile.Render!.TranslationSlot);
        generation = slots.GetRef(first).Generation;
        scene.Visible.Value = false;
        scene.Step(0);
        Assert.False(slots.TryGet(first, generation, out _));
        scene.Visible.Value = true;
        scene.Step(0);
        Assert.Equal(first, scene.Tile.Render!.TranslationSlot);
        Assert.False(slots.TryGet(first, generation, out _));
    }

    [Fact]
    public void Entering_viewport_and_simultaneous_restyle_rebuild_the_list()
    {
        const string css = "#tile {left:-50px;} #tile.changed {background:blue;}";
        var scene = new Scene(true, css);
        var reference = new Scene(false, css);
        foreach (int ms in new[] { 600, 100, 100 })
        {
            var previous = scene.P.Frame;
            scene.Step(ms);
            reference.Step(ms);
            SamePixels(scene, reference);
            if (ms == 600) Assert.NotSame(previous, scene.P.Frame);
        }
        var frame = scene.P.Frame;
        scene.Class.Value = reference.Class.Value = "moving changed";
        scene.Step(10);
        reference.Step(10);
        Assert.NotSame(frame, scene.P.Frame);
        SamePixels(scene, reference);
    }
}
