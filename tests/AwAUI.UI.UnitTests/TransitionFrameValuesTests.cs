namespace AwAUI.UI.UnitTests;

public class TransitionFrameValuesTests
{
    [Fact]
    public void Leaf_transition_preserves_pixels_hits_events_and_returns_to_normal_styles()
    {
        const string css = "#tile{width:30px;height:20px;background:red;opacity:.25;transform:translateX(2px);" +
            "transition:opacity 500ms linear,transform 1s linear}#tile.on{opacity:.9;transform:translateX(42px)}";
        var on = new State<bool>(false);
        var clock = new ManualUIClock();
        PipelineHarness Create(bool reuse, List<string> events)
        {
            var h = new PipelineHarness(new Lambda
            {
                Render = () => new Div { Children = { new Div { Id = "tile", Class = on.Value ? "on" : "",
                    OnTransitionEnd = e => events.Add(e.PropertyName) } } },
            }, css, 130, 80, deferMount: true);
            h.Pipeline.BuildLayerTree = false;
            h.Pipeline.ReuseRootDisplayListBuffer = reuse;
            h.Root.Clock = clock;
            h.MountNow();
            h.Root.RunFrame();
            return h;
        }
        var events = new List<string>();
        var expected = new List<string>();
        var scene = Create(true, events);
        var reference = Create(false, expected);
        on.Value = true;
        scene.Root.RunFrame();
        reference.Root.RunFrame();
        foreach (int ms in new[] { 250, 250, 250, 250 })
        {
            clock.Advance(TimeSpan.FromMilliseconds(ms));
            scene.Root.RunFrame();
            reference.Root.RunFrame();
            if (events.Count == 0) Assert.NotNull(scene.El("tile").Render!.AnimatedLeaf);
            using var a = scene.Render();
            using var b = reference.Render();
            Assert.True(a.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(b.ToRgbaUnpremultiplied()));
            for (int x = 0; x < 100; x++)
                Assert.Equal(reference.Pipeline.HitTest(new Point(x, 10))?.Id, scene.Pipeline.HitTest(new Point(x, 10))?.Id);
            Assert.Equal(expected, events);
        }
        Assert.Equal(new[] { "opacity", "transform" }, events);
        Assert.Null(scene.El("tile").Render!.AnimatedLeaf);
        Assert.Equal(0, scene.Pipeline.AnimatedElementCount);
    }
}
