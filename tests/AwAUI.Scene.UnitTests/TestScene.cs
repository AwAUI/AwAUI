using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Compositing;

namespace AwAUI.Scene.UnitTests;

/// <summary>测试用的场景搭建与像素比较工具。</summary>
internal static class TestScene
{
    public static DisplayList Fill(Rect rect, Color color)
    {
        using var context = new DrawingContext();
        context.FillRect(rect, new Paint(color));
        return context.Finish();
    }

    /// <summary>把场景压平后用软件后端直接重放，作为逐像素参考。</summary>
    public static Bitmap RenderFlattened(SceneFrame frame, Color clearColor)
    {
        var list = frame.Flatten();
        using var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(frame.ViewportSize, frame.Scale);
        target.Render(list, new RenderOptions(clearColor));
        var copy = new Bitmap(frame.ViewportSize);
        target.Bitmap.CopyTo(copy);
        return copy;
    }

    public static byte[] Composite(SoftwareCompositor compositor, SceneFrame frame, Color clearColor, out CompositorFrameStats stats)
    {
        using var target = new Bitmap(frame.ViewportSize);
        stats = compositor.Composite(frame, target, clearColor);
        return target.ToRgbaUnpremultiplied();
    }

    public static (int differingChannels, int maxDifference) Compare(byte[] expected, byte[] actual)
    {
        int differing = 0;
        int max = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            int difference = Math.Abs(expected[i] - actual[i]);
            if (difference == 0) continue;
            differing++;
            if (difference > max) max = difference;
        }
        return (differing, max);
    }

    public static SceneFrame Frame(long id, LayerNode root) =>
        new(id, new PixelSize(64, 64), 1.0, root);
}
