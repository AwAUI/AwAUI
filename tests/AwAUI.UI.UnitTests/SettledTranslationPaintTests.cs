using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.UI;

namespace AwAUI.UI.UnitTests;

public class SettledTranslationPaintTests
{
    const string Css = """
        #root { width: 120px; height: 80px; }
        #overlay { position: absolute; left: 0; top: 0; width: 120px; height: 80px; z-index: 5; background: #1d1d1d; }
        #panel { width: 120px; height: 80px; overflow: hidden; animation: rise 80ms linear; }
        #thumb { width: 20px; height: 20px; margin: 10px; background: #ffffff; transform: translateX(20px); }
        #tick { position: absolute; left: 0; top: 70px; width: 8px; height: 8px; background: #333333; }
        @keyframes rise { from { transform: translateY(16px); } to { transform: translateY(0); } }
        """;

    [Fact]
    public void Settled_translate_stays_painted_after_the_cached_frame_is_reused()
    {
        var panel = new Div
        {
            Id = "panel",
            Children =
            [
                new Div { Id = "thumb" },
            ],
        };
        var overlay = new Div { Id = "overlay", Children = [panel] };
        var root = new Div
        {
            Id = "root",
            Children =
            [
                overlay,
                new Div { Id = "tick" },
            ],
        };
        var harness = new PipelineHarness(root, Css, 120, 80, 1, deferMount: true);
        var clock = new ManualUIClock();
        harness.Root.Clock = clock;
        harness.Pipeline.BuildLayerTree = false;
        harness.Pipeline.ReuseRootDisplayListBuffer = true;
        harness.MountNow();
        harness.Root.RunFrame();

        clock.Advance(TimeSpan.FromMilliseconds(120));
        harness.Root.RunFrame();
        harness.Root.RunFrame();

        harness.El("overlay").MarkDirty(ElementDirtyFlags.Paint);
        harness.Root.RunFrame();
        using var recorded = harness.Render(Color.Parse("#1d1d1d"));

        harness.El("tick").MarkDirty(ElementDirtyFlags.Paint);
        harness.Root.RunFrame();
        using var reused = harness.Render(Color.Parse("#1d1d1d"));

        harness.El("tick").MarkDirty(ElementDirtyFlags.Paint);
        harness.Root.RunFrame();
        using var reusedAgain = harness.Render(Color.Parse("#1d1d1d"));

        // The thumb is 20px wide at x=10, then translated by 20px, so its center lands near x=40.
        AssertThumbOnRight(recorded);
        AssertThumbOnRight(reused);
        AssertThumbOnRight(reusedAgain);
        Assert.NotEqual(0u, harness.El("thumb").Render!.TranslationSlot);
        Assert.True(harness.El("thumb").ComputedStyle!.IsAnimatedSample);
    }

    static void AssertThumbOnRight(Bitmap bitmap)
    {
        ColorAssert.Near(Color.Parse("#ffffff"), bitmap.GetPixel(40, 20));
        ColorAssert.Near(Color.Parse("#1d1d1d"), bitmap.GetPixel(16, 20));
    }
}
