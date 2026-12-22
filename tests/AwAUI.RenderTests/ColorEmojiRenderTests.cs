using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Imaging;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;

namespace AwAUI.RenderTests;

public class ColorEmojiRenderTests
{
    [Fact]
    public void ColrCpal_renders_layered_palette_and_foreground_colors_in_SoftwareRenderBackend()
    {
        var face = new SyntheticColorFontFace(
            colr: BuildColrV0(
                baseGlyph: 1,
                layers: new (ushort glyphId, ushort paletteIndex)[]
                {
                    (10, 0),      // Red
                    (11, 1),      // Green
                    (12, 0xFFFF), // Foreground (Blue)
                }),
            cpal: BuildCpal(
                Color.FromRgb(230, 30, 30),
                Color.FromRgb(30, 200, 30)));

        var run = new GlyphRun(face, 40f, new ushort[] { 1 }, new[] { new Point(0, 0) });
        var dc = new DrawingContext();
        dc.DrawGlyphRun(run, new Point(10, 50), new Paint(Color.FromRgb(30, 60, 230)));
        var list = dc.Finish();

        var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(64, 64), 1.0);
        target.Render(list, new RenderOptions(Color.White));
        var bmp = target.Bitmap;

        // 基准框：origin=(10,50), size=40, y 范围为 [10, 50], x 范围为 [10, 50]
        // 外环 (10..50) 为红色
        var outer = bmp.GetPixel(14, 14);
        Assert.True(outer.R > 0.78f && outer.G < 0.2f && outer.B < 0.2f, $"Expected red outer layer, got {outer}");

        // 中环 (18..42) 为绿色
        var mid = bmp.GetPixel(21, 21);
        Assert.True(mid.G > 0.65f && mid.R < 0.2f && mid.B < 0.2f, $"Expected green middle layer, got {mid}");

        // 中心 (26..34) 为前景色（蓝色）
        var center = bmp.GetPixel(30, 30);
        Assert.True(center.B > 0.78f && center.R < 0.25f && center.G < 0.35f, $"Expected blue foreground layer, got {center}");
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(3.0)]
    public void Color_glyph_image_is_scaled_from_its_em_size_to_the_run_size(double renderScale)
    {
        // 平台字形源按固定的几档字号绘制 emoji：位图按 20 号字给出，用于 40 号字，应占满 [10, 50] × [10, 50]
        var image = new Bitmap(new PixelSize(20, 20), PixelFormat.Bgra8888);
        image.Clear(Color.FromRgb(230, 30, 30));
        var face = new SyntheticColorFontFace(sbix: new byte[] { 0, 1, 0, 0, 0, 0, 0, 0 }) { Image = new GlyphImage(image, new Point(0, -20), 1f, 20f) };
        var run = new GlyphRun(face, 40f, new ushort[] { 1 }, new[] { new Point(0, 0) });
        var dc = new DrawingContext();
        dc.DrawGlyphRun(run, new Point(10, 50), new Paint(Color.Black));
        var list = dc.Finish();

        var backend = new SoftwareRenderBackend();
        int s = (int)renderScale;
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(64 * s, 64 * s), renderScale);
        target.Render(list, new RenderOptions(Color.White));
        foreach (var (x, y, inside) in new[] { (12, 12, true), (47, 47, true), (30, 30, true), (7, 30, false), (53, 30, false), (30, 7, false), (30, 53, false) })
        {
            var c = target.Bitmap.GetPixel(x * s, y * s);
            Assert.True(inside == c.G < 0.2f, $"({x}, {y}) at scale {renderScale}: {c}");
        }
    }

    [Fact]
    public void ColrCpal_fallback_path_renders_colored_layers_under_rotation()
    {
        var face = new SyntheticColorFontFace(
            colr: BuildColrV0(1, new (ushort, ushort)[] { (10, 0), (11, 1) }),
            cpal: BuildCpal(Color.FromRgb(230, 30, 30), Color.FromRgb(30, 200, 30)));

        var run = new GlyphRun(face, 40f, new ushort[] { 1 }, new[] { new Point(0, 0) });
        var dc = new DrawingContext();
        dc.Save();
        dc.Transform(Matrix3x2.CreateRotation(0.05f, new Vector2(30, 30)));
        dc.DrawGlyphRun(run, new Point(10, 50), new Paint(Color.Black));
        dc.Restore();
        var list = dc.Finish();

        var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(64, 64), 1.0);
        target.Render(list, new RenderOptions(Color.White));
        var bmp = target.Bitmap;

        bool sawRed = false, sawGreen = false;
        for (int y = 0; y < bmp.Height; y++)
            for (int x = 0; x < bmp.Width; x++)
            {
                var c = bmp.GetPixel(x, y);
                if (c.R > 0.78f && c.G < 0.2f && c.B < 0.2f) sawRed = true;
                if (c.G > 0.65f && c.R < 0.2f && c.B < 0.2f) sawGreen = true;
            }
        Assert.True(sawRed && sawGreen, $"Expected both red and green pixels in rotated COLR glyph (red={sawRed}, green={sawGreen}).");
    }

    [Fact]
    public void Sbix_png_emoji_renders_colored_pixels_and_caches_in_SoftwareRenderBackend()
    {
        var png = BuildQuadrantPng(16);
        var face = new SyntheticColorFontFace(sbix: BuildSbix(glyphCount: 4, glyphId: 2, ppem: 32, originX: 0, originY: 0, png: png));

        var run = new GlyphRun(face, 32f, new ushort[] { 2 }, new[] { new Point(0, 0) });
        var dc = new DrawingContext();
        dc.DrawGlyphRun(run, new Point(16, 48), new Paint(Color.Black));
        var list = dc.Finish();

        var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(64, 64), 1.0);
        target.Render(list, new RenderOptions(Color.White));
        var firstBytes = target.Bitmap.ToRgbaUnpremultiplied();

        // sbix: originX=0, originY=0, bmp=16x16, ppem=32, size=32 => dst=(16, 32, 16, 16)
        var tl = target.Bitmap.GetPixel(20, 36);
        var tr = target.Bitmap.GetPixel(28, 36);
        var bl = target.Bitmap.GetPixel(20, 44);
        var br = target.Bitmap.GetPixel(28, 44);

        Assert.True(tl.R > 0.78f && tl.G < 0.16f && tl.B < 0.16f, $"Top-left should be red, got {tl}");
        Assert.True(tr.G > 0.78f && tr.R < 0.16f && tr.B < 0.16f, $"Top-right should be green, got {tr}");
        Assert.True(bl.B > 0.78f && bl.R < 0.16f && bl.G < 0.16f, $"Bottom-left should be blue, got {bl}");
        Assert.True(br.R > 0.78f && br.G > 0.78f && br.B < 0.16f, $"Bottom-right should be yellow, got {br}");

        // 第二帧应命中缓存且输出逐字节一致
        target.Render(list, new RenderOptions(Color.White));
        Assert.True(firstBytes.AsSpan().SequenceEqual(target.Bitmap.ToRgbaUnpremultiplied()));
    }

    [Fact]
    public void CbdtCblc_png_emoji_renders_colored_pixels_in_SoftwareRenderBackend()
    {
        var png = BuildQuadrantPng(16);
        var (cblc, cbdt) = BuildCbdtCblc(glyphId: 3, ppem: 32, bearingX: 0, bearingY: 16, width: 16, height: 16, png: png);
        var face = new SyntheticColorFontFace(cblc: cblc, cbdt: cbdt);

        var run = new GlyphRun(face, 32f, new ushort[] { 3 }, new[] { new Point(0, 0) });
        var dc = new DrawingContext();
        dc.DrawGlyphRun(run, new Point(16, 48), new Paint(Color.Black));
        var list = dc.Finish();

        var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(64, 64), 1.0);
        target.Render(list, new RenderOptions(Color.White));

        var tl = target.Bitmap.GetPixel(20, 36);
        var tr = target.Bitmap.GetPixel(28, 36);
        var bl = target.Bitmap.GetPixel(20, 44);
        var br = target.Bitmap.GetPixel(28, 44);

        Assert.True(tl.R > 0.78f && tl.G < 0.16f && tl.B < 0.16f, $"Top-left should be red, got {tl}");
        Assert.True(tr.G > 0.78f && tr.R < 0.16f && tr.B < 0.16f, $"Top-right should be green, got {tr}");
        Assert.True(bl.B > 0.78f && bl.R < 0.16f && bl.G < 0.16f, $"Bottom-left should be blue, got {bl}");
        Assert.True(br.R > 0.78f && br.G > 0.78f && br.B < 0.16f, $"Bottom-right should be yellow, got {br}");
    }

    [Fact]
    public void GpuRenderBackend_renders_colr_and_sbix_emoji_and_caches_textures()
    {
        var png = BuildQuadrantPng(16);
        var face = new SyntheticColorFontFace(
            colr: BuildColrV0(1, new (ushort, ushort)[] { (10, 0), (11, 1) }),
            cpal: BuildCpal(Color.FromRgb(230, 30, 30), Color.FromRgb(30, 200, 30)),
            sbix: BuildSbix(glyphCount: 16, glyphId: 2, ppem: 32, originX: 0, originY: 0, png: png));

        var run = new GlyphRun(face, 32f, new ushort[] { 1, 2 }, new[] { new Point(0, 0), new Point(36, 0) });
        var dc = new DrawingContext();
        dc.DrawGlyphRun(run, new Point(8, 48), new Paint(Color.Black));
        var list = dc.Finish();

        using var device = new StubGpuDevice();
        using var backend = new GpuRenderBackend(device);
        using var target = backend.CreateOffscreenTarget(new PixelSize(96, 64), 1.0);

        target.Render(list, new RenderOptions(Color.White));
        Assert.Equal(1, backend.Statistics.ImageTextures);
        Assert.Equal(1, backend.Statistics.ImageTexturesCreated);
        Assert.True(backend.Statistics.CachedGlyphs >= 2);

        // 第二帧复用缓存的位图与 GPU 纹理，不再新建纹理
        target.Render(list, new RenderOptions(Color.White));
        Assert.Equal(1, backend.Statistics.ImageTextures);
        Assert.Equal(1, backend.Statistics.ImageTexturesCreated);
    }

    // ---------------------------------------------------------------- 测试字体与 PNG 构造辅助

    static byte[] BuildQuadrantPng(int size)
    {
        var bmp = new Bitmap(new PixelSize(size, size));
        int half = size / 2;
        for (int y = 0; y < size; y++)
        {
            var row = bmp.GetRow(y);
            for (int x = 0; x < size; x++)
            {
                (byte r, byte g, byte b) = (y < half, x < half) switch
                {
                    (true, true) => ((byte)255, (byte)0, (byte)0),
                    (true, false) => ((byte)0, (byte)255, (byte)0),
                    (false, true) => ((byte)0, (byte)0, (byte)255),
                    (false, false) => ((byte)255, (byte)255, (byte)0),
                };
                int o = x * 4;
                row[o] = r; row[o + 1] = g; row[o + 2] = b; row[o + 3] = 255;
            }
        }
        return PngCodec.Encode(bmp);
    }

    static byte[] BuildCpal(params Color[] colors)
    {
        // CPAL v0: 12-byte header + 2-byte paletteIndex + N * 4-byte BGRA records
        var data = new byte[14 + colors.Length * 4];
        WriteU16(data, 0, 0);                        // version
        WriteU16(data, 2, (ushort)colors.Length);    // numPaletteEntries
        WriteU16(data, 4, 1);                        // numPalettes
        WriteU16(data, 6, (ushort)colors.Length);    // numColorRecords
        WriteU32(data, 8, 14);                       // colorRecordsOffset
        WriteU16(data, 12, 0);                       // palette 0 first record
        for (int i = 0; i < colors.Length; i++)
        {
            int p = 14 + i * 4;
            data[p] = (byte)Math.Round(colors[i].B * 255f);
            data[p + 1] = (byte)Math.Round(colors[i].G * 255f);
            data[p + 2] = (byte)Math.Round(colors[i].R * 255f);
            data[p + 3] = (byte)Math.Round(colors[i].A * 255f);
        }
        return data;
    }

    static byte[] BuildColrV0(ushort baseGlyph, (ushort glyphId, ushort paletteIndex)[] layers)
    {
        // COLR v0: 14-byte header + 6-byte baseGlyphRecord + N * 4-byte layerRecords
        var data = new byte[14 + 6 + layers.Length * 4];
        WriteU16(data, 0, 0);                        // version
        WriteU16(data, 2, 1);                        // numBaseGlyphs
        WriteU32(data, 4, 14);                       // baseGlyphsOffset
        WriteU32(data, 8, 20);                       // layersOffset
        WriteU16(data, 12, (ushort)layers.Length);   // numLayers

        WriteU16(data, 14, baseGlyph);
        WriteU16(data, 16, 0);
        WriteU16(data, 18, (ushort)layers.Length);

        for (int i = 0; i < layers.Length; i++)
        {
            int p = 20 + i * 4;
            WriteU16(data, p, layers[i].glyphId);
            WriteU16(data, p + 2, layers[i].paletteIndex);
        }
        return data;
    }

    static byte[] BuildSbix(int glyphCount, ushort glyphId, ushort ppem, short originX, short originY, byte[] png)
    {
        int headerSize = 8 + 4; // version(2)+flags(2)+numStrikes(4) + 1 strikeOffset(4)
        int strikeHeader = 4 + (glyphCount + 1) * 4; // ppem(2)+ppi(2) + offsets
        int glyphRecordLen = 8 + png.Length;
        var data = new byte[headerSize + strikeHeader + glyphRecordLen];

        WriteU16(data, 0, 1);
        WriteU16(data, 2, 1);
        WriteU32(data, 4, 1);
        WriteU32(data, 8, (uint)headerSize);

        int sOff = headerSize;
        WriteU16(data, sOff, ppem);
        WriteU16(data, sOff + 2, 72);
        for (int g = 0; g <= glyphCount; g++)
        {
            uint off = g <= glyphId ? (uint)strikeHeader : (uint)(strikeHeader + glyphRecordLen);
            WriteU32(data, sOff + 4 + g * 4, off);
        }

        int gPos = sOff + strikeHeader;
        WriteU16(data, gPos, (ushort)originX);
        WriteU16(data, gPos + 2, (ushort)originY);
        data[gPos + 4] = (byte)'p'; data[gPos + 5] = (byte)'n'; data[gPos + 6] = (byte)'g'; data[gPos + 7] = (byte)' ';
        Buffer.BlockCopy(png, 0, data, gPos + 8, png.Length);
        return data;
    }

    static (byte[] cblc, byte[] cbdt) BuildCbdtCblc(ushort glyphId, byte ppem, sbyte bearingX, sbyte bearingY, byte width, byte height, byte[] png)
    {
        // CBLC: 8-byte header + 48-byte bitmapSizeTable + 8-byte indexSubTableArray + 16-byte indexSubTable1 (2 offsets)
        var cblc = new byte[8 + 48 + 8 + 16];
        WriteU32(cblc, 0, 0x00030000); // version 3.0
        WriteU32(cblc, 4, 1);          // numSizes

        int bs = 8;
        WriteU32(cblc, bs, 56);        // indexSubTableArrayOffset
        WriteU32(cblc, bs + 4, 24);    // indexTablesSize
        WriteU32(cblc, bs + 8, 1);     // numberOfIndexSubTables
        WriteU16(cblc, bs + 40, glyphId);
        WriteU16(cblc, bs + 42, glyphId);
        cblc[bs + 44] = ppem;
        cblc[bs + 45] = ppem;

        int arr = 56;
        WriteU16(cblc, arr, glyphId);
        WriteU16(cblc, arr + 2, glyphId);
        WriteU32(cblc, arr + 4, 8);    // offset from arr to subTable

        int sub = 64;
        WriteU16(cblc, sub, 1);        // indexFormat 1
        WriteU16(cblc, sub + 2, 17);   // imageFormat 17
        WriteU32(cblc, sub + 4, 4);    // imageDataOffset in CBDT
        WriteU32(cblc, sub + 8, 0);
        WriteU32(cblc, sub + 12, (uint)(9 + png.Length));

        var cbdt = new byte[4 + 9 + png.Length];
        WriteU32(cbdt, 0, 0x00030000); // version 3.0
        cbdt[4] = height;
        cbdt[5] = width;
        cbdt[6] = (byte)bearingX;
        cbdt[7] = (byte)bearingY;
        cbdt[8] = width;
        WriteU32(cbdt, 9, (uint)png.Length);
        Buffer.BlockCopy(png, 0, cbdt, 13, png.Length);
        return (cblc, cbdt);
    }

    static void WriteU16(byte[] b, int o, ushort v) { b[o] = (byte)(v >> 8); b[o + 1] = (byte)v; }
    static void WriteU32(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

    sealed class SyntheticColorFontFace : FontFace
    {
        readonly byte[] _colr;
        readonly byte[] _cpal;
        readonly byte[] _sbix;
        readonly byte[] _cblc;
        readonly byte[] _cbdt;

        public SyntheticColorFontFace(byte[]? colr = null, byte[]? cpal = null, byte[]? sbix = null, byte[]? cblc = null, byte[]? cbdt = null)
        {
            _colr = colr ?? Array.Empty<byte>();
            _cpal = cpal ?? Array.Empty<byte>();
            _sbix = sbix ?? Array.Empty<byte>();
            _cblc = cblc ?? Array.Empty<byte>();
            _cbdt = cbdt ?? Array.Empty<byte>();
        }

        public override FontDescriptor Descriptor => new("SyntheticEmoji");
        public override FontMetrics Metrics => new()
        {
            UnitsPerEm = 1000,
            Ascender = 800,
            Descender = -200,
            XMin = 0,
            YMin = -200,
            XMax = 1000,
            YMax = 800,
        };
        public override int GlyphCount => 32;
        public override OutlineFormat OutlineFormat => OutlineFormat.TrueType;
        public override IReadOnlyList<VariationAxis> Axes => Array.Empty<VariationAxis>();

        public override ReadOnlyMemory<byte> GetTable(uint tag) => tag switch
        {
            0x434F4C52 => _colr, // 'COLR'
            0x4350414C => _cpal, // 'CPAL'
            0x73626978 => _sbix, // 'sbix'
            0x43424C43 => _cblc, // 'CBLC'
            0x43424454 => _cbdt, // 'CBDT'
            _ => ReadOnlyMemory<byte>.Empty,
        };

        public override bool TryGetGlyph(int codePoint, out ushort glyph) { glyph = 0; return false; }
        public override int GetAdvance(ushort glyph) => 1000;

        public override bool GetOutline(ushort glyph, in FontVariation variation, PathBuilder sink, in Matrix3x2 transform)
        {
            // 在设计单位（y 向下，基线在 0，em 框 [0, -1000]..[1000, 0]）生成不同大小的方块图层
            Rect r = glyph switch
            {
                10 => new Rect(0, -1000, 1000, 1000),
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

        public GlyphImage? Image { get; init; }
        public override GlyphImage? GetColorGlyph(ushort glyph, float size) => Image;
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
        public StubTexture(in GpuTextureDesc desc)
            : base(desc.Width, desc.Height, desc.Format, desc.Usage) { }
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
