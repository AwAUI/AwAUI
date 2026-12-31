using System;
using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>
/// Metal GPU 后端的 <see cref="DrawingContext.DrawVertices"/>（<see cref="AwAUI.Render.Rhi.GpuPipelineKind.TriangleMesh"/>，#324）
/// 与软件后端的像素级一致性测试。
/// </summary>
public class GpuVerticesTests
{
    static unsafe Bitmap Read(RenderTarget target)
    {
        var size = target.PixelSize;
        var bmp = new Bitmap(size, PixelFormat.Rgba8888);
        target.ReadPixels(new PixelRect(0, 0, size.Width, size.Height),
            new Span<byte>((void*)bmp.Address, bmp.RowBytes * size.Height),
            PixelFormat.Rgba8888);
        return bmp;
    }

    static Bitmap RenderSoftware(DisplayList list, int w, int h, Color clear)
    {
        using var sw = new SoftwareRenderBackend();
        using var target = sw.CreateOffscreenTarget(new PixelSize(w, h), 1f);
        target.Render(list, new RenderOptions(clear));
        return Read(target);
    }

    static Bitmap MakeQuadrantTexture()
    {
        var rgba = new byte[4 * 4 * 4];
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int o = (y * 4 + x) * 4;
                bool right = x >= 2;
                bool bottom = y >= 2;
                if (!right && !bottom) { rgba[o] = 255; rgba[o + 3] = 255; }
                else if (right && !bottom) { rgba[o + 1] = 255; rgba[o + 3] = 255; }
                else if (!right && bottom) { rgba[o + 2] = 255; rgba[o + 3] = 255; }
                else { rgba[o] = 255; rgba[o + 1] = 255; rgba[o + 3] = 255; }
            }
        }
        return Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(4, 4));
    }

    static void AssertParity(Bitmap gpu, Bitmap sw, int maxChannelDiff)
    {
        Assert.Equal(sw.Width, gpu.Width);
        Assert.Equal(sw.Height, gpu.Height);
        int worstDiff = 0;
        for (int y = 0; y < sw.Height; y++)
        {
            var gRow = gpu.GetRow(y);
            var sRow = sw.GetRow(y);
            for (int i = 0; i < sRow.Length; i++)
            {
                int diff = Math.Abs(gRow[i] - sRow[i]);
                if (diff > worstDiff) worstDiff = diff;
            }
        }
        Assert.True(worstDiff <= maxChannelDiff, $"Max channel diff {worstDiff} exceeded tolerance {maxChannelDiff}.");
    }

    [MetalFact]
    public void Metal_device_supports_triangle_mesh_and_matches_software_vertex_colors()
    {
        Point[] pos = [new(0, 0), new(64, 0), new(64, 64), new(0, 64)];
        Color[] col = [new(1, 0, 0, 1), new(0, 1, 0, 1), new(0, 0, 1, 1), new(1, 1, 0, 1)];
        ushort[] idx = [0, 1, 2, 0, 2, 3];

        var dc = new DrawingContext();
        dc.DrawVertices(VertexMode.Triangles, pos, colors: col, indices: idx);
        var list = dc.Finish();

        using var sw = RenderSoftware(list, 64, 64, Color.Transparent);
        lock (MetalTestSupport.Lock)
        {
            var backend = MetalTestSupport.Backend;
            Assert.True(backend.Device.Capabilities.SupportsTriangleMesh);
            using var target = backend.CreateOffscreenTarget(new PixelSize(64, 64), 1f);
            target.Render(list, new RenderOptions(Color.Transparent));
            using var gpu = Read(target);
            AssertParity(gpu, sw, maxChannelDiff: 2);
        }
    }

    [MetalFact]
    public void Metal_textured_vertices_with_tint_clip_and_blend_match_software()
    {
        using var tex = MakeQuadrantTexture();
        Point[] pos = [new(0, 0), new(48, 0), new(0, 48), new(48, 48)];
        Point[] uvs = [new(0, 0), new(1, 0), new(0, 1), new(1, 1)];

        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 64, 64), new Paint(new Color(0.2f, 0.2f, 0.4f, 1f)));
        dc.ClipRoundRect(new RoundRect(new Rect(8, 8, 48, 48), 10f));
        dc.Translate(8, 8);
        dc.DrawVertices(VertexMode.TriangleStrip, pos, texCoords: uvs, texture: tex,
            blendMode: BlendMode.Plus, sampling: ImageSampling.Nearest, tint: new Color(0.5f, 0.8f, 1f, 0.9f), opacity: 0.8f);
        var list = dc.Finish();

        using var sw = RenderSoftware(list, 64, 64, Color.Transparent);
        lock (MetalTestSupport.Lock)
        {
            var backend = MetalTestSupport.Backend;
            using var target = backend.CreateOffscreenTarget(new PixelSize(64, 64), 1f);
            target.Render(list, new RenderOptions(Color.Transparent));
            using var gpu = Read(target);
            // 圆角裁剪边缘存在解析 SDF 与软件超采样蒙版的微小差异（<= 8），内部全部像素误差 <= 2
            AssertParity(gpu, sw, maxChannelDiff: 8);
            for (int y = 16; y < 48; y++)
            {
                var gRow = gpu.GetRow(y);
                var sRow = sw.GetRow(y);
                for (int x = 16; x < 48; x++)
                    for (int c = 0; c < 4; c++)
                        Assert.InRange(Math.Abs(gRow[x * 4 + c] - sRow[x * 4 + c]), 0, 2);
            }
        }
    }
}
