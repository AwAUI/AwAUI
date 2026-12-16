using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Gpu.Frame;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;

namespace AwAUI.RenderTests;

public sealed class DirectWriteGlyphTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(2.0)]
    public void Cpu_and_gpu_record_the_same_fractional_glyph(double scale)
    {
        var run = TextScenes.Run("H", 14);
        var dc = new DrawingContext();
        dc.DrawGlyphRun(run, new Point(8.25f, 24), Color.Black);
        var list = dc.Finish();
        var cpu = new RasterContext();
        using var bitmap = new Bitmap(new PixelSize(96, 64));
        cpu.Render(list, bitmap, scale, new RenderOptions(Color.White));

        var gpu = new GlyphCache();
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        var recorder = new FrameRecorder(atlas, luts, gpu, new PathMaskCache(), null, new GpuCapabilities(4096, false));
        var target = new PixelRect(0, 0, 96, 64);
        var graph = new FrameGraph();
        recorder.Record(list, graph, target, target, scale, frame: 1, clear: null);
        Assert.True(graph.InstanceCount > 0);

        var key = new GlyphKey(run.Face, default, run.Glyphs[0], (int)(14 * scale * GlyphKey.SizeScale),
            (byte)(scale == 2 ? 2 : 1), GlyphStyle.None);
        Assert.True(cpu.GlyphCache.TryGet(key, out var a));
        Assert.True(gpu.TryGet(key, out var b));
        Assert.NotEmpty(a.Coverage!);
        Assert.Equal((a.Left, a.Top, a.Width, a.Height), (b.Left, b.Top, b.Width, b.Height));
        Assert.Equal(a.Coverage, b.Coverage);
        var native = DirectWriteGlyphRasterizer.TryRasterize(key, null);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063))
        {
            Assert.NotNull(native);
            Assert.Equal(native.Coverage, a.Coverage);
            Assert.Contains(native.Coverage!, value => value is > 0 and < 255);
        }
        else Assert.Null(native);
    }

    [Fact]
    public void Windows_lcd_uses_native_three_channel_texture_and_preserves_phase()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) return;
        var run = TextScenes.Run("A", 16);
        GlyphMask? At(byte phase) => DirectWriteGlyphRasterizer.TryRasterize(
            new GlyphKey(run.Face, default, run.Glyphs[0], 16 * GlyphKey.SizeScale, phase, GlyphStyle.Lcd), null);
        var a = At(0);
        var b = At(2);
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.Equal(3 * a.Width * a.Height, a.Coverage!.Length);
        Assert.NotEqual(a.Coverage, b.Coverage);
    }

    [Fact]
    public void Windows_chinese_collection_face_renders_at_fractional_dpi()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) return;
        var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyh.ttc");
        if (!File.Exists(path)) return; // 未安装简体中文语言包。
        var face = Text.OpenType.OpenTypeFace.Load(Text.FontSource.FromFile(path).GetData(), 1);
        Assert.True(face.TryGetGlyph('清', out ushort glyph));
        var key = new GlyphKey(face, default, glyph, 1120, 1, GlyphStyle.None); // 14px × 125%
        var native = DirectWriteGlyphRasterizer.TryRasterize(key, null);
        Assert.NotNull(native);
        Assert.Contains(native.Coverage!, a => a > 0);
        Assert.Equal(native.Coverage, new GlyphRasterizer(new Rasterizer()).Rasterize(key).Coverage);
    }

    [Fact]
    public void Native_font_file_releases_the_large_managed_buffer_after_face_collection()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) return;
        var bytes = RenderTemporaryFont();
        for (int i = 0; i < 4 && bytes.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(bytes.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference RenderTemporaryFont()
    {
        var data = ((IFontFileSource)TextScenes.Noto).FontFile.ToArray();
        Assert.True(data.Length >= 85_000);
        var face = Text.OpenType.OpenTypeFace.Load(data);
        Assert.True(face.TryGetGlyph('H', out ushort glyph));
        var key = new GlyphKey(face, default, glyph, 14 * GlyphKey.SizeScale, 0, GlyphStyle.None);
        Assert.NotNull(DirectWriteGlyphRasterizer.TryRasterize(key, null));
        return new WeakReference(data);
    }

    [Fact]
    public void Unsupported_styles_and_variations_retain_the_outline_path()
    {
        var run = TextScenes.Run("A", 16);
        var rasterizer = new GlyphRasterizer(new Rasterizer());
        foreach (var style in new[] { GlyphStyle.Aliased, GlyphStyle.SyntheticBold, GlyphStyle.SyntheticOblique, GlyphStyle.None })
        {
            var variation = style == GlyphStyle.None ? new FontVariation(new VariationSetting(0x77676874, 700)) : default;
            var key = new GlyphKey(run.Face, variation, run.Glyphs[0], 16 * GlyphKey.SizeScale, 0, style, GlyphKey.BoldScale);
            Assert.Null(DirectWriteGlyphRasterizer.TryRasterize(key, null));
            Assert.NotEmpty(rasterizer.Rasterize(key).Coverage!);
        }
    }
}
