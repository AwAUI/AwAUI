using AwAUI.Graphics;

namespace AwAUI.UI.UnitTests;

/// <summary>PaintSurface 替换元素：固有尺寸、内容裁剪与 same-delegate 重建时的重绘失效。</summary>
public sealed class PaintSurfaceTests
{
    [Fact]
    public void PaintSurface_uses_intrinsic_size_and_clips_custom_painting_to_the_content_box()
    {
        var blue = Color.FromRgb(0, 0, 255);
        var h = new PipelineHarness(new PaintSurface
        {
            Id = "paint",
            Width = 10,
            Height = 10,
            Draw = (dc, box) => dc.FillRect(new Rect(box.X - 20, box.Y - 20, box.Width + 40, box.Height + 40), blue),
        });

        Assert.Equal(new Size(10, 10), h.Box("paint").Size);
        using var bmp = h.Render();
        Assert.True(bmp.GetPixel(5, 5).B > 0.9f);
        var outside = bmp.GetPixel(20, 5);
        ColorAssert.Near(Color.White, outside);
    }

    [Fact]
    public void PaintSurface_rebuild_invalidates_paint_even_when_the_draw_delegate_is_reused()
    {
        var color = new State<Color>(Color.FromRgb(255, 0, 0));
        Action<DrawingContext, Rect> draw = (dc, box) => dc.FillRect(box, color.Value);
        var h = new PipelineHarness(new Lambda
        {
            Render = () =>
            {
                _ = color.Value;
                return new PaintSurface { Width = 10, Height = 10, Draw = draw };
            },
        });

        using (var first = h.Render())
            Assert.True(first.GetPixel(5, 5).R > 0.9f && first.GetPixel(5, 5).B < 0.1f);

        color.Value = Color.FromRgb(0, 0, 255);
        h.Frame();

        using var second = h.Render();
        Assert.True(second.GetPixel(5, 5).B > 0.9f && second.GetPixel(5, 5).R < 0.1f);
    }
}
