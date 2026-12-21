using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Raster;

namespace AwAUI.RenderTests;

/// <summary>
/// 路径裁剪遮罩在帧间复用（RasterContext 的帧内遮罩池）：上一帧较大、形状不同的遮罩数组被下一帧复用时，
/// 旧覆盖率不能残留——同一上下文连续渲染的结果必须与全新上下文逐字节相同。
/// </summary>
public sealed class ClipPathMaskReuseTests
{
    static DisplayList Scene(VectorPath clip, Color color)
    {
        var dc = new DrawingContext();
        dc.Save();
        dc.ClipPath(clip);
        dc.FillRect(new Rect(0, 0, 160, 120), color);
        dc.Restore();
        // 第二个、尺寸不同的路径裁剪：同一帧内占用池中的另一个数组
        dc.Save();
        dc.ClipPath(VectorPath.FromEllipse(new Rect(100, 70, 50, 40)));
        dc.FillRect(new Rect(90, 60, 70, 60), Color.FromRgb(20, 120, 40));
        dc.Restore();
        return dc.Finish();
    }

    static byte[] RenderFresh(DisplayList list, double scale)
    {
        var ctx = new RasterContext();
        using var bitmap = new Bitmap(new PixelSize((int)(160 * scale), (int)(120 * scale)));
        ctx.Render(list, bitmap, scale, new RenderOptions(Color.White));
        return bitmap.ToRgbaUnpremultiplied();
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    public void Reused_path_clip_masks_leave_no_coverage_from_the_previous_frame(double scale)
    {
        var big = Scene(VectorPath.FromEllipse(new Rect(2, 2, 156, 116)), Color.FromRgb(200, 30, 30));
        var small = Scene(VectorPath.FromEllipse(new Rect(30, 20, 40, 30)), Color.FromRgb(30, 30, 200));
        var expected = RenderFresh(small, scale);

        var ctx = new RasterContext();
        using var bitmap = new Bitmap(new PixelSize((int)(160 * scale), (int)(120 * scale)));
        for (int frame = 0; frame < 3; frame++)
        {
            ctx.Render(big, bitmap, scale, new RenderOptions(Color.White));
            ctx.Render(small, bitmap, scale, new RenderOptions(Color.White));
            Assert.Equal(expected, bitmap.ToRgbaUnpremultiplied());
        }
    }
}
