using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Raster;
using AwAUI.Text.Testing;
using AwAUI.UI;
using Xunit.Abstractions;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>
/// 液态玻璃（issue #41）：<see cref="GlassMath"/> 的数学与 <see cref="FilterPlan"/> 的计划（不需要 Metal），
/// 以及软件后端与 Metal 着色器 glassPass 逐像素一致（圆角 / 胶囊 / 旋转 / 色散 / 高光 / 滤镜图层 / CSS 场景）。
/// </summary>
public class LiquidGlassParityTests
{
    readonly ITestOutputHelper _output;

    public LiquidGlassParityTests(ITestOutputHelper output) => _output = output;

    // ---------------------------------------------------------------- 数学（平台无关）

    [Fact]
    public void Lens_profile_is_one_at_the_edge_zero_at_the_flat_and_monotonic()
    {
        Assert.Equal(1f, GlassMath.LensProfile(0f), 4);
        Assert.Equal(0f, GlassMath.LensProfile(1f), 6);
        float prev = 2f;
        for (int i = 0; i <= 100; i++)
        {
            float f = GlassMath.LensProfile(i / 100f);
            Assert.True(f >= 0f && f <= prev + 1e-6f, $"x = {i / 100f}: {f} after {prev}");
            prev = f;
        }
    }

    [Fact]
    public void Sdf_is_exact_for_circular_corners_and_axis_aligned_edges()
    {
        var p = new float[GlassMath.Count];
        Assert.True(GlassMath.Fill(p, Matrix3x2.Identity, new RoundRect(new Rect(0, 0, 100, 60), 20), null, null));
        // 直边：到上边的距离
        GlassMath.Sdf(p, 50, 5, out float s, out float nx, out float ny);
        Assert.Equal(5f, s, 4);
        Assert.Equal((0f, -1f), (nx, ny));
        // 圆角：圆心 (20, 20)，点 (10, 10) 到圆弧的向内距离 = 20 − √200
        GlassMath.Sdf(p, 10, 10, out s, out nx, out ny);
        Assert.Equal(20f - MathF.Sqrt(200f), s, 3);
        Assert.Equal(-MathF.Sqrt(0.5f), nx, 4);
        Assert.Equal(-MathF.Sqrt(0.5f), ny, 4);
        // 形状之外为负
        GlassMath.Sdf(p, -3, 30, out s, out nx, out _);
        Assert.Equal(-3f, s, 4);
        Assert.Equal(-1f, nx);
    }

    [Fact]
    public void Reach_uses_the_largest_singular_value()
    {
        var op = FilterOperation.Refract(20, 10, 0.5f);
        Assert.Equal(16, GlassMath.DeviceReach(op, Matrix3x2.Identity));
        Assert.Equal(31, GlassMath.DeviceReach(op, Matrix3x2.CreateScale(2)));
        Assert.Equal(16, GlassMath.DeviceReach(op, Matrix3x2.CreateRotation(0.7f)));
        Assert.Equal(46, GlassMath.DeviceReach(op, Matrix3x2.CreateScale(3, 0.5f)));
    }

    [Fact]
    public void Glass_plan_keeps_the_forward_linear_transform_and_bakes_the_light_direction()
    {
        var ctm = new Matrix3x2(-1.25f, 0.15f, 0.2f, 0.85f, 180f, 11f);
        var parameters = new float[GlassMath.Count];
        Assert.True(GlassMath.Fill(parameters, ctm, new RoundRect(new Rect(0, 0, 120, 80), 12),
            FilterOperation.Refract(14, 12), FilterOperation.Specular(0.7f, 30f)));
        Assert.Equal(ctm.M11, parameters[GlassMath.ForwardM11]);
        Assert.Equal(ctm.M12, parameters[GlassMath.ForwardM12]);
        Assert.Equal(ctm.M21, parameters[GlassMath.ForwardM21]);
        Assert.Equal(ctm.M22, parameters[GlassMath.ForwardM22]);
        Assert.Equal(0.5f, parameters[GlassMath.LightX], 6);
        Assert.Equal(-MathF.Sqrt(3) / 2f, parameters[GlassMath.LightY], 6);
    }

    [Fact]
    public void Plan_fuses_refract_and_specular_and_prunes_by_reach()
    {
        var images = new List<FilterImage>();
        var passes = new List<FilterPass>();
        var shape = new RoundRect(new Rect(10, 10, 80, 40), 8);
        var filter = new Filter(FilterOperation.Refract(12, 6), FilterOperation.Specular(0.5f), FilterOperation.Specular(0.2f, 90));
        var source = new PixelRect(0, 0, 100, 60);
        int last = FilterPlan.Build(filter, Matrix3x2.Identity, source, source, images, passes, null, new PixelRect(20, 20, 10, 10), shape);
        Assert.Equal(2, passes.Count);
        Assert.True(passes[0] is GlassPass g0 && g0.Params[GlassMath.Displacement] == 6 && g0.Params[GlassMath.SpecularIntensity] == 0.5f);
        Assert.True(passes[1] is GlassPass g1 && g1.Params[GlassMath.Displacement] == 0 && g1.Params[GlassMath.SpecularIntensity] == 0.2f);
        Assert.Equal(new PixelRect(20, 20, 10, 10), images[last].Rect);
        // 第一步的输出需求 = 第二步的输出需求按读取范围外扩（第二步只有高光，读取范围 0）
        Assert.Equal(new PixelRect(20, 20, 10, 10), images[passes[0].Output].Rect);
        Assert.True(FilterPlan.PreservesOpaqueAlpha(filter));
        FilterPlan.DeviceOutset(filter, Matrix3x2.CreateScale(2), out int l, out _, out _, out _);
        Assert.Equal(13, l);

        // 没有效果的玻璃操作不产生步骤
        FilterPlan.Build(new Filter(FilterOperation.Refract(0, 10), FilterOperation.Specular(0)), Matrix3x2.Identity, source, source, images, passes, null, null, shape);
        Assert.Empty(passes);
    }

    // ---------------------------------------------------------------- 软件 ↔ Metal

    const int Width = 360, Height = 240;

    static void Backdrop(DrawingContext dc)
    {
        dc.FillRect(new Rect(0, 0, Width, Height), Color.Parse("#0f172a"));
        for (int i = 0; i < 12; i++)
        {
            var c = (i % 3) switch { 0 => "#f97316", 1 => "#22d3ee", _ => "#a3e635" };
            dc.FillRect(new Rect(i * 30, 0, 14, Height), Color.Parse(c));
        }
        for (int j = 0; j < 8; j++) dc.FillRect(new Rect(0, j * 30 + 8, Width, 4), Color.Parse("#f8fafc"));
        dc.FillEllipse(new Rect(120, 60, 120, 120), Color.Parse("#e11d48"));
    }

    static DisplayList GlassScene()
    {
        var dc = new DrawingContext();
        Backdrop(dc);
        // 圆角面板：模糊 + 折射 + 高光
        dc.DrawBackdrop(new RoundRect(new Rect(16, 16, 150, 90), 24),
            new Filter(FilterOperation.Blur(1.5f), FilterOperation.Saturate(1.4f), FilterOperation.Refract(22, 18), FilterOperation.Specular(0.7f)));
        // 胶囊：强色散
        dc.DrawBackdrop(new RoundRect(new Rect(190, 24, 150, 44), 22),
            new Filter(FilterOperation.Refract(22, 14, 0.6f), FilterOperation.Specular(0.5f, 30, 2)));
        // 椭圆角 + 负位移
        dc.DrawBackdrop(new RoundRect(new Rect(190, 90, 150, 60), new Size(40, 20), new Size(10, 30), new Size(40, 20), new Size(10, 30)),
            new Filter(FilterOperation.Refract(18, -12)));
        // 旋转的玻璃
        dc.Save();
        dc.Transform(Matrix3x2.CreateRotation(0.35f, new Vector2(90, 175)));
        dc.DrawBackdrop(new RoundRect(new Rect(30, 140, 120, 70), 18), new Filter(FilterOperation.Refract(20, 16, 0.2f), FilterOperation.Specular(0.8f, -45, 3)));
        dc.Restore();
        // A small visible region still samples the background outside the clip.
        dc.Save();
        dc.ClipRect(new Rect(26, 192, 12, 24));
        dc.DrawBackdrop(new RoundRect(new Rect(26, 178, 145, 52), 12),
            new Filter(FilterOperation.Blur(5), FilterOperation.Refract(18, 16, 0.45f)));
        dc.Restore();
        // 滤镜图层：内容自身经玻璃折射
        dc.PushLayer(new LayerOptions(1f, BlendMode.SrcOver, new Rect(190, 160, 150, 70),
            new Filter(FilterOperation.Refract(16, 12, 0.3f, new RoundRect(new Rect(200, 165, 130, 60), 16)))));
        for (int i = 0; i < 10; i++) dc.FillRect(new Rect(190 + i * 15, 160, 7, 70), Color.Parse("#fde047"));
        dc.PopLayer();
        return dc.Finish();
    }

    void AssertParity(DisplayList list, int w, int h, float scale, string file)
    {
        using var expected = MetalTestSupport.RenderSoftware(list, w, h, scale);
        using var actual = MetalTestSupport.RenderGpu(list, w, h, scale);
        MetalTestSupport.Save(actual, file + ".gpu");
        var diff = ImageDiff.Compare(expected, actual);
        _output.WriteLine($"{file}: {diff}");
        var tol = GpuParityTests.Default;
        bool ok = diff.MaxDiff <= tol.MaxDiff && diff.Over8Percent <= tol.MaxOver8Percent
                  && diff.Over24Percent <= tol.MaxOver24Percent && diff.Over2Percent <= tol.MaxOver2Percent;
        if (!ok || Environment.GetEnvironmentVariable("AWAUI_SAVE_DIFF") == "1")
        {
            MetalTestSupport.Save(expected, file + ".software");
            diff.SaveDiff(file);
        }
        Assert.True(ok, $"{file}: GPU output differs from software beyond tolerance ({diff}; tolerance {tol}). See {MetalTestSupport.OutputDir}.");
    }

    [MetalTheory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void Liquid_glass_matches_between_software_and_gpu(float scale) =>
        AssertParity(GlassScene(), Width, Height, scale, scale == 1 ? "liquid-glass" : "liquid-glass@2x");

    [MetalFact]
    public void Reflected_skewed_glass_matches_software()
    {
        var dc = new DrawingContext();
        Backdrop(dc);
        dc.Transform(new Matrix3x2(-1.05f, 0.14f, 0.22f, 0.85f, 290.25f, 16.75f));
        dc.DrawBackdrop(new RoundRect(new Rect(20, 32, 215, 112), new Size(28, 16), new Size(20, 22), new Size(5, 33), new Size(30, 10)),
            new Filter(FilterOperation.Refract(23, 16, 0.3f), FilterOperation.Specular(0.75f, 137, 8)));
        AssertParity(dc.Finish(), Width, Height, 2, "liquid-glass-reflected-skewed@2x");
    }

    [MetalTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rotated_backdrop_reuses_mask_without_reusing_background(bool opaque)
    {
        lock (MetalTestSupport.Lock)
        {
            var device = MetalTestSupport.Backend.Device;
            var size = new PixelSize(1280, 360); // Wider than a regular mask atlas page.
            var window = new PixelRect(0, 0, size.Width, size.Height);
            var clear = opaque ? Color.White : Color.Transparent;
            using var backend = new GpuRenderBackend(device, ownsDevice: false);
            using var target = (GpuRenderTarget)backend.CreateOffscreenTarget(size, 1);
            var options = new RenderOptions(clear);
            var filter = new Filter(FilterOperation.Refract(100, 17, 0.4f), FilterOperation.Specular(0.7f, -39, 3));
            target.Render(Scene(Color.Black, 0.025f), options);
            long coldUpload = target.LastFrameStats!.UploadBytes;
            target.Render(Scene(Color.Black, 0.025f), options); // Repetition promotes the large mask.
            CompareToFresh(new Color(0, 0, 1, opaque ? 1f : 0.55f), 0.025f);
            Assert.True(coldUpload - target.LastFrameStats!.UploadBytes > 1024 * 200);
            CompareToFresh(new Color(1, 0, 0, opaque ? 1f : 0.75f), 0.05f); // Changes to the transform must invalidate the mask key.

            DisplayList Scene(Color color, float angle)
            {
                var dc = new DrawingContext();
                for (int i = 0; i < 80; i++)
                    dc.FillRect(new Rect(i * 16, 0, 8, size.Height), color);
                dc.Transform(Matrix3x2.CreateRotation(angle, new Vector2(size.Width / 2f, size.Height / 2f)));
                dc.DrawBackdrop(new RoundRect(new Rect(60, 45, 1140, 270), 45), filter, opaque ? 1f : 0.75f);
                return dc.Finish();
            }

            void CompareToFresh(Color color, float angle)
            {
                var list = Scene(color, angle);
                target.Render(list, options);
                using var freshBackend = new GpuRenderBackend(device, ownsDevice: false);
                using var fresh = freshBackend.CreateOffscreenTarget(size, 1);
                fresh.Render(list, options);
                var expected = new byte[size.Width * size.Height * 4];
                var actual = new byte[expected.Length];
                fresh.ReadPixels(window, expected, PixelFormat.Rgba8888);
                target.ReadPixels(window, actual, PixelFormat.Rgba8888);
                Assert.True(expected.AsSpan().SequenceEqual(actual), "Cached backdrop mask changed the rendered pixels.");
            }
        }
    }

    const string Css = """
        root { background-color: #0b1020; }
        .page { position: relative; width: 360px; height: 240px; }
        .bg { position: absolute; inset: 0;
              background-image: repeating-linear-gradient(90deg, #f97316 0px, #f97316 12px, #0b1020 12px, #0b1020 28px),
                                radial-gradient(circle at 30% 40%, #22d3ee, transparent 60%); }
        .dot { position: absolute; left: 150px; top: 70px; width: 110px; height: 110px; border-radius: 50%; background-color: #e11d48; }
        .glass { position: absolute; left: 24px; top: 24px; width: 200px; height: 110px; border-radius: 28px;
                 background-image: linear-gradient(135deg, rgba(255,255,255,0.18), rgba(255,255,255,0.04));
                 backdrop-filter: blur(2px) saturate(160%) refract(22px 20px 0.2) specular(0.6 -45deg 3px); color: white; font-size: 12px; padding: 12px; }
        .pill { position: absolute; left: 160px; top: 160px; width: 170px; height: 52px; border-radius: 26px;
                backdrop-filter: refract(24px 16px 0.5) specular(); transform: rotate(-6deg); }
        .lens { position: absolute; left: 250px; top: 20px; width: 90px; height: 90px; border-radius: 50%;
                background-image: repeating-linear-gradient(0deg, #a3e635 0px, #a3e635 6px, #1e293b 6px, #1e293b 12px);
                filter: refract(30px 18px); }
        """;

    static DisplayList BuildCssFrame(float scale)
    {
        var pipeline = new RenderPipeline(new TestTextEngine(), includeDefaultStyleSheet: false);
        pipeline.AddStyleSheet(Css, "liquid-glass.css");
        pipeline.SetViewport(new Size(Width, Height), scale);
        var root = new UIRoot { Pipeline = pipeline, Clock = new ManualUIClock() };
        root.Mount(new Div
        {
            Class = "page",
            Children =
            [
                new Div { Class = "bg" },
                new Div { Class = "dot" },
                new Div { Class = "glass", Children = [new UI.Text("Liquid glass")] },
                new Div { Class = "pill" },
                new Div { Class = "lens" },
            ],
        });
        for (int i = 0; i < 5 && root.NeedsFrame; i++) root.RunFrame();
        return pipeline.Frame;
    }

    [MetalTheory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void Css_liquid_glass_matches_between_software_and_gpu(float scale) =>
        AssertParity(BuildCssFrame(scale), Width, Height, scale, scale == 1 ? "liquid-glass-css" : "liquid-glass-css@2x");
}
