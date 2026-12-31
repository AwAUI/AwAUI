using System;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;

namespace AwAUI.RenderTests;

/// <summary>
/// <see cref="DrawingContext.DrawVertices"/>（#324）的软件光栅化与 DisplayList 单元测试：
/// 覆盖三种 <see cref="VertexMode"/>、索引网格、顶点色插值、纹理 UV 采样（Nearest/Linear）、
/// 全局 Tint、不透明度、混合模式、共享内边无缝拼接、变换与圆角裁剪。
/// </summary>
public class DrawVerticesTests
{
    static Bitmap RenderSoftware(DisplayList list, int w, int h, Color? clear = null)
    {
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(w, h), 1f);
        target.Render(list, new RenderOptions(clear ?? Color.Transparent));
        var copy = new Bitmap(new PixelSize(w, h), PixelFormat.Rgba8888);
        unsafe
        {
            target.ReadPixels(new PixelRect(0, 0, w, h),
                new Span<byte>((void*)copy.Address, copy.RowBytes * h),
                PixelFormat.Rgba8888);
        }
        return copy;
    }

    static byte[] Pixel(Bitmap b, int x, int y) => b.GetRow(y).Slice(x * 4, 4).ToArray();

    static Bitmap MakeQuadrantTexture()
    {
        // 4x4 纹理：左上红、右上绿、左下蓝、右下黄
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

    [Fact]
    public void VertexMesh_validates_arguments_and_computes_triangle_counts()
    {
        Point[] quad = [new(0, 0), new(10, 0), new(0, 10), new(10, 10)];
        ushort[] quadIdx = [0, 1, 2, 1, 3, 2];

        var triMesh = new VertexMesh(VertexMode.Triangles, quad, indices: quadIdx);
        Assert.Equal(4, triMesh.VertexCount);
        Assert.Equal(2, triMesh.TriangleCount);
        Assert.Equal(new Rect(0, 0, 10, 10), triMesh.Bounds);

        var stripMesh = new VertexMesh(VertexMode.TriangleStrip, quad);
        Assert.Equal(2, stripMesh.TriangleCount);
        Assert.True(stripMesh.TryGetTriangle(1, out int i0, out int i1, out int i2));
        Assert.Equal((2, 1, 3), (i0, i1, i2));

        var fanMesh = new VertexMesh(VertexMode.TriangleFan, quad);
        Assert.Equal(2, fanMesh.TriangleCount);
        Assert.True(fanMesh.TryGetTriangle(1, out i0, out i1, out i2));
        Assert.Equal((0, 2, 3), (i0, i1, i2));

        Assert.Throws<ArgumentException>(() => new VertexMesh(VertexMode.Triangles, quad, texCoords: [new(0, 0)]));
        Assert.Throws<ArgumentException>(() => new VertexMesh(VertexMode.Triangles, quad, colors: [new(1, 0, 0, 1)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VertexMesh(VertexMode.Triangles, quad, indices: [0, 1, 4]));
    }

    [Fact]
    public void Solid_and_interpolated_vertex_colors_render_accurately()
    {
        Point[] pos = [new(0, 0), new(40, 0), new(40, 40), new(0, 40)];
        Color[] col = [new(1, 0, 0, 1), new(0, 1, 0, 1), new(0, 0, 1, 1), new(1, 1, 0, 1)];
        ushort[] idx = [0, 1, 2, 0, 2, 3];

        var dc = new DrawingContext();
        dc.DrawVertices(VertexMode.Triangles, pos, colors: col, indices: idx);
        using var bmp = RenderSoftware(dc.Finish(), 40, 40);

        // 四个角附近应分别接近红、绿、蓝、黄
        var tl = Pixel(bmp, 1, 1);
        Assert.True(tl[0] > 230 && tl[1] < 30 && tl[2] < 30 && tl[3] == 255);
        var tr = Pixel(bmp, 38, 1);
        Assert.True(tr[1] > 230 && tr[0] < 30 && tr[2] < 30 && tr[3] == 255);
        var br = Pixel(bmp, 38, 38);
        Assert.True(br[2] > 230 && br[0] < 30 && br[1] < 30 && br[3] == 255);
        var bl = Pixel(bmp, 1, 38);
        Assert.True(bl[0] > 230 && bl[1] > 230 && bl[2] < 30 && bl[3] == 255);
    }

    [Fact]
    public void Shared_interior_edge_has_no_crack_or_double_blend()
    {
        // 用半透明纯色两个三角形拼成完整矩形，共享对角线：top-left 规则必须保证对角线上每个像素恰好画一次
        Point[] pos = [new(0, 0), new(32, 0), new(32, 32), new(0, 32)];
        ushort[] idx = [0, 1, 2, 0, 2, 3];

        var dc = new DrawingContext();
        dc.DrawVertices(VertexMode.Triangles, pos, indices: idx, tint: new Color(1, 0, 0, 0.5f));
        using var bmp = RenderSoftware(dc.Finish(), 32, 32, Color.Transparent);

        byte expectedAlpha = Pixel(bmp, 10, 5)[3];
        Assert.InRange(expectedAlpha, 127, 128);
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                var px = Pixel(bmp, x, y);
                Assert.Equal(expectedAlpha, px[3]);
            }
        }
    }

    [Fact]
    public void Textured_mesh_maps_uv_and_modulates_tint_and_blend_mode()
    {
        using var tex = MakeQuadrantTexture();
        Point[] pos = [new(0, 0), new(40, 0), new(0, 40), new(40, 40)];
        Point[] uvs = [new(0, 0), new(1, 0), new(0, 1), new(1, 1)];

        var dc = new DrawingContext();
        dc.DrawVertices(VertexMode.TriangleStrip, pos, texCoords: uvs, texture: tex, sampling: ImageSampling.Nearest);
        using var bmp = RenderSoftware(dc.Finish(), 40, 40);

        Assert.Equal(new byte[] { 255, 0, 0, 255 }, Pixel(bmp, 5, 5));
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, Pixel(bmp, 35, 5));
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, Pixel(bmp, 5, 35));
        Assert.Equal(new byte[] { 255, 255, 0, 255 }, Pixel(bmp, 35, 35));

        // 测试 Tint 染色 + Plus 混合模式
        var dc2 = new DrawingContext();
        dc2.FillRect(new Rect(0, 0, 40, 40), new Paint(new Color(0, 0, 0.5f, 1f)));
        dc2.DrawVertices(VertexMode.TriangleStrip, pos, texCoords: uvs, texture: tex,
            blendMode: BlendMode.Plus, sampling: ImageSampling.Nearest, tint: new Color(0.5f, 1f, 1f, 1f));
        using var bmp2 = RenderSoftware(dc2.Finish(), 40, 40);

        // 左上红 (255,0,0) * tint(0.5,1,1) = (128,0,0) + dst(0,0,128) = (128,0,128)
        var tl = Pixel(bmp2, 5, 5);
        Assert.InRange(tl[0], 126, 129);
        Assert.Equal(0, tl[1]);
        Assert.InRange(tl[2], 126, 129);
        Assert.Equal(255, tl[3]);
    }

    [Fact]
    public void Transform_and_round_rect_clip_apply_to_vertices()
    {
        Point[] pos = [new(0, 0), new(20, 0), new(20, 20), new(0, 20)];
        ushort[] idx = [0, 1, 2, 0, 2, 3];
        var mesh = new VertexMesh(VertexMode.Triangles, pos, indices: idx);

        var dc = new DrawingContext();
        dc.ClipRoundRect(new RoundRect(new Rect(10, 10, 20, 20), 8f));
        dc.Translate(10, 10);
        dc.DrawVertices(mesh, tint: Color.Parse("#00ff00"));
        using var bmp = RenderSoftware(dc.Finish(), 40, 40);

        // 圆角外左上角 (10,10) 应被裁剪为透明，中心 (20,20) 应为绿色
        Assert.Equal(0, Pixel(bmp, 10, 10)[3]);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, Pixel(bmp, 20, 20));
        Assert.Equal(0, Pixel(bmp, 5, 5)[3]);
    }
}
