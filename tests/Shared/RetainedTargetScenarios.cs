using System;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using AwAUI.RenderTests;

namespace AwAUI.Tests.Shared;

/// <summary>
/// 跨帧复用离屏结果（背景滤镜、大阴影）的行为，由各图形 API 的测试项目在真实设备上运行。
/// 场景取自手机底部的玻璃标签栏：页面内容在后面，玻璃条模糊它，选中透镜在玻璃条上移动。
/// </summary>
public static class RetainedTargetScenarios
{
    const int Width = 400, Height = 260;
    const double Scale = 3;
    static readonly Rect Bar = new(20, 170, 360, 62);
    static readonly Filter Frost = new(FilterOperation.Blur(13.2f), FilterOperation.Saturate(1.22f));

    /// <summary>页面内容的可变部分；每一项都落在玻璃的模糊范围内。</summary>
    public struct Page
    {
        public int Card, Gradient, Radius, Text, Image, Opacity, Far;
        public float Scroll;
    }

    static DisplayList Draw(Page page, float lens, bool shadow)
    {
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, Width, Height), Color.FromRgb(246, 247, 250));
        // 远离玻璃的内容
        dc.FillRoundRect(new RoundRect(new Rect(20, 10, 100, 30), 8), Color.FromRgb((byte)(40 + page.Far * 30), 90, 200));

        dc.Save();
        dc.Translate(0, page.Scroll);
        dc.FillRoundRect(new RoundRect(new Rect(30, 120, 150, 90), 14), Color.FromRgb((byte)(200 - page.Card * 40), 80, (byte)(60 + page.Card * 50)));
        dc.FillRect(new Rect(200, 130, 160, 40), new Paint(new LinearGradientBrush(new Point(200, 130), new Point(360, 170),
        [
            new GradientStop(0, Color.FromRgb((byte)(20 + page.Gradient * 60), 160, 90)),
            new GradientStop(1, Color.FromRgb(250, 200, (byte)(page.Gradient * 70))),
        ])));
        dc.Save();
        dc.ClipRoundRect(new RoundRect(new Rect(200, 180, 120, 60), 6 + page.Radius * 8));
        dc.FillRect(new Rect(190, 175, 140, 70), Color.FromRgb(30, 60, 140));
        dc.Restore();
        dc.StrokeRoundRect(new RoundRect(new Rect(40, 130, 60, 60), 10), Color.Black, new Stroke(2));
        var path = new PathBuilder().MoveTo(330, 180).LineTo(370, 230).LineTo(325 - page.Text * 6, 236).Close().ToPath();
        dc.FillPath(path, Color.FromRgb(180, 30, 120));
        dc.DrawImage(s_images[page.Image % s_images.Length], new Rect(110, 140, 60, 60));
        if (page.Opacity > 0)
        {
            dc.PushLayer(new LayerOptions(0.3f + page.Opacity * 0.2f, BlendMode.SrcOver, new Rect(60, 180, 90, 40)));
            dc.FillRect(new Rect(60, 180, 60, 40), Color.FromRgb(0, 120, 120));
            dc.FillRect(new Rect(90, 190, 60, 30), Color.FromRgb(120, 0, 120));
            dc.PopLayer();
        }
        dc.Restore();

        var shape = new RoundRect(Bar, 31);
        dc.DrawBackdrop(shape, Frost, 1f);
        if (shadow) dc.DrawBoxShadow(shape, new BoxShadow(0, 20, 48, 0, new Color(0, 0, 0, 0.11f)));
        dc.FillRoundRect(shape, new Color(1, 1, 1, 0.46f));
        var capsule = new RoundRect(new Rect(Bar.X + 5 + lens, Bar.Y + 5, 84, 52), 26);
        // 移动中的小阴影在烘焙与解析求值之间切换，相差可达一级；逐位比较模糊结果的场景不画它
        if (shadow) dc.DrawBoxShadow(capsule, new BoxShadow(0, 1, 2, 0, new Color(0, 0, 0, 0.04f)));
        dc.FillRoundRect(capsule, new Color(1, 1, 1, 0.6f));
        return dc.Finish();
    }

    static readonly Bitmap[] s_images = [Solid(210, 40, 40), Solid(40, 40, 210), Solid(40, 170, 60)];

    static unsafe Bitmap Solid(byte r, byte g, byte b)
    {
        var bmp = new Bitmap(new PixelSize(16, 16));
        for (int y = 0; y < 16; y++)
        {
            byte* row = (byte*)bmp.Address + y * bmp.RowBytes;
            for (int x = 0; x < 16; x++, row += 4)
            {
                bool dark = (x / 4 + y / 4) % 2 == 0;
                row[0] = dark ? (byte)(r / 2) : r;
                row[1] = dark ? (byte)(g / 2) : g;
                row[2] = dark ? (byte)(b / 2) : b;
                row[3] = 255;
            }
        }
        return bmp;
    }

    /// <summary>同一个后端连续渲染多帧；另一个后端每帧先清空全部缓存，作为「不复用」的参照。</summary>
    sealed class Rig : IDisposable
    {
        readonly GpuRenderBackend _backend, _reference;
        readonly RenderTarget _target, _referenceTarget;

        public Rig(GpuDevice device)
        {
            _backend = new GpuRenderBackend(device, ownsDevice: false);
            _reference = new GpuRenderBackend(device, ownsDevice: false);
            var size = new PixelSize((int)(Width * Scale), (int)(Height * Scale));
            _target = _backend.CreateOffscreenTarget(size, Scale);
            _referenceTarget = _reference.CreateOffscreenTarget(size, Scale);
        }

        public GpuRenderBackend Backend => _backend;
        public GpuBackendStatistics Statistics => _backend.Statistics;
        public GpuFrameStats Frame => ((GpuRenderTarget)_target).LastFrameStats!;

        public void Render(DisplayList list) => _target.Render(list, new RenderOptions(Color.White));

        /// <summary>渲染并与参照比较，返回最大通道差。</summary>
        public int RenderAndCompare(DisplayList list)
        {
            Render(list);
            _reference.TrimMemory(aggressive: true);
            _referenceTarget.Render(list, new RenderOptions(Color.White));
            return MaxDifference(Read(_target), Read(_referenceTarget));
        }

        static byte[] Read(RenderTarget target)
        {
            var size = target.PixelSize;
            var pixels = new byte[size.Width * size.Height * 4];
            target.ReadPixels(new PixelRect(0, 0, size.Width, size.Height), pixels, PixelFormat.Rgba8888);
            return pixels;
        }

        static int MaxDifference(byte[] a, byte[] b)
        {
            int max = 0;
            for (int i = 0; i < a.Length; i++) max = Math.Max(max, Math.Abs(a[i] - b[i]));
            return max;
        }

        public void Dispose()
        {
            _target.Dispose();
            _referenceTarget.Dispose();
            _backend.Dispose();
            _reference.Dispose();
        }
    }

    /// <summary>页面静止、只有透镜在动：模糊只执行一次，之后的帧只剩一个渲染通道。</summary>
    public static void Static_page_reuses_the_blur(GpuDevice device)
    {
        using var rig = new Rig(device);
        Assert.Equal(0, rig.RenderAndCompare(Draw(default, 0, shadow: false)));
        Assert.Equal((1, 0), (rig.Statistics.RetainedBackdropRenders, rig.Statistics.RetainedBackdropHits));
        int firstPasses = rig.Frame.RenderPasses;
        for (int i = 1; i <= 10; i++)
        {
            Assert.Equal(0, rig.RenderAndCompare(Draw(default, i * 7.3f, shadow: false)));
            Assert.Equal((1, i), (rig.Statistics.RetainedBackdropRenders, rig.Statistics.RetainedBackdropHits));
            Assert.Equal(0, rig.Frame.Layers);
            Assert.Equal(1, rig.Frame.RenderPasses - rig.Frame.DstCopies);
        }
        Assert.True(firstPasses > 2, $"{firstPasses}");
        // 模糊范围之外的变化不影响结果
        Assert.Equal(0, rig.RenderAndCompare(Draw(new Page { Far = 2 }, 40, shadow: false)));
        Assert.Equal(1, rig.Statistics.RetainedBackdropRenders);
    }

    /// <summary>背后内容的每一种变化都会重新模糊，像素与不复用时逐位相同；变化停止后重新命中。</summary>
    public static void Any_change_behind_the_glass_is_picked_up(GpuDevice device)
    {
        using var rig = new Rig(device);
        var random = new Random(20261222);
        var page = default(Page);
        rig.Render(Draw(page, 0, shadow: false));
        long renders = rig.Statistics.RetainedBackdropRenders;
        for (int i = 0; i < 60; i++)
        {
            switch (i % 8)
            {
                case 0: page.Card = (page.Card + 1) % 4; break;
                case 1: page.Gradient = (page.Gradient + 1) % 3; break;
                case 2: page.Radius = (page.Radius + 1) % 3; break;
                case 3: page.Text = (page.Text + 1) % 4; break;
                case 4: page.Image++; break;
                case 5: page.Opacity = (page.Opacity + 1) % 3; break;
                case 6: page.Scroll = random.Next(-30, 30) / 3f; break;
                case 7: page.Scroll += 0.4f; break;
            }
            Assert.Equal(0, rig.RenderAndCompare(Draw(page, random.Next(0, 250), shadow: false)));
            Assert.True(rig.Statistics.RetainedBackdropRenders > renders, $"change {i} was not picked up");
            Assert.Equal(0, rig.RenderAndCompare(Draw(page, random.Next(0, 250), shadow: false)));
            renders = rig.Statistics.RetainedBackdropRenders;
        }
        // 持续变化沿用同一张纹理，不会占满条目
        Assert.Equal(1, rig.Statistics.RetainedBackdrops);
        for (int i = 0; i < 5; i++) rig.Render(Draw(page, i, shadow: false));
        Assert.Equal(renders, rig.Statistics.RetainedBackdropRenders);
    }

    /// <summary>渐变查找表的行被别的渐变占用后，旧结果不会被误认为仍然有效；释放缓存后重新渲染。</summary>
    public static void Trimmed_memory_renders_again(GpuDevice device)
    {
        using var rig = new Rig(device);
        rig.Render(Draw(default, 0, shadow: true));
        rig.Render(Draw(default, 1, shadow: true));
        Assert.True(rig.Statistics.RetainedBackdropBytes > 0);
        rig.Backend.TrimMemory(aggressive: true);
        Assert.Equal((0, 0), (rig.Statistics.RetainedBackdropBytes, rig.Statistics.RetainedShadowBytes));
        Assert.InRange(rig.RenderAndCompare(Draw(default, 2, shadow: true)), 0, 1);
        rig.Backend.InvalidateDeviceResources();
        Assert.InRange(rig.RenderAndCompare(Draw(default, 3, shadow: true)), 0, 1);
    }

    /// <summary>尺寸逐帧变化的阴影不进图集（否则每帧模糊、上传一块只用一次的掩码，并淘汰仍在使用的内容）；停下来后重新烘焙。</summary>
    public static void Animated_shadow_does_not_fill_the_atlas(GpuDevice device)
    {
        static DisplayList Lens(float width)
        {
            var dc = new DrawingContext();
            var shape = new RoundRect(new Rect(20, 20, width, 52), 26);
            dc.DrawBoxShadow(shape, new BoxShadow(0, 4, 12, 0, new Color(0, 0, 0, 0.4f)));
            dc.FillRoundRect(shape, Color.White);
            return dc.Finish();
        }

        using var rig = new Rig(device);
        long instancesOnly = 0;
        for (int i = 0; i < 40; i++)
        {
            // 参照后端每次都烘焙；解析求值与它的差随阴影不透明度增大，这里（0.4）最多三级
            Assert.InRange(rig.RenderAndCompare(Lens(60 + i * 1.37f)), 0, 3);
            if (i < 3) continue;
            if (i == 3) instancesOnly = rig.Frame.UploadBytes;
            Assert.InRange(rig.Frame.UploadBytes, 1, instancesOnly * 2);
        }
        Assert.True(instancesOnly < 4096, $"{instancesOnly} bytes uploaded while animating");
        Assert.Equal(1, rig.Statistics.AtlasPages);

        rig.Render(Lens(120));
        Assert.InRange(rig.RenderAndCompare(Lens(120)), 0, 1);
        Assert.True(rig.Frame.UploadBytes > instancesOnly * 2, "a resting shadow is baked");
        rig.Render(Lens(120));
        Assert.True(rig.Frame.UploadBytes <= instancesOnly * 4, "and then reused");
    }

    /// <summary>放不进图集的大阴影：第一帧解析求值，第二帧渲染成纹理，之后只采样；与解析结果相差不超过一级。</summary>
    public static void Large_shadow_is_rendered_once(GpuDevice device)
    {
        using var rig = new Rig(device);
        rig.Render(Draw(default, 0, shadow: true));
        Assert.Equal((0, 0), (rig.Statistics.RetainedShadowRenders, rig.Statistics.RetainedShadowHits));
        for (int i = 1; i <= 8; i++)
        {
            Assert.InRange(rig.RenderAndCompare(Draw(default, i * 9, shadow: true)), 0, 1);
            Assert.Equal((1, i - 1), (rig.Statistics.RetainedShadowRenders, rig.Statistics.RetainedShadowHits));
        }
        Assert.Equal(0, rig.Frame.Layers);
    }
}
