using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;
using AwAUI.RenderTests;
using AwAUI.Rhi.Metal.Interop;
using AwAUI.Scene;

namespace AwAUI.Rhi.Metal.Tests;

/// <summary>
/// 组合根助手 <see cref="MetalRenderer"/> 与 <see cref="MetalRenderBackend"/>：后端选择、窗口交换链的呈现与捕获
/// （含 presentsWithTransaction 的呈现路径）、没有 CAMetalLayer 的表面、设备丢失后回退到软件。
/// </summary>
public class MetalRendererTests
{
    const int W = 320, H = 220;
    const double Scale = 2;
    static readonly PixelSize Device = new(640, 440);

    static DisplayList Demo(double time = 0.4) =>
        new RenderDemo.DemoScene { Time = time, Clicks = 3, Pointer = new Point(200, 150) }.Build(new Size(W, H));

    static Bitmap Software(DisplayList list) => MetalTestSupport.RenderSoftware(list, W, H, Scale);

    static unsafe Bitmap Read(RenderTarget target)
    {
        var size = target.PixelSize;
        var bmp = new Bitmap(size);
        target.ReadPixels(new PixelRect(0, 0, size.Width, size.Height), new Span<byte>((void*)bmp.Address, bmp.RowBytes * size.Height), PixelFormat.Rgba8888);
        return bmp;
    }

    static void AssertParity(Bitmap expected, Bitmap actual, string name)
    {
        var diff = ImageDiff.Compare(expected, actual);
        if (diff.MaxDiff > 64 || diff.Over8Percent > 0.3 || diff.Over24Percent > 0.02 || diff.Over2Percent > 3)
        {
            MetalTestSupport.Save(actual, name + ".gpu");
            MetalTestSupport.Save(expected, name + ".software");
            diff.SaveDiff(name);
            Assert.Fail($"{name}: {diff}");
        }
    }

    static void AssertIdentical(Bitmap expected, Bitmap actual)
    {
        Assert.Equal(expected.Size, actual.Size);
        for (int y = 0; y < expected.Height; y++)
            Assert.True(expected.GetRow(y).SequenceEqual(actual.GetRow(y)), $"row {y} differs");
    }

    [Fact]
    public void Software_is_chosen_when_gpu_is_not_preferred_or_forced_off()
    {
        using (var b = MetalRenderer.Create(preferGpu: false)) Assert.IsType<SoftwareRenderBackend>(b);
        Assert.True(MetalRenderer.SoftwareForced("software"));
        Assert.True(MetalRenderer.SoftwareForced(" Software "));
        Assert.False(MetalRenderer.SoftwareForced("gpu"));
        Assert.False(MetalRenderer.SoftwareForced(""));
        Assert.False(MetalRenderer.SoftwareForced(null));
        if (!MetalRenderer.IsSupported) Assert.Null(MetalRenderer.TryCreate());
    }

    [MetalFact]
    public void Gpu_is_chosen_when_available()
    {
        if (MetalRenderer.SoftwareForced(Environment.GetEnvironmentVariable(MetalRenderer.EnvironmentVariable))) return;
        using var backend = MetalRenderer.Create();
        var metal = Assert.IsType<MetalRenderBackend>(backend);
        Assert.True((backend.Capabilities & BackendCapabilities.Gpu) != 0);
        Assert.Equal("GPU (Metal)", backend.Name);
        Assert.False(metal.IsSoftwareFallback);
        Assert.Null(metal.FallbackReason);
    }

    [MetalFact]
    public void Offscreen_target_renders_on_the_gpu_then_falls_back_to_software_after_device_loss()
    {
        using var backend = MetalRenderer.TryCreate()!;
        var degraded = new List<string>();
        backend.Degraded += degraded.Add;
        var list = Demo();
        using var expected = Software(list);
        using var target = backend.CreateOffscreenTarget(Device, Scale);
        target.Render(list, new RenderOptions(Color.White));
        Assert.NotNull(backend.LastFrameStats);
        using (var gpu = Read(target)) AssertParity(expected, gpu, "renderer-offscreen");

        backend.SimulateDeviceLoss();
        Assert.True(backend.IsSoftwareFallback);
        Assert.Equal("Software (Metal fallback)", backend.Name);
        Assert.Equal(0, (int)(backend.Capabilities & BackendCapabilities.Gpu));
        Assert.Single(degraded, m => m.Contains("falling back to the software backend", StringComparison.Ordinal));

        // 已有目标：下一帧起由软件渲染，与软件后端逐字节相同；尺寸不变
        target.Render(list, new RenderOptions(Color.White));
        Assert.Equal(Device, target.PixelSize);
        using (var sw = Read(target)) AssertIdentical(expected, sw);
        // 回退后的局部重画（受损区域）在软件目标上照常工作
        var list2 = Demo(0.9);
        using var expected2 = Software(list2);
        target.Render(list2, new RenderOptions(Color.White));
        using (var sw2 = Read(target)) AssertIdentical(expected2, sw2);

        // 新目标直接是软件目标；再次模拟丢失不重复上报
        using var fresh = backend.CreateOffscreenTarget(Device, Scale);
        Assert.IsType<BitmapRenderTarget>(fresh);
        backend.SimulateDeviceLoss();
        Assert.Single(degraded, m => m.Contains("falling back", StringComparison.Ordinal));
    }

    [MetalFact]
    public void Window_surface_presents_to_the_layer_captures_the_drawable_and_falls_back_to_the_framebuffer()
    {
        using var backend = MetalRenderer.TryCreate()!;
        IntPtr layer;
        using (AutoreleasePool.Push())
            layer = ObjC.Retain(ObjC.Send(ObjC.Class("CAMetalLayer"), ObjC.Sel("layer")));
        try
        {
            var surface = new DualSurface(layer, Device);
            backend.CapturePresentedFrames = true;
            using var target = backend.CreateRenderTarget(surface);
            Assert.Equal(1, surface.LayerRequests);
            Assert.Equal(0, surface.Locks);
            Assert.Null(backend.ReadPresentedFrame()); // 还没有呈现过

            // 常规呈现（presentDrawable:）：读回的可绘制纹理与软件渲染一致
            var list = Demo();
            using var expected = Software(list);
            for (int i = 0; i < 3; i++) target.Render(list, new RenderOptions(Color.White));
            using (var presented = backend.ReadPresentedFrame())
            {
                Assert.NotNull(presented);
                AssertParity(expected, presented!, "renderer-presented");
            }

            // 层要求随 CA 事务呈现（平台在拖动缩放时设置）：提交 → 等待调度 → [drawable present]
            ObjC.SendBool(layer, ObjC.Sel("setPresentsWithTransaction:"), 1);
            var list2 = Demo(1.3);
            using var expected2 = Software(list2);
            target.Render(list2, new RenderOptions(Color.White));
            using (var presented2 = backend.ReadPresentedFrame()) AssertParity(expected2, presented2!, "renderer-presented-transaction");
            ObjC.SendBool(layer, ObjC.Sel("setPresentsWithTransaction:"), 0);

            // 尺寸变化：可绘制尺寸跟随
            target.Resize(new PixelSize(400, 300), Scale);
            surface.CurrentSize = new PixelSize(400, 300);
            target.Render(list, new RenderOptions(Color.White));
            using (var resized = backend.ReadPresentedFrame()) Assert.Equal(new PixelSize(400, 300), resized!.Size);

            // 设备丢失：同一表面改用帧缓冲（平台据此切回软件呈现），本帧即由软件画出
            backend.SimulateDeviceLoss();
            target.Render(list, new RenderOptions(Color.White));
            Assert.True(surface.Locks > 0);
            Assert.Null(backend.ReadPresentedFrame());
            using var expected3 = MetalTestSupport.RenderSoftware(list, 200, 150, Scale);
            AssertIdentical(expected3, surface.Framebuffer);
        }
        finally
        {
            ObjC.Release(layer);
        }
    }

    [MetalFact]
    public void Swapchain_drops_an_unpresented_drawable_when_resized()
    {
        // 一帧在取得可绘制对象之后、呈现之前失败时，交换链留着这张可绘制对象给下一帧复用；
        // 期间窗口改变了尺寸，就必须丢掉它按新尺寸重新取得，否则新一帧画进旧尺寸的纹理
        using var device = MetalDevice.Create();
        IntPtr layer;
        using (AutoreleasePool.Push())
            layer = ObjC.Retain(ObjC.Send(ObjC.Class("CAMetalLayer"), ObjC.Sel("layer")));
        try
        {
            using var swapchain = device.CreateSwapchain(layer, new PixelSize(64, 48));
            var first = swapchain.AcquireNextTexture();
            Assert.NotNull(first);
            Assert.Equal((64, 48), (first!.Width, first.Height));
            Assert.Same(first, swapchain.AcquireNextTexture()); // 尺寸不变：复用未呈现的那张
            swapchain.Resize(new PixelSize(64, 48));
            Assert.Same(first, swapchain.AcquireNextTexture());

            swapchain.Resize(new PixelSize(100, 80));
            var second = swapchain.AcquireNextTexture();
            Assert.NotNull(second);
            Assert.Equal((100, 80), (second!.Width, second.Height));
        }
        finally
        {
            ObjC.Release(layer);
        }
    }

    [MetalFact]
    public void Window_target_reports_frames_dropped_when_no_drawable_is_available()
    {
        // 交换链取不到可绘制纹理（这里用尺寸 0 模拟窗口不可见）时 Render 丢帧并经 LastFramePresented 告知调用方；
        // 恢复后下一帧呈现。设备丢失回退到软件之后恒为 true。
        using var backend = MetalRenderer.TryCreate()!;
        IntPtr layer;
        using (AutoreleasePool.Push())
            layer = ObjC.Retain(ObjC.Send(ObjC.Class("CAMetalLayer"), ObjC.Sel("layer")));
        try
        {
            var surface = new DualSurface(layer, Device);
            using var target = backend.CreateRenderTarget(surface);
            Assert.True(target.LastFramePresented);   // 第一次渲染之前
            var list = Demo();
            target.Render(list, new RenderOptions(Color.White));
            Assert.True(target.LastFramePresented);

            target.Resize(new PixelSize(0, 0), Scale);
            target.Render(list, new RenderOptions(Color.White));
            Assert.False(target.LastFramePresented);

            target.Resize(Device, Scale);
            target.Render(list, new RenderOptions(Color.White));
            Assert.True(target.LastFramePresented);

            backend.SimulateDeviceLoss();
            target.Resize(new PixelSize(0, 0), Scale);
            surface.CurrentSize = new PixelSize(8, 8);
            target.Render(list, new RenderOptions(Color.White));
            Assert.True(target.LastFramePresented);
        }
        finally
        {
            ObjC.Release(layer);
        }
    }

    [Fact]
    public void Software_and_offscreen_targets_always_report_presented_frames()
    {
        using var backend = new SoftwareRenderBackend();
        using var target = backend.CreateOffscreenTarget(new PixelSize(4, 4), 1);
        target.Render(DisplayList.Empty, new RenderOptions(Color.White));
        Assert.True(target.LastFramePresented);
    }

    [MetalFact]
    public void Surface_without_a_metal_layer_is_rendered_by_the_software_backend()
    {
        using var backend = MetalRenderer.TryCreate()!;
        var degraded = new List<string>();
        backend.Degraded += degraded.Add;
        var surface = new FramebufferOnlySurface(Device);
        using var target = backend.CreateRenderTarget(surface);
        Assert.Single(degraded);
        Assert.False(backend.IsSoftwareFallback); // 只影响这个表面
        var list = Demo();
        target.Render(list, new RenderOptions(Color.White));
        using var expected = Software(list);
        AssertIdentical(expected, surface.Framebuffer);
    }

    [Fact]
    public void MetalSwapchain_resolves_maximum_drawable_count_with_triple_buffer_default()
    {
        Assert.Equal(3UL, MetalSwapchain.ResolveMaximumDrawableCount(null));
        Assert.Equal(3UL, MetalSwapchain.ResolveMaximumDrawableCount(""));
        Assert.Equal(2UL, MetalSwapchain.ResolveMaximumDrawableCount("2"));
        Assert.Equal(2UL, MetalSwapchain.ResolveMaximumDrawableCount(" 2 "));
        Assert.Equal(3UL, MetalSwapchain.ResolveMaximumDrawableCount("3"));
        Assert.Equal(3UL, MetalSwapchain.ResolveMaximumDrawableCount("1"));
        Assert.Equal(3UL, MetalSwapchain.ResolveMaximumDrawableCount("4"));
        Assert.Equal(3UL, MetalSwapchain.ResolveMaximumDrawableCount("invalid"));
    }

    [MetalFact]
    public void MetalSwapchain_defaults_to_triple_buffering_and_honors_env_override()
    {
        string? previous = Environment.GetEnvironmentVariable(MetalSwapchain.MaxDrawablesEnvironmentVariable);
        IntPtr layer;
        using (AutoreleasePool.Push())
            layer = ObjC.Retain(ObjC.Send(ObjC.Class("CAMetalLayer"), ObjC.Sel("layer")));
        try
        {
            using var device = MetalDevice.Create();
            Environment.SetEnvironmentVariable(MetalSwapchain.MaxDrawablesEnvironmentVariable, null);
            using (var sc = device.CreateSwapchain(layer, new PixelSize(128, 128)))
            {
                Assert.Equal(3UL, sc.MaximumDrawableCount);
                Assert.Equal(3UL, ObjC.SendULong(layer, ObjC.Sel("maximumDrawableCount")));
            }

            Environment.SetEnvironmentVariable(MetalSwapchain.MaxDrawablesEnvironmentVariable, "2");
            using (var sc2 = device.CreateSwapchain(layer, new PixelSize(128, 128)))
            {
                Assert.Equal(2UL, sc2.MaximumDrawableCount);
                Assert.Equal(2UL, ObjC.SendULong(layer, ObjC.Sel("maximumDrawableCount")));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(MetalSwapchain.MaxDrawablesEnvironmentVariable, previous);
            ObjC.Release(layer);
        }
    }

    [MetalFact]
    public void TrimMemory_aggressive_reclaims_gpu_caches_and_preserves_subsequent_rendering()
    {
        using var backend = MetalRenderer.TryCreate()!;
        using var target = backend.CreateOffscreenTarget(new PixelSize(160, 120), 2.0);
        var sceneTarget = target.GetFeature<SceneRenderTarget>();
        Assert.NotNull(sceneTarget);

        static DisplayList Fill(Rect rect, Color color)
        {
            using var dc = new DrawingContext();
            dc.FillRect(rect, color);
            return dc.Finish();
        }

        var bg = Fill(new Rect(0, 0, 80, 60), Color.White);
        var card = Fill(new Rect(0, 0, 32, 24), Color.FromRgb(30, 120, 220));
        var sceneFrame = new SceneFrame(1, new PixelSize(160, 120), 2.0,
            new ContentLayer(new LayerId(1), new Rect(0, 0, 80, 60), bg,
                children: new[]
                {
                    new ContentLayer(new LayerId(2), new Rect(0, 0, 32, 24), card,
                        CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(16, 12))),
                }));

        sceneTarget!.RenderScene(sceneFrame, new RenderOptions(Color.White));
        using var sceneBefore = Read(target);
        Assert.Equal(2, backend.Gpu.Statistics.RetainedLayers);
        Assert.True(backend.Gpu.Statistics.RetainedLayerBytes > 0);

        using var img = new Bitmap(new PixelSize(24, 24));
        img.Clear(Color.FromRgb(220, 70, 50));
        var path = new PathBuilder().MoveTo(8, 8).LineTo(64, 14).LineTo(36, 52).Close().ToPath();
        using var listDc = new DrawingContext();
        listDc.PushLayer(new LayerOptions(0.6f, bounds: new Rect(4, 4, 72, 52)));
        listDc.FillRect(new Rect(4, 4, 48, 36), Color.FromRgb(40, 90, 180));
        listDc.FillRect(new Rect(20, 16, 48, 36), Color.FromRgb(180, 80, 120));
        listDc.PopLayer();
        listDc.DrawImage(img, new Rect(10, 10, 24, 24));
        listDc.FillPath(path, Color.FromRgb(20, 170, 90));
        var displayList = listDc.Finish();

        target.Render(displayList, new RenderOptions(Color.White));
        using var listBefore = Read(target);
        Assert.True(backend.Gpu.Statistics.PooledTextures > 0);
        Assert.True(backend.Gpu.Statistics.ImageTextureBytes > 0);
        Assert.True(backend.Gpu.Statistics.CachedPathMasks > 0);

        backend.TrimMemory(aggressive: true);

        Assert.Equal(0, backend.Gpu.Statistics.RetainedLayers);
        Assert.Equal(0, backend.Gpu.Statistics.RetainedLayerBytes);
        Assert.Equal(0, backend.Gpu.Statistics.PooledTextures);
        Assert.Equal(0, backend.Gpu.Statistics.ImageTextures);
        Assert.Equal(0, backend.Gpu.Statistics.ImageTextureBytes);
        Assert.Equal(0, backend.Gpu.Statistics.CachedPathMasks);
        Assert.Equal(0, backend.Device.UploadChunkCount);

        sceneTarget.RenderScene(sceneFrame, new RenderOptions(Color.White));
        using var sceneAfter = Read(target);
        AssertIdentical(sceneBefore, sceneAfter);

        target.Render(displayList, new RenderOptions(Color.White));
        using var listAfter = Read(target);
        AssertIdentical(listBefore, listAfter);
    }

    [MetalFact]
    public void Failed_submission_recycled_during_BeginCommands_aborts_encode_and_falls_back_to_software()
    {
        // 回归 #348：帧先完成录制并持有窗口常驻副本（SurfaceDamage），随后在 BeginCommands() 回收上一条 OOM 失败提交时
        // 同步触发 DeviceLost 并释放副本纹理；此时应中止本帧 GPU 编码并无缝回退到软件渲染，而不是把已释放纹理传给 setTexture: 导致 SIGSEGV。
        using var backend = MetalRenderer.TryCreate()!;
        IntPtr layer;
        using (AutoreleasePool.Push())
            layer = ObjC.Retain(ObjC.Send(ObjC.Class("CAMetalLayer"), ObjC.Sel("layer")));
        try
        {
            var surface = new DualSurface(layer, Device);
            using var target = backend.CreateRenderTarget(surface);
            var list = Demo();
            var smallDamage = new PixelRect(0, 0, 64, 64);

            // 连续渲染足够帧数使 GpuSurfaceRenderTarget 建立并复用窗口常驻副本（SteadyFrames = 3）
            for (int i = 0; i < 5; i++)
                target.Render(list, new RenderOptions(Color.White, damage: smallDamage));
            Assert.False(backend.IsSoftwareFallback);

            // 模拟上一条 GPU 提交发生 OOM 失败：它会在下一帧 Record 之后的 BeginCommands() 中被回收并同步触发 DeviceLost
            // 先排空前面五帧的真实提交。非阻塞回收遇到未完成的队首会返回，测试不能依赖 GPU 已追上 CPU。
            backend.Device.WaitIdle();
            backend.Device.EnqueueFailedSubmissionForTest();

            var list2 = Demo(0.8);
            target.Render(list2, new RenderOptions(Color.White, damage: smallDamage));
            Assert.True(backend.IsSoftwareFallback);
            Assert.True(surface.Locks > 0);
            using var expected2 = Software(list2);
            AssertIdentical(expected2, surface.Framebuffer);

            // 后续帧继续由软件后端正常渲染
            var list3 = Demo(1.2);
            target.Render(list3, new RenderOptions(Color.White));
            using var expected3 = Software(list3);
            AssertIdentical(expected3, surface.Framebuffer);
        }
        finally
        {
            ObjC.Release(layer);
        }
    }

    [MetalFact]
    public void Transient_background_failure_does_not_fall_back_to_software()
    {
        using var backend = MetalRenderer.TryCreate()!;
        using var target = backend.CreateOffscreenTarget(new PixelSize(64, 64), 1.0);
        var list = Demo();
        target.Render(list, new RenderOptions(Color.White));
        backend.Device.WaitIdle();

        // 模拟 iOS 进入后台瞬间的 MTLCommandBufferErrorNotPermitted：不应触发永久回退软件渲染
        backend.Device.EnqueueFailedSubmissionForTest("Execution of the command buffer was aborted due to an error during execution. (Background)", transient: true);

        target.Render(list, new RenderOptions(Color.White));
        Assert.False(backend.IsSoftwareFallback);
    }

    [MetalFact]
    public void TrimMemory_non_aggressive_drains_in_flight_metal_submissions()
    {
        using var backend = MetalRenderer.TryCreate()!;
        using var target = backend.CreateOffscreenTarget(new PixelSize(256, 256), 1.0);
        using var tex = backend.Device.CreateTexture(new GpuTextureDesc(16, 16, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
        using (var cl = backend.Device.BeginCommands())
        {
            cl.UploadTexture(tex, new PixelRect(0, 0, 16, 16), new byte[16 * 16 * 4], 16 * 4);
            cl.Submit();
        }
        // 进入后台时 UIHost 调用 TrimMemory(aggressive: false)，必须排空所有在途 Metal 命令缓冲
        backend.TrimMemory(aggressive: false);
        Assert.False(backend.Device.IsTextureInUse(tex));
    }

    [MetalFact]
    public void Disposed_metal_texture_zeros_handle_and_throws_managed_GpuException()
    {
        using var device = MetalDevice.Create();
        var tex = (MetalTexture)device.CreateTexture(new GpuTextureDesc(
            32, 32, GpuTextureFormat.Bgra8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled, "disposed-guard"));
        Assert.NotEqual(IntPtr.Zero, tex.Handle);
        tex.Dispose();
        Assert.Equal(IntPtr.Zero, tex.Handle);

        using var live = device.CreateTexture(new GpuTextureDesc(
            32, 32, GpuTextureFormat.Bgra8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled, "live"));
        using var cmd = device.BeginCommands();
        Assert.Throws<GpuException>(() => cmd.BeginRenderPass(new GpuRenderPassDesc(tex, GpuLoadAction.Clear, Color.Transparent)));
        Assert.Throws<GpuException>(() => cmd.CopyTexture(tex, new PixelRect(0, 0, 8, 8), live, 0, 0));
    }

    /// <summary>同时提供 CAMetalLayer 与内存帧缓冲的表面（与 AwAUI.MacOS 的窗口表面相同的能力组合）。</summary>
    sealed class DualSurface : NativeSurface, IMetalLayerSurface, IFramebufferSurface
    {
        readonly IntPtr _layer;
        public DualSurface(IntPtr layer, PixelSize size) { _layer = layer; CurrentSize = size; Framebuffer = new Bitmap(size); }
        public PixelSize CurrentSize { get; set; }
        public override PixelSize Size => CurrentSize;
        public override double Scale => 2;
        public Bitmap Framebuffer { get; private set; }
        public int LayerRequests { get; private set; }
        public int Locks { get; private set; }

        public IntPtr MetalLayer
        {
            get
            {
                LayerRequests++;
                return _layer;
            }
        }

        public ILockedFramebuffer Lock()
        {
            Locks++;
            if (Framebuffer.Size != Size)
            {
                Framebuffer.Dispose();
                Framebuffer = new Bitmap(Size);
            }
            return new Locked(Framebuffer);
        }
    }

    sealed class FramebufferOnlySurface : NativeSurface, IFramebufferSurface
    {
        public FramebufferOnlySurface(PixelSize size) { Size = size; Framebuffer = new Bitmap(size); }
        public override PixelSize Size { get; }
        public override double Scale => 2;
        public Bitmap Framebuffer { get; }
        public ILockedFramebuffer Lock() => new Locked(Framebuffer);
    }

    sealed class Locked : ILockedFramebuffer
    {
        readonly Bitmap _bitmap;
        public Locked(Bitmap bitmap) => _bitmap = bitmap;
        public IntPtr Address => _bitmap.Address;
        public PixelSize Size => _bitmap.Size;
        public int RowBytes => _bitmap.RowBytes;
        public PixelFormat Format => _bitmap.Format;
        public void Dispose() { }
    }
}
