using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Render.Gpu;
using AwAUI.Render.Raster;
using AwAUI.RenderTests;
using AwAUI.Rhi.D3D11;

namespace AwAUI.Rhi.D3D11.Tests;

public class ScrollReuseTests
{
    [D3D11Theory]
    [InlineData("bold")]
    [InlineData("nested")]
    [InlineData("path")]
    public void Lcd_bold_and_mask_clipped_text_match_software(string scenario)
    {
        // 合成粗体与蒙版裁剪（嵌套圆角、任意路径）里的文字都走双源混合，像素与软件后端一致。
        var size = new PixelSize(160, 48);
        var dc = new DrawingContext();
        if (scenario == "nested")
        {
            dc.ClipRoundRect(new RoundRect(new Rect(7, 12, 90, 15), 7));
            dc.ClipRoundRect(new RoundRect(new Rect(12, 10, 72, 16), 7));
        }
        else if (scenario == "path")
        {
            var path = new PathBuilder();
            path.MoveTo(new Point(8, 26));
            path.LineTo(new Point(40, 8));
            path.LineTo(new Point(96, 27));
            path.Close();
            dc.ClipPath(path.ToPath());
        }
        dc.DrawGlyphRun(TextScenes.Run("Hamburg 0123", 13, scenario == "bold" ? GlyphRunFlags.SyntheticBold : GlyphRunFlags.None),
            new Point(6.25f, 24), Color.FromRgb(22, 64, 158));
        var list = dc.Finish();

        using var backend = new GpuRenderBackend(D3D11Device.Create());
        using var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(size, 1);
        var actual = new byte[160 * 48 * 4];
        byte[] Gpu(LcdPixelGeometry geometry)
        {
            target.LcdPixelGeometry = geometry;
            target.Render(list, new RenderOptions(Color.White));
            target.ReadPixels(new PixelRect(0, 0, 160, 48), actual, PixelFormat.Rgba8888);
            return (byte[])actual.Clone();
        }

        var gray = Gpu(LcdPixelGeometry.Unknown);
        foreach (var geometry in new[] { LcdPixelGeometry.Rgb, LcdPixelGeometry.Bgr })
        {
            using var software = new Bitmap(size, PixelFormat.Rgba8888);
            new RasterContext { MaxThreads = 1 }.Render(list, software, 1, new RenderOptions(Color.White), geometry);
            var expected = software.ToRgbaUnpremultiplied();
            var lcd = Gpu(geometry);
            Assert.NotEqual(gray, lcd);
            for (int i = 0; i < lcd.Length; i++) Assert.InRange(lcd[i] - expected[i], -2, 2);
        }
    }

    [D3D11Fact]
    public void Scrolled_lcd_text_matches_a_full_render()
    {
        // 滚动时旧像素被搬移，只重画新露出的条带；条带里的文字也要用 LCD，否则一屏文字会混用两种抗锯齿。
        using var backend = new GpuRenderBackend(D3D11Device.Create());
        var size = new PixelSize(160, 120);
        var full = new PixelRect(0, 0, 160, 120);
        using var target = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(size, 1);
        using var reference = (GpuOffscreenRenderTarget)backend.CreateOffscreenTarget(size, 1);
        target.LcdPixelGeometry = reference.LcdPixelGeometry = LcdPixelGeometry.Rgb;
        var run = TextScenes.Run("Hamburg 0123", 13);
        var actual = new byte[160 * 120 * 4];
        var expected = new byte[actual.Length];
        int old = 0;
        foreach (int offset in new[] { 0, 16, 32, 16, 0 })
        {
            var dc = new DrawingContext();
            for (int i = 0; i < 12; i++) dc.DrawGlyphRun(run, new Point(6.25f, 14 + i * 16 - offset), Color.Black);
            var list = dc.Finish();
            int dy = old - offset;
            if (dy == 0) target.Render(list, new RenderOptions(Color.White));
            else
            {
                var src = new PixelRect(0, Math.Max(-dy, 0), 160, 120 - Math.Abs(dy));
                var strip = new PixelRect(0, dy > 0 ? 0 : 120 + dy, 160, Math.Abs(dy));
                target.Render(list, new RenderOptions(Color.White, full, new FramebufferShift(src, 0, dy), new[] { strip }));
            }
            reference.Render(list, new RenderOptions(Color.White));
            target.ReadPixels(full, actual, PixelFormat.Rgba8888);
            reference.ReadPixels(full, expected, PixelFormat.Rgba8888);
            Assert.Contains(Enumerable.Range(0, 160 * 120), p => expected[p * 4] != expected[p * 4 + 2]);
            Assert.Equal(expected, actual);
            old = offset;
        }
    }

    [D3D11Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    public void Shift_and_scrollbar_match_full_render_in_both_directions(double scale)
    {
        using var backend = new GpuRenderBackend(D3D11Device.Create());
        var size = new PixelSize(160, 120);
        var full = new PixelRect(0, 0, 160, 120);
        using var target = backend.CreateOffscreenTarget(size, scale);
        using var reference = backend.CreateOffscreenTarget(size, scale);
        var actual = new byte[160 * 120 * 4];
        var expected = new byte[actual.Length];
        int old = 0;
        foreach (int offset in new[] { 0, 8, 16, 8, 0 })
        {
            var dc = new DrawingContext();
            for (int i = 0; i < 24; i++)
                dc.FillRect(new Rect(0, i * 8 - offset, 96, 4), Color.FromRgba((byte)(i * 10), 80, 200, 255));
            dc.FillRect(new Rect((float)(152 / scale), 8 + offset, 4, 20), Color.Black);
            var list = dc.Finish();
            int dy = (int)((old - offset) * scale);
            if (dy == 0) target.Render(list, new RenderOptions(Color.White));
            else
            {
                var src = new PixelRect(0, Math.Max(-dy, 0), 150, 120 - Math.Abs(dy));
                var strip = new PixelRect(0, dy > 0 ? 0 : 120 + dy, 150, Math.Abs(dy));
                var bar = new PixelRect(150, 0, 10, 120);
                target.Render(list, new RenderOptions(Color.White, full, new FramebufferShift(src, 0, dy), new[] { strip, bar }));
            }
            reference.Render(list, new RenderOptions(Color.White));
            target.ReadPixels(full, actual, PixelFormat.Rgba8888);
            reference.ReadPixels(full, expected, PixelFormat.Rgba8888);
            Assert.Equal(expected, actual);
            old = offset;
        }
    }
}
