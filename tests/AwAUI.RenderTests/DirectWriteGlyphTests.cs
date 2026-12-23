using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Render;
using AwAUI.Render.Gpu;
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
    public void Native_rasterization_can_be_disabled_on_every_backend()
    {
        using var device = new RetainedLayerTests.StubGpuDevice();
        using var byInit = new GpuRenderBackend(device, ownsDevice: false) { UseNativeGlyphRasterization = false };
        Assert.False(byInit.UseNativeGlyphRasterization);

        using var gpu = new GpuRenderBackend(device, ownsDevice: false);
        Assert.True(gpu.UseNativeGlyphRasterization);
        var off = new RenderCacheOptions { UseNativeGlyphRasterization = false }.Clone();
        gpu.ConfigureCacheOptions(off);
        Assert.False(gpu.UseNativeGlyphRasterization);
        gpu.ConfigureCacheOptions(new RenderCacheOptions());   // 未设置：保持不变
        Assert.False(gpu.UseNativeGlyphRasterization);

        using var software = new SoftwareRenderBackend();
        Assert.True(software.CreateContext().UseNativeGlyphRasterization);
        software.ConfigureCacheOptions(off);
        Assert.False(software.CreateContext().UseNativeGlyphRasterization);
    }

    [Fact]
    public void Gpu_recorder_without_native_rasterization_uses_the_outline_mask()
    {
        var run = TextScenes.Run("H", 14);
        var dc = new DrawingContext();
        dc.DrawGlyphRun(run, new Point(8, 24), Color.Black);
        var cache = new GlyphCache();
        using var atlas = new MaskAtlas(null);
        using var luts = new GradientLuts(null);
        atlas.BeginFrame(1);
        luts.BeginFrame(1);
        var recorder = new FrameRecorder(atlas, luts, cache, new PathMaskCache(), null, new GpuCapabilities(4096, false)) { UseNativeGlyphRasterization = false };
        var target = new PixelRect(0, 0, 96, 64);
        recorder.Record(dc.Finish(), new FrameGraph(), target, target, 1, frame: 1, clear: null);
        var key = new GlyphKey(run.Face, default, run.Glyphs[0], 14 * GlyphKey.SizeScale, 0, GlyphStyle.None);
        Assert.True(cache.TryGet(key, out var mask));
        var outline = new GlyphRasterizer(new Rasterizer()) { UseNativeGlyphRasterization = false }.Rasterize(key);
        Assert.Equal(outline.Coverage, mask.Coverage);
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

    static bool NativeAvailable => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063);

    const uint Wght = 0x77676874, Wdth = 0x77647468;

    static GlyphMask Outline(in GlyphKey key) =>
        new GlyphRasterizer(new Rasterizer()) { UseNativeGlyphRasterization = false }.Rasterize(key);

    static double Ink(GlyphMask mask) => mask.Coverage!.Sum(a => (double)a) / 255;

    /// <summary>某一行（相对基线）的墨迹重心 x；没有墨迹时为 NaN。</summary>
    static double Center(GlyphMask mask, int row)
    {
        double sum = 0, weighted = 0;
        for (int x = 0; x < mask.Width; x++)
        {
            byte a = mask.Coverage![(row - mask.Top) * mask.Width + x];
            sum += a;
            weighted += a * (mask.Left + x + 0.5);
        }
        return weighted / sum;
    }

    [Fact]
    public void Unsupported_styles_retain_the_outline_path()
    {
        var run = TextScenes.Run("A", 16);
        var rasterizer = new GlyphRasterizer(new Rasterizer());
        foreach (var style in new[] { GlyphStyle.Aliased, GlyphStyle.SyntheticBold, GlyphStyle.SyntheticBold | GlyphStyle.SyntheticOblique })
        {
            var key = new GlyphKey(run.Face, default, run.Glyphs[0], 16 * GlyphKey.SizeScale, 0, style, GlyphKey.BoldScale);
            Assert.Null(DirectWriteGlyphRasterizer.TryRasterize(key, null));
            Assert.NotEmpty(rasterizer.Rasterize(key).Coverage!);
        }
    }

    [Fact]
    public void Axis_values_resolve_to_complete_clamped_coordinates()
    {
        VariationAxis[] axes = { new(Wght, "Weight", 100, 400, 900), new(Wdth, "Width", 75, 100, 100) };
        DirectWriteGlyphRasterizer.AxisValue[]? Resolve(params VariationSetting[] settings)
        {
            Assert.True(DirectWriteGlyphRasterizer.TryResolveAxes(axes, new FontVariation(settings), out var values));
            return values;
        }

        // 标签按 DWRITE_FONT_AXIS_TAG 的字节序；未指定的轴取默认值，后设置者胜。
        const uint wght = 0x74686777, wdth = 0x68746477;
        Assert.Equal([new(wght, 700), new(wdth, 100)], Resolve(new(Wght, 300), new(Wght, 700))!);
        Assert.Equal([new(wght, 900), new(wdth, 75)], Resolve(new(Wdth, -5), new(Wght, 5000))!);
        // 等于默认实例：显式默认值、夹紧后的默认值、字体没有的轴。
        Assert.Null(Resolve());
        Assert.Null(Resolve(new(Wght, 400), new(Wdth, 200)));
        Assert.Null(Resolve(new VariationSetting(0x736C6E74, -10)));
        Assert.False(DirectWriteGlyphRasterizer.TryResolveAxes(axes, new FontVariation(new VariationSetting(Wght, float.NaN)), out _));
    }

    [Fact]
    public void Variation_of_a_static_font_uses_the_default_native_instance()
    {
        if (!NativeAvailable) return;
        var run = TextScenes.Run("A", 16);
        GlyphMask? With(FontVariation variation) => DirectWriteGlyphRasterizer.TryRasterize(
            new GlyphKey(run.Face, variation, run.Glyphs[0], 16 * GlyphKey.SizeScale, 0, GlyphStyle.None), null);
        Assert.Equal(With(default)!.Coverage, With(new FontVariation(new VariationSetting(Wght, 700)))!.Coverage);
    }

    [Theory]
    [InlineData(14)]
    [InlineData(21)]
    [InlineData(40)]
    public void Windows_synthetic_oblique_leans_like_the_outline(int size)
    {
        if (!NativeAvailable) return;
        var run = TextScenes.Run("l", size);
        GlyphKey Key(GlyphStyle style) => new(run.Face, default, run.Glyphs[0], size * GlyphKey.SizeScale, 0, style);
        var native = DirectWriteGlyphRasterizer.TryRasterize(Key(GlyphStyle.SyntheticOblique), null);
        Assert.NotNull(native);
        var outline = Outline(Key(GlyphStyle.SyntheticOblique));
        Assert.InRange(Ink(native) / Ink(outline), 0.8, 1.25);
        // 竖笔画的重心随高度右移，斜率与轮廓路径一致。
        int top = -size / 2, bottom = -2;
        double slope = (Center(native, top) - Center(native, bottom)) / (bottom - top);
        Assert.InRange(slope, GlyphRun.SyntheticObliqueSkew - 0.08, GlyphRun.SyntheticObliqueSkew + 0.08);
        AssertInside(native, outline);
    }

    /// <summary>墨迹不超出轮廓掩码外扩 1 px 的范围（网格对齐与滤波的余量），否则会被剔除或损伤边界切掉。</summary>
    static void AssertInside(GlyphMask native, GlyphMask outline)
    {
        Assert.True(native.Left >= outline.Left - 1 && native.Top >= outline.Top - 1
            && native.Left + native.Width <= outline.Left + outline.Width + 1
            && native.Top + native.Height <= outline.Top + outline.Height + 1,
            $"native ({native.Left}, {native.Top}, {native.Width}, {native.Height}) vs outline ({outline.Left}, {outline.Top}, {outline.Width}, {outline.Height})");
    }

    static Text.OpenType.OpenTypeFace? WindowsFont(string file, int index = 0)
    {
        var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file);
        return File.Exists(path) ? Text.OpenType.OpenTypeFace.Load(Text.FontSource.FromFile(path).GetData(), index) : null;
    }

    [Fact]
    public void Windows_variable_font_instances_follow_the_axis_values()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) || WindowsFont("bahnschrift.ttf") is not { } face) return;
        Assert.True(face.TryGetGlyph('H', out ushort glyph));
        GlyphKey Key(float weight) => new(face, new FontVariation(new VariationSetting(Wght, weight)), glyph, 40 * GlyphKey.SizeScale, 0, GlyphStyle.None);
        double last = 0;
        foreach (float weight in new[] { 300f, 400f, 550f, 700f })
        {
            var native = DirectWriteGlyphRasterizer.TryRasterize(Key(weight), null);
            Assert.NotNull(native);
            var outline = Outline(Key(weight));
            Assert.InRange(Ink(native) / Ink(outline), 0.85, 1.15);
            AssertInside(native, outline);
            Assert.True(Ink(native) > last);
            last = Ink(native);
        }

        // 轴动画：取值远多于缓存上限，多线程同时淘汰，结果仍与单独光栅化一致。
        var expected = DirectWriteGlyphRasterizer.TryRasterize(Key(550), null)!.Coverage;
        Parallel.For(0, 400, i =>
        {
            Assert.NotNull(DirectWriteGlyphRasterizer.TryRasterize(Key(300 + i % 100 * 4), null));
            if (i % 4 == 0) Assert.Equal(expected, DirectWriteGlyphRasterizer.TryRasterize(Key(550), null)!.Coverage);
        });
    }

    /// <summary>
    /// 在 Windows 上设置 AWAUI_DIRECTWRITE_SHEET=目录 时输出对比图：普通、合成斜体、可变字重与合成粗体，
    /// 每组依次为 DirectWrite 与轮廓路径，缩放 100% / 150% / 200%。供人工比较，不作断言。
    /// </summary>
    [Fact]
    public void Write_comparison_sheet()
    {
        if (!NativeAvailable || Environment.GetEnvironmentVariable("AWAUI_DIRECTWRITE_SHEET") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        var fonts = new List<(string Name, FontFace Face, string Text, float Weight)>
        {
            ("noto", TextScenes.Noto, "Hamburgefonstiv 0123 illness", 0),
        };
        void Add(string file, int index, string text, float weight = 0)
        {
            if (WindowsFont(file, index) is { } face) fonts.Add((System.IO.Path.GetFileNameWithoutExtension(file), face, text, weight));
        }
        Add("segoeui.ttf", 0, "Hamburgefonstiv 0123 illness");
        Add("bahnschrift.ttf", 0, "Hamburgefonstiv 0123 illness", 700);
        Add("SegUIVar.ttf", 0, "Hamburgefonstiv 0123 illness", 700);
        Add("msyh.ttc", 0, "中文字体混排清晰度量贯彻");
        Add("simsun.ttc", 0, "中文字体混排清晰度量贯彻");
        Add("YuGothM.ttc", 0, "中文字体混排清晰度日本語");

        foreach (var (name, face, text, weight) in fonts)
            foreach (float scale in new[] { 1f, 1.5f, 2f })
            {
                const int width = 830, rowHeight = 44;
                var rows = new List<(string Label, GlyphStyle Style, bool Native, FontVariation Variation)>();
                void Pair(string label, GlyphStyle style, FontVariation variation = default)
                {
                    rows.Add((label + " DW", style, true, variation));
                    rows.Add((label + " outline", style, false, variation));
                }
                Pair("normal", GlyphStyle.None);
                Pair("oblique", GlyphStyle.SyntheticOblique);
                if (weight > 0) Pair("wght " + weight, GlyphStyle.None, new FontVariation(new VariationSetting(Wght, weight)));
                Pair("bold", GlyphStyle.SyntheticBold);
                var pixels = new byte[width * rowHeight * rows.Count * 4];
                Array.Fill(pixels, (byte)255);

                void Line(FontFace font, string s, float size, float deviceScale, GlyphStyle style, bool native, FontVariation variation, float x, int baseline)
                {
                    foreach (char c in s)
                    {
                        if (!font.TryGetGlyph(c, out ushort glyph)) continue;
                        float deviceSize = size * deviceScale;
                        int ix = (int)MathF.Floor(x), phase = Math.Min((int)((x - ix) * 4 + 0.5f), 3);
                        int bold = (int)(GlyphRun.GetSyntheticBoldExtent(size) * deviceScale * GlyphKey.BoldScale + 0.5f);
                        var key = new GlyphKey(font, variation, glyph, (int)(deviceSize * GlyphKey.SizeScale + 0.5f), (byte)phase, style, bold);
                        var mask = (native ? DirectWriteGlyphRasterizer.TryRasterize(key, null, simulateBold: true) : null) ?? Outline(key);
                        for (int i = 0; mask.Coverage is { } coverage && i < coverage.Length; i++)
                        {
                            int px = ix + mask.Left + i % mask.Width, py = baseline + mask.Top + i / mask.Width;
                            if (px < 0 || px >= width || py < 0 || py >= pixels.Length / 4 / width) continue;
                            for (int channel = 0; channel < 3; channel++)
                            {
                                ref byte p = ref pixels[(py * width + px) * 4 + channel];
                                p = (byte)(p * (255 - coverage[i]) / 255);
                            }
                        }
                        x += font.GetAdvance(glyph) * deviceSize / font.Metrics.UnitsPerEm;
                    }
                }
                for (int r = 0; r < rows.Count; r++)
                {
                    var (label, style, native, variation) = rows[r];
                    int baseline = r * rowHeight + 30;
                    Line(TextScenes.Noto, label, 11, 1, GlyphStyle.None, false, default, 4, baseline);
                    float x = 110;
                    foreach (float size in new[] { 12f, 14f })
                    {
                        Line(face, text[..Math.Min(text.Length, 20)], size, scale, style, native, variation, x, baseline);
                        x += 360;
                    }
                }
                using var bitmap = Bitmap.FromRgbaUnpremultiplied(pixels, new PixelSize(width, rowHeight * rows.Count));
                Imaging.PngCodec.Save(bitmap, System.IO.Path.Combine(directory, $"{name}@{scale * 100}.png"));
            }
    }

    // gasp：版本、区间数，再逐区间（最大 ppem、行为位）。0x0008 为 SYMMETRIC_SMOOTHING。
    static byte[] Gasp(ushort version, params (ushort MaxPpem, ushort Flags)[] ranges)
    {
        var data = new byte[4 + 4 * ranges.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data, version);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), (ushort)ranges.Length);
        for (int i = 0; i < ranges.Length; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4 + 4 * i), ranges[i].MaxPpem);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6 + 4 * i), ranges[i].Flags);
        }
        return data;
    }

    static byte[] Maxp(ushort instructions)
    {
        var data = new byte[32];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(data, 0x00010000);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(26), instructions);
        return data;
    }

    [Theory]
    // 1 版 gasp 优先：区间内没有对称平滑位时，超过 20 px 仍用 NATURAL 对齐横画（#56：150% 下的 14–20px 中文）。
    [InlineData(21f, false)]
    [InlineData(22.5f, false)]
    [InlineData(30f, false)]
    [InlineData(48f, true)]
    // 区间上界包含在内；字号先取整到 1/64 px 再四舍五入到 ppem。
    [InlineData(40f, false)]
    [InlineData(40.49f, false)]
    [InlineData(40.5f, true)]
    // 不在任何区间（超出最后一个上界）时退回 20 px 规则。
    [InlineData(70000f, true)]
    public void Gasp_version_one_decides_symmetric_smoothing_per_size(float size, bool symmetric) =>
        Assert.Equal(symmetric, DirectWriteGlyphRasterizer.UseSymmetricRendering(
            Gasp(1, (8, 0x0002), (40, 0x0007), (65534, 0x000F)), Maxp(500), size));

    [Theory]
    [InlineData(18f, 500, false)]   // 带指令的小字：NATURAL
    [InlineData(20f, 500, false)]
    [InlineData(20.5f, 500, true)]  // 超过 20 px：NATURAL_SYMMETRIC
    [InlineData(12f, 0, true)]      // 没有字节码 hinting：始终对称
    public void Without_version_one_gasp_twenty_pixels_and_hinting_decide(float size, int instructions, bool symmetric)
    {
        var maxp = Maxp((ushort)instructions);
        Assert.Equal(symmetric, DirectWriteGlyphRasterizer.UseSymmetricRendering(default, maxp, size));
        // 0 版 gasp 不参与选择（与 Skia 一致），损坏的表也一样。
        Assert.Equal(symmetric, DirectWriteGlyphRasterizer.UseSymmetricRendering(Gasp(0, (65535, 0x000F)), maxp, size));
        Assert.Equal(symmetric, DirectWriteGlyphRasterizer.UseSymmetricRendering(Gasp(1, (65535, 0x000F))[..6], maxp, size));
    }

    [Fact]
    public void Cff_maxp_counts_as_unhinted()
    {
        var cff = new byte[6];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(cff, 0x00005000);
        Assert.True(DirectWriteGlyphRasterizer.UseSymmetricRendering(default, cff, 12f));
    }
}
