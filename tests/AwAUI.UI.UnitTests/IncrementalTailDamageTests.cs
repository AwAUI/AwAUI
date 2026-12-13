using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.UI.UnitTests;

public class IncrementalTailDamageTests
{
    const string Css = "#view { width:240px; height:200px; overflow:auto; } " +
        "#body { display:block; width:200px; font-size:10px; line-height:12px; white-space:normal; }";

    static PipelineHarness Make(State<string> text, float scale) => new(new Lambda
    {
        Render = () => new Div
        {
            Id = "view",
            Children = [new Text(text.Value) { Id = "body" }],
        },
    }, Css, width: 240, height: 200, scale: scale);

    static void End(PipelineHarness h)
    {
        h.El("view").ScrollController!.JumpTo(0, 100000);
        h.Frame();
    }

    static byte[] Fresh(string text, float scale)
    {
        var reference = Make(new State<string>(text), scale);
        End(reference);
        using var image = reference.Render();
        return image.ToRgbaUnpremultiplied();
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void Offscreen_edit_then_visible_edit_matches_fresh_pixels(float scale)
    {
        string prefix = string.Concat(Enumerable.Repeat("文档 test ", 200));
        var state = new State<string>(prefix + "A");
        var h = Make(state, scale);
        h.Frame();
        var original = h.El("body").Render!.Paragraph!.Layout;
        state.Value = prefix + "AB C";
        h.Frame();
        Assert.Same(original, h.El("body").Render!.Paragraph!.Layout);
        Assert.Equal(Rect.Empty, h.Pipeline.LastDamage);
        End(h);
        using var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(PixelSize.FromSize(h.Pipeline.Viewport, scale), scale);
        target.Render(h.Pipeline.Frame, new RenderOptions(Color.White));
        byte[] before = target.Bitmap.ToRgbaUnpremultiplied();
        Assert.True(before.AsSpan().SequenceEqual(Fresh(state.Value, scale)));
        state.Value = prefix + "ABXC";
        h.Frame();
        var d = Assert.IsType<Rect>(h.Pipeline.LastDamage);
        Assert.True(d.Top > 0 && d.Height > 0 && d.Height < 150, d.ToString());
        int top = (int)Math.Floor(d.Top * scale);
        var damage = new PixelRect(0, top, (int)(240 * scale), (int)Math.Ceiling(d.Bottom * scale) - top);
        target.Render(h.Pipeline.Frame, new RenderOptions(Color.White, damage));
        var after = target.Bitmap.ToRgbaUnpremultiplied();
        Assert.False(before.AsSpan().SequenceEqual(after));
        Assert.True(after.AsSpan().SequenceEqual(Fresh(state.Value, scale)));
    }

    [Fact]
    public void A_change_at_the_head_does_not_reuse_the_previous_tail_damage()
    {
        string prefix = string.Concat(Enumerable.Repeat("test 文字 ", 100));
        var text = new State<string>(prefix + "A");
        var h = Make(text, 1);
        text.Value = prefix + "B";
        h.Frame();
        Assert.Equal(Rect.Empty, h.Pipeline.LastDamage);
        text.Value = "start " + text.Value;
        h.Frame();
        Assert.NotEqual(Rect.Empty, h.Pipeline.LastDamage);
        using var actual = h.Render();
        using var expected = Make(text, 1).Render();
        Assert.True(actual.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(expected.ToRgbaUnpremultiplied()));
    }
}
