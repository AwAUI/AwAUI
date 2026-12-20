using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Imaging;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using P = AwAUI.Tests.Shared.ColrV1TableBuilder;

namespace AwAUI.RenderTests;

/// <summary>
/// COLR v1 彩色字形的渲染行为（合成字型，表由 <see cref="P"/> 构造）：来源优先级（v1 → v0 → 位图 → 轮廓）、
/// 前景色与位图缓存键、整体不透明度、GPU 后端复用纹理，以及损坏数据与指数级 DAG 在渲染时的健壮性。
/// 真实字体的逐格式像素结果由黄金图像 glyphs-colrv1 / glyphs-colrv1-emoji 覆盖。
/// </summary>
public class ColrV1RenderTests
{
    static readonly (byte, byte, byte, byte) Red = (230, 30, 30, 255);
    static readonly (byte, byte, byte, byte) Green = (30, 200, 30, 255);
    static readonly (byte, byte, byte, byte) Blue = (30, 60, 230, 255);

    static Bitmap Render(FontFace face, ushort glyph, Paint paint, int size = 64, float fontSize = 40f)
    {
        var run = new GlyphRun(face, fontSize, new[] { glyph }, new[] { new Point(0, 0) });
        var dc = new DrawingContext();
        dc.DrawGlyphRun(run, new Point(10, 50), paint);
        var backend = new SoftwareRenderBackend();
        var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(size, size), 1.0);
        target.Render(dc.Finish(), new RenderOptions(Color.White));
        return target.Bitmap;
    }

    static void AssertColor(Bitmap bmp, int x, int y, float r, float g, float b, string what, float tol = 0.06f)
    {
        var c = bmp.GetPixel(x, y);
        Assert.True(MathF.Abs(c.R - r) < tol && MathF.Abs(c.G - g) < tol && MathF.Abs(c.B - b) < tol,
            $"{what}: expected ({r:F2},{g:F2},{b:F2}) at ({x},{y}), got {c}");
    }

    [Fact]
    public void Colrv1_takes_priority_over_v0_layers_bitmaps_and_the_outline()
    {
        var b = new P();
        b.BaseGlyphs.Add((1, P.Glyph(10, P.Solid(0))));        // v1：红色整块
        b.BaseGlyphs.Add((3, P.Raw(99, 0, 0, 0)));             // v1 根无效 → 回退到 v0
        b.V0Glyphs.Add((1, new (ushort, ushort)[] { (10, 1) })); // v0：绿色（不应被使用）
        b.V0Glyphs.Add((2, new (ushort, ushort)[] { (10, 1) }));
        b.V0Glyphs.Add((3, new (ushort, ushort)[] { (10, 1) }));
        var face = new SyntheticColrFace(b.Build(), P.Cpal(Red, Green), sbix: BuildSbix(4, 1, 40, SolidPng(16, 30, 60, 230)));

        // glyph 1 同时有 v1、v0、sbix 与（黑色方块）轮廓：用 v1
        AssertColor(Render(face, 1, new Paint(Color.Black)), 30, 30, 230 / 255f, 30 / 255f, 30 / 255f, "v1 glyph");
        // glyph 2 只有 v0
        AssertColor(Render(face, 2, new Paint(Color.Black)), 30, 30, 30 / 255f, 200 / 255f, 30 / 255f, "v0 glyph");
        // glyph 3 的 v1 绘制图无效：回退到 v0，而不是空白
        AssertColor(Render(face, 3, new Paint(Color.Black)), 30, 30, 30 / 255f, 200 / 255f, 30 / 255f, "invalid v1 falls back to v0");

        // 只有 v1 + sbix 的字型：v1 优先于位图
        var b2 = new P();
        b2.BaseGlyphs.Add((1, P.Glyph(10, P.Solid(0))));
        var face2 = new SyntheticColrFace(b2.Build(), P.Cpal(Red), sbix: BuildSbix(4, 1, 40, SolidPng(16, 30, 60, 230)));
        AssertColor(Render(face2, 1, new Paint(Color.Black)), 30, 30, 230 / 255f, 30 / 255f, 30 / 255f, "v1 over sbix");
        // 没有任何彩色来源的字形照常画轮廓（文字颜色）
        AssertColor(Render(face2, 5, new Paint(Color.Black)), 30, 30, 0, 0, 0, "outline glyph");
    }

    [Fact]
    public void Gradient_and_composite_paints_render_in_the_software_backend()
    {
        var b = new P();
        // 从左（红）到右（蓝）的线性渐变，用 glyph 10 的整块裁剪
        b.BaseGlyphs.Add((1, P.Glyph(10, P.Linear(P.ColorLine(0, (0f, 0, 1f), (1f, 1, 1f)), 0, 0, 1000, 0, 0, 1000))));
        // SRC_IN：中间方块（绿）只保留与底层（红色整块）相交的部分 → 中间绿、外圈透明
        b.BaseGlyphs.Add((2, P.Composite(P.Glyph(11, P.Solid(2)), 5, P.Glyph(10, P.Solid(0)))));
        var face = new SyntheticColrFace(b.Build(), P.Cpal(Red, Blue, Green));

        var grad = Render(face, 1, new Paint(Color.Black));
        var left = grad.GetPixel(12, 30);
        var right = grad.GetPixel(48, 30);
        Assert.True(left.R > 0.75f && left.B < 0.3f, $"left of gradient should be red, got {left}");
        Assert.True(right.B > 0.75f && right.R < 0.3f, $"right of gradient should be blue, got {right}");

        var comp = Render(face, 2, new Paint(Color.Black));
        AssertColor(comp, 30, 30, 30 / 255f, 200 / 255f, 30 / 255f, "SRC_IN keeps the source inside the backdrop");
        AssertColor(comp, 13, 13, 1, 1, 1, "SRC_IN drops the backdrop outside the source");
    }

    [Fact]
    public void Foreground_palette_index_uses_the_text_color_and_paint_alpha()
    {
        var b = new P();
        b.BaseGlyphs.Add((1, P.Glyph(10, P.Solid(0xFFFF))));
        b.BaseGlyphs.Add((2, P.Glyph(10, P.Solid(0xFFFF, alpha: 0.5f))));
        b.BaseGlyphs.Add((3, P.Glyph(10, P.Solid(0))));
        var face = new SyntheticColrFace(b.Build(), P.Cpal(Red));

        AssertColor(Render(face, 1, new Paint(Color.FromRgb(30, 60, 230))), 30, 30, 30 / 255f, 60 / 255f, 230 / 255f, "foreground");
        AssertColor(Render(face, 1, new Paint(Color.FromRgb(20, 160, 20))), 30, 30, 20 / 255f, 160 / 255f, 20 / 255f, "foreground (second color)");
        // 绘制表的 alpha 乘到前景色上：50% 蓝叠在白底上
        AssertColor(Render(face, 2, new Paint(Color.FromRgb(0, 0, 255))), 30, 30, 0.5f, 0.5f, 1f, "foreground x paint alpha");
        // 画刷的 alpha 作为整体不透明度：调色板颜色也一并变淡
        AssertColor(Render(face, 3, new Paint(Color.FromRgba(0, 0, 0, 128))), 30, 30,
            (230 / 255f + 1f) / 2f, (30 / 255f + 1f) / 2f, (30 / 255f + 1f) / 2f, "translucent text color fades the glyph", 0.03f);
    }

    [Fact]
    public void Software_backend_reuses_the_cached_bitmap_and_rotation_uses_the_fallback()
    {
        var b = new P();
        b.BaseGlyphs.Add((1, P.Glyph(10, P.Radial(P.ColorLine(0, (0f, 0, 1f), (1f, 1, 1f)), 500, 500, 0, 500, 500, 500))));
        var face = new SyntheticColrFace(b.Build(), P.Cpal(Red, Blue));

        var run = new GlyphRun(face, 40f, new ushort[] { 1 }, new[] { new Point(0, 0) });
        var dc = new DrawingContext();
        dc.DrawGlyphRun(run, new Point(10, 50), new Paint(Color.Black));
        var list = dc.Finish();
        var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(64, 64), 1.0);
        target.Render(list, new RenderOptions(Color.White));
        var first = target.Bitmap.ToRgbaUnpremultiplied();
        target.Render(list, new RenderOptions(Color.White));
        Assert.True(first.AsSpan().SequenceEqual(target.Bitmap.ToRgbaUnpremultiplied()));
        var center = target.Bitmap.GetPixel(30, 30);
        Assert.True(center.R > 0.75f && center.B < 0.3f, $"radial center should be red, got {center}");

        // 旋转：走回退路径（位图经变换绘制），仍然是彩色而不是轮廓
        var rot = new DrawingContext();
        rot.Save();
        rot.Transform(Matrix3x2.CreateRotation(0.3f, new Vector2(30, 30)));
        rot.DrawGlyphRun(run, new Point(10, 50), new Paint(Color.Black));
        rot.Restore();
        target.Render(rot.Finish(), new RenderOptions(Color.White));
        var c = target.Bitmap.GetPixel(30, 30);
        Assert.True(c.R > 0.75f && c.B < 0.3f, $"rotated radial center should be red, got {c}");
    }

    [Fact]
    public void GpuRenderBackend_caches_colrv1_textures_and_keys_foreground_glyphs_by_text_color()
    {
        var b = new P();
        b.BaseGlyphs.Add((1, P.Glyph(10, P.Solid(0))));         // 不引用前景色
        b.BaseGlyphs.Add((2, P.Glyph(11, P.Solid(0xFFFF))));    // 引用前景色
        var face = new SyntheticColrFace(b.Build(), P.Cpal(Red));

        using var device = new StubGpuDevice();
        using var backend = new GpuRenderBackend(device);
        using var target = backend.CreateOffscreenTarget(new PixelSize(96, 64), 1.0);

        DisplayList Draw(ushort glyph, Color color)
        {
            var run = new GlyphRun(face, 32f, new[] { glyph }, new[] { new Point(0, 0) });
            var dc = new DrawingContext();
            dc.DrawGlyphRun(run, new Point(8, 48), new Paint(color));
            return dc.Finish();
        }

        target.Render(Draw(1, Color.Black), new RenderOptions(Color.White));
        Assert.Equal(1, backend.Statistics.ImageTexturesCreated);
        // 文字颜色变化不影响不用前景色的字形：同一位图、同一纹理
        target.Render(Draw(1, Color.FromRgb(0, 128, 255)), new RenderOptions(Color.White));
        target.Render(Draw(1, Color.Black), new RenderOptions(Color.White));
        Assert.Equal(1, backend.Statistics.ImageTexturesCreated);

        // 引用前景色的字形：每种文字颜色一张位图；回到已见过的颜色时命中缓存
        target.Render(Draw(2, Color.Black), new RenderOptions(Color.White));
        Assert.Equal(2, backend.Statistics.ImageTexturesCreated);
        target.Render(Draw(2, Color.FromRgb(0, 128, 255)), new RenderOptions(Color.White));
        Assert.Equal(3, backend.Statistics.ImageTexturesCreated);
        target.Render(Draw(2, Color.Black), new RenderOptions(Color.White));
        target.Render(Draw(2, Color.FromRgba(0, 0, 0, 100)), new RenderOptions(Color.White));   // 只有 alpha 不同：同一位图
        Assert.Equal(3, backend.Statistics.ImageTexturesCreated);
    }

    [Fact]
    public void Exponential_paint_dag_renders_in_bounded_time()
    {
        // 每层用 SRC_OVER 合成两次下一层：展开后 2^28 次绘制；渲染步数上限让它在有限时间内结束
        var b = new P();
        const int levels = 28;
        for (int i = 0; i < levels; i++)
            b.Layers.Add(i == levels - 1
                ? P.Glyph(10, P.Solid(0))
                : P.Composite(P.ColrLayers(1, (uint)(i + 1)), 3, P.ColrLayers(1, (uint)(i + 1))));
        b.BaseGlyphs.Add((1, P.ColrLayers(1, 0)));
        var face = new SyntheticColrFace(b.Build(), P.Cpal(Red));

        var sw = Stopwatch.StartNew();
        Render(face, 1, new Paint(Color.Black), 32, 16f);
        Assert.True(sw.ElapsedMilliseconds < 20_000, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Corrupted_colr_tables_never_throw_while_rendering()
    {
        var b = new P();
        var line = P.ColorLine(1, (0f, 0, 1f), (0.5f, 0xFFFF, 0.5f), (1f, 1, 1f));
        b.Layers.Add(P.Glyph(10, P.Linear(line, 0, 0, 1000, 0, 0, 1000)));
        b.Layers.Add(P.Translate(P.Glyph(11, P.Radial(line, 500, 400, 0, 500, 400, 300)), 20, -30));
        b.Layers.Add(P.Composite(P.Glyph(12, P.Sweep(line, 500, 500, 0, 270)), 14, P.ColrGlyph(2)));
        b.BaseGlyphs.Add((1, P.ColrLayers(3, 0)));
        b.BaseGlyphs.Add((2, P.Glyph(11, P.Solid(1, 0.7f))));
        b.Clips.Add((1, 2, 0, -100, 1000, 900));
        var colr = b.Build();
        var cpal = P.Cpal(Red, Blue);

        var rng = new Random(20261220);
        for (int iter = 0; iter < 300; iter++)
        {
            var bytes = (byte[])colr.Clone();
            int edits = 1 + rng.Next(6);
            for (int e = 0; e < edits; e++)
                bytes[rng.Next(bytes.Length)] = (byte)rng.Next(256);
            if (iter % 10 == 0) Array.Resize(ref bytes, rng.Next(bytes.Length));
            var face = new SyntheticColrFace(bytes, cpal);
            var run = new GlyphRun(face, 24f + iter % 5, new ushort[] { 1, 2, 3 }, new[] { new Point(0, 0), new Point(26, 0), new Point(52, 0) });
            var dc = new DrawingContext();
            dc.DrawGlyphRun(run, new Point(4, 30), new Paint(Color.Black));
            dc.Save();
            dc.Transform(Matrix3x2.CreateRotation(0.4f));
            dc.DrawGlyphRun(run, new Point(4, 30), new Paint(Color.Black));
            dc.Restore();
            var list = dc.Finish();

            var backend = new SoftwareRenderBackend();
            using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(96, 48), 1.0);
            target.Render(list, new RenderOptions(Color.White));

            using var device = new StubGpuDevice();
            using var gpu = new GpuRenderBackend(device);
            using var gpuTarget = gpu.CreateOffscreenTarget(new PixelSize(96, 48), 1.0);
            gpuTarget.Render(list, new RenderOptions(Color.White));
        }
    }

    // ---------------------------------------------------------------- 合成字型

    static byte[] SolidPng(int size, byte r, byte g, byte b)
    {
        var bmp = new Bitmap(new PixelSize(size, size));
        for (int y = 0; y < size; y++)
        {
            var row = bmp.GetRow(y);
            for (int x = 0; x < size; x++)
            {
                row[x * 4] = r; row[x * 4 + 1] = g; row[x * 4 + 2] = b; row[x * 4 + 3] = 255;
            }
        }
        return PngCodec.Encode(bmp);
    }

    /// <summary>只含一个 PNG 字形的 sbix 表（与 ColorEmojiRenderTests 的构造相同）。</summary>
    static byte[] BuildSbix(int glyphCount, ushort glyphId, ushort ppem, byte[] png)
    {
        const int headerSize = 12;
        int strikeHeader = 4 + (glyphCount + 1) * 4;
        int glyphRecordLen = 8 + png.Length;
        var data = new byte[headerSize + strikeHeader + glyphRecordLen];
        P.U16(data, 0, 1);
        P.U16(data, 2, 1);
        P.U32(data, 4, 1);
        P.U32(data, 8, headerSize);
        P.U16(data, headerSize, ppem);
        P.U16(data, headerSize + 2, 72);
        for (int g = 0; g <= glyphCount; g++)
            P.U32(data, headerSize + 4 + g * 4, (uint)(g <= glyphId ? strikeHeader : strikeHeader + glyphRecordLen));
        int gPos = headerSize + strikeHeader;
        data[gPos + 4] = (byte)'p'; data[gPos + 5] = (byte)'n'; data[gPos + 6] = (byte)'g'; data[gPos + 7] = (byte)' ';
        Buffer.BlockCopy(png, 0, data, gPos + 8, png.Length);
        return data;
    }

    sealed class SyntheticColrFace : FontFace
    {
        readonly byte[] _colr, _cpal, _sbix;

        public SyntheticColrFace(byte[] colr, byte[] cpal, byte[]? sbix = null)
        {
            _colr = colr;
            _cpal = cpal;
            _sbix = sbix ?? Array.Empty<byte>();
        }

        public override FontDescriptor Descriptor => new("SyntheticColrV1");
        public override FontMetrics Metrics => new()
        {
            UnitsPerEm = 1000, Ascender = 800, Descender = -200, XMin = 0, YMin = -200, XMax = 1000, YMax = 800,
        };
        public override int GlyphCount => 32;
        public override OutlineFormat OutlineFormat => OutlineFormat.TrueType;
        public override IReadOnlyList<VariationAxis> Axes => Array.Empty<VariationAxis>();

        public override ReadOnlyMemory<byte> GetTable(uint tag) => tag switch
        {
            0x434F4C52 => _colr, // 'COLR'
            0x4350414C => _cpal, // 'CPAL'
            0x73626978 => _sbix, // 'sbix'
            _ => ReadOnlyMemory<byte>.Empty,
        };

        public override bool TryGetGlyph(int codePoint, out ushort glyph) { glyph = 0; return false; }
        public override int GetAdvance(ushort glyph) => 1000;

        public override bool GetOutline(ushort glyph, in FontVariation variation, PathBuilder sink, in Matrix3x2 transform)
        {
            // 设计单位（y 向下，基线在 0）：glyph 10 为整个 em 框，11 为中间方块，12 为中心小方块；
            // 基字形 1..5 自身的轮廓也是整个 em 框（用来确认彩色来源优先于轮廓）
            Rect r = glyph switch
            {
                10 or (>= 1 and <= 5) => new Rect(0, -1000, 1000, 1000),
                11 => new Rect(200, -800, 600, 600),
                12 => new Rect(400, -600, 200, 200),
                _ => Rect.Empty,
            };
            if (r.IsEmpty) return false;
            sink.MoveTo(Vector2.Transform(new Vector2(r.Left, r.Top), transform));
            sink.LineTo(Vector2.Transform(new Vector2(r.Right, r.Top), transform));
            sink.LineTo(Vector2.Transform(new Vector2(r.Right, r.Bottom), transform));
            sink.LineTo(Vector2.Transform(new Vector2(r.Left, r.Bottom), transform));
            sink.Close();
            return true;
        }

        public override GlyphImage? GetColorGlyph(ushort glyph, float size) => null;
    }

    sealed class StubGpuDevice : GpuDevice
    {
        public override string Name => "Stub";
        public override string Api => "Stub";
        public override GpuCapabilities Capabilities { get; } = new(4096, false);
        public override GpuTexture CreateTexture(in GpuTextureDesc desc) => new StubTexture(desc);
        public override GpuSwapchain CreateSwapchain(NativeSurface surface) => throw new NotSupportedException();
        public override GpuCommandList BeginCommands() => new StubCommandList();
        public override void WaitIdle() { }
        public override void Dispose() { }
    }

    sealed class StubTexture : GpuTexture
    {
        public StubTexture(in GpuTextureDesc desc) : base(desc.Width, desc.Height, desc.Format, desc.Usage) { }
        protected override void Release() { }
    }

    sealed class StubCommandList : GpuCommandList
    {
        public override GpuBufferRange Upload(ReadOnlySpan<byte> data, int alignment = 256) => default;
        public override void UploadTexture(GpuTexture texture, PixelRect region, ReadOnlySpan<byte> data, int rowBytes) { }
        public override void CopyTexture(GpuTexture source, PixelRect sourceRect, GpuTexture destination, int destinationX, int destinationY) { }
        public override GpuRenderPass BeginRenderPass(in GpuRenderPassDesc desc) => new StubRenderPass(desc.Target);
        public override GpuReadback ReadTexture(GpuTexture texture, PixelRect rect) => throw new NotSupportedException();
        public override void Present(GpuSwapchain swapchain) { }
        public override GpuSubmission Submit() => new StubSubmission();
        public override void Dispose() { }
    }

    sealed class StubRenderPass : GpuRenderPass
    {
        public StubRenderPass(GpuTexture target) => Target = target;
        public override GpuTexture Target { get; }
        public override void SetPipeline(GpuPipelineKind kind, GpuBlendState blend) { }
        public override void SetScissor(PixelRect rect) { }
        public override void SetBuffer(int slot, in GpuBufferRange range) { }
        public override void SetTexture(int slot, GpuTexture texture, GpuSamplerFilter filter = GpuSamplerFilter.Nearest) { }
        public override void SetUniforms(int slot, ReadOnlySpan<byte> data) { }
        public override void DrawInstanced(int vertexCount, int instanceCount, int firstInstance) { }
        public override void End() { }
    }

    sealed class StubSubmission : GpuSubmission
    {
        public override bool IsCompleted => true;
        public override TimeSpan? GpuTime => null;
        public override void Wait() { }
    }
}
