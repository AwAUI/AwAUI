using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;
using AwAUI.RenderTests;

namespace AwAUI.Rhi.D3D11.Tests;

/// <summary>
/// 组合根助手 <see cref="D3D11Renderer"/> 与 <see cref="D3D11RenderBackend"/> 的真实 Windows 行为：
/// 用原始 <c>CreateWindowExW</c> 创建 HWND，走 DXGI 翻转模型交换链的创建 / 调整尺寸 / 取得后备缓冲 / 呈现，
/// 以及设备丢失后回退到软件后端。SSH 会话没有交互式桌面：窗口不会被合成，因此只验证 HRESULT 路径与离屏回读。
/// </summary>
public class D3D11RendererRuntimeTests
{
    const int W = 320, H = 220;
    const double Scale = 2;
    static readonly PixelSize Device = new(640, 440);

    static DisplayList Demo(double time = 0.4) =>
        new RenderDemo.DemoScene { Time = time, Clicks = 3, Pointer = new Point(200, 150) }.Build(new Size(W, H));

    static Bitmap Software(DisplayList list) => D3D11TestSupport.RenderSoftware(list, W, H, Scale);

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
            D3D11TestSupport.Save(actual, name + ".gpu");
            D3D11TestSupport.Save(expected, name + ".software");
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
        using (var b = D3D11Renderer.Create(preferGpu: false)) Assert.IsType<SoftwareRenderBackend>(b);
        Assert.True(D3D11Renderer.SoftwareForced("software"));
        Assert.True(D3D11Renderer.SoftwareForced(" Software "));
        Assert.False(D3D11Renderer.SoftwareForced("gpu"));
        Assert.False(D3D11Renderer.SoftwareForced(""));
        Assert.False(D3D11Renderer.SoftwareForced(null));
        if (!D3D11Renderer.IsSupported) Assert.Null(D3D11Renderer.TryCreate());
    }

    [Fact]
    public void Ordinary_shaders_match_the_precompiled_source_stamp() =>
        Assert.Equal(D3D11Shaders.BytecodeSourceHash, D3D11Shaders.SourceHash(D3D11Shaders.Source));

    [D3D11Fact]
    public void Liquid_glass_compiles_and_matches_software()
    {
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, W, H), Color.White);
        dc.FillRect(new Rect(0, 0, 64, H), Color.Parse("#f43f5e"));
        dc.DrawBackdrop(new RoundRect(new Rect(70, 40, 180, 130), 28), new Filter(
            FilterOperation.Blur(1.5f), FilterOperation.Refract(28, 20, 0.3f), FilterOperation.Specular(0.6f)));
        var list = dc.Finish();
        using var expected = Software(list);
        using var backend = D3D11Renderer.TryCreate()!;
        using var target = backend.CreateOffscreenTarget(Device, Scale);
        target.Render(list, new RenderOptions(Color.White));
        backend.WaitForGpu();
        Assert.False(backend.IsSoftwareFallback);
        using var actual = Read(target);
        AssertParity(expected, actual, "liquid-glass-d3d11");
    }

    [D3D11Fact]
    public void Gpu_is_chosen_when_available()
    {
        if (D3D11Renderer.SoftwareForced(Environment.GetEnvironmentVariable(D3D11Renderer.EnvironmentVariable))) return;
        using var backend = D3D11Renderer.Create();
        var d3d = Assert.IsType<D3D11RenderBackend>(backend);
        Assert.True((backend.Capabilities & BackendCapabilities.Gpu) != 0);
        Assert.Equal("GPU (Direct3D 11)", backend.Name);
        Assert.False(d3d.IsSoftwareFallback);
        Assert.Null(d3d.FallbackReason);
        System.Console.WriteLine($"D3D11 render backend adapter: {d3d.Device.Name}");
    }

    [D3D11Fact]
    public void Offscreen_target_renders_on_the_gpu_then_falls_back_to_software_after_device_loss()
    {
        using var backend = D3D11Renderer.TryCreate()!;
        var degraded = new List<string>();
        backend.Degraded += degraded.Add;
        var list = Demo();
        using var expected = Software(list);
        using var target = backend.CreateOffscreenTarget(Device, Scale);
        target.Render(list, new RenderOptions(Color.White));
        Assert.NotNull(backend.LastFrameStats);
        backend.WaitForGpu();
        using (var gpu = Read(target)) AssertParity(expected, gpu, "renderer-offscreen");

        backend.SimulateDeviceLoss();
        Assert.True(backend.IsSoftwareFallback);
        Assert.Equal("Software (Direct3D 11 fallback)", backend.Name);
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

    /// <summary>SSH 会话（无交互式桌面）里 DXGI 无法为 HWND 创建交换链：0x887A0022 / 0x887A0004。</summary>
    static bool IsNoDesktopSwapchainError(GpuException e) =>
        e.Message.Contains("0x887A0022", StringComparison.Ordinal)     // DXGI_ERROR_NOT_CURRENTLY_AVAILABLE
        || e.Message.Contains("0x887A0004", StringComparison.Ordinal); // DXGI_ERROR_UNSUPPORTED

    [D3D11Fact]
    public void Window_surface_creates_acquires_resizes_and_presents_a_swapchain()
    {
        using var window = new TestWindow(Device.Width, Device.Height);
        using var device = D3D11Device.Create();
        GpuSwapchain swapchain;
        try
        {
            swapchain = device.CreateSwapchain(window);
        }
        catch (GpuException e) when (IsNoDesktopSwapchainError(e))
        {
            // SSH 会话没有交互式桌面：DXGI 无法为该 HWND 创建交换链。离屏路径（其它测试）已经验证像素；
            // 这里确认失败经 GpuException 明确上报（带原始 HRESULT），且设备仍可用于离屏渲染。
            Assert.Contains("swapchain", e.Message, StringComparison.OrdinalIgnoreCase);
            using var probe = device.CreateTexture(new GpuTextureDesc(4, 4, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
            using (var commands = device.BeginCommands())
            {
                commands.BeginRenderPass(new GpuRenderPassDesc(probe, GpuLoadAction.Clear, Color.White)).End();
                commands.Submit().Wait();
            }
            System.Console.WriteLine("DXGI swapchain unavailable in this session (no interactive desktop): " + e.Message);
            return;
        }
        using (swapchain)
        {
            Assert.Equal(GpuTextureFormat.Bgra8Unorm, swapchain.Format);
            Assert.Equal(Device, swapchain.Size);

            var list = Demo();
            using var expected = Software(list);

            // 1. 直接回读后备缓冲：呈现前在同一个命令列表里画一个全屏四边形并回读（BGRA8）。
            var texture = swapchain.AcquireNextTexture()!;
            Assert.NotNull(texture);
            Assert.Same(texture, swapchain.AcquireNextTexture());   // 未呈现：复用同一张
            using var dummy = device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
            var inst = new GpuQuadInstance
            {
                Bounds = new(0, 0, texture!.Width, texture.Height),
                Shape = new(0, 0, texture.Width, texture.Height),
                Color = new(0, 1, 0, 1),
            };
            var uniforms = new GpuQuadUniforms { Target = new(0, 0, 2f / texture.Width, 2f / texture.Height) };
            using (var commands = device.BeginCommands())
            {
                var range = commands.Upload(MemoryMarshal.AsBytes(new[] { inst }.AsSpan()));
                var pass = commands.BeginRenderPass(new GpuRenderPassDesc(texture, GpuLoadAction.Clear, new Color(0, 0, 0, 1)));
                pass.SetPipeline(GpuPipelineKind.Quad, GpuBlendState.Replace);
                pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                pass.SetUniforms(GpuQuadUniforms.Slot, MemoryMarshal.AsBytes(new[] { uniforms }.AsSpan()));
                for (int s = 0; s < 4; s++) pass.SetTexture(s, dummy);
                pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
                pass.End();
                var readback = commands.ReadTexture(texture, new PixelRect(0, 0, texture.Width, texture.Height));
                commands.Present(swapchain);
                commands.Submit().Wait();
                using (readback)
                {
                    var bgra = new Bitmap(new PixelSize(texture.Width, texture.Height), PixelFormat.Bgra8888);
                    unsafe { readback.CopyTo(new Span<byte>((void*)bgra.Address, bgra.RowBytes * bgra.Height), bgra.RowBytes); }
                    var px = bgra.GetRow(10).Slice(10 * 4, 4).ToArray();
                    Assert.Equal(0, px[0]);     // B
                    Assert.Equal(255, px[1]);   // G
                    Assert.Equal(0, px[2]);     // R
                    Assert.Equal(255, px[3]);   // A
                }
            }

            // 2. 公开路径：NativeSurface 提供 IWin32WindowSurface → RenderTarget；渲染 + 回读（重画到离屏）
            using var gpu = new GpuRenderBackend(device, ownsDevice: false);
            using var target = gpu.CreateRenderTarget(swapchain, Scale);
            for (int i = 0; i < 3; i++) target.Render(list, new RenderOptions(Color.White));
            Assert.True(target.LastFramePresented);
            ((GpuRenderTarget)target).WaitForGpu();
            using (var shot = Read(target)) AssertParity(expected, shot, "swapchain-target");

            // 3. 调整尺寸：交换链 ResizeBuffers 成功（无 HRESULT 异常），新尺寸的后备缓冲可用
            var resized = new PixelSize(400, 300);
            target.Resize(resized, Scale);
            window.CurrentSize = resized;
            Assert.Equal(resized, swapchain.Size);
            target.Render(list, new RenderOptions(Color.White));
            Assert.Equal(resized, target.PixelSize);
            Assert.True(target.LastFramePresented);
            ((GpuRenderTarget)target).WaitForGpu();
            using var resizedShot = Read(target);
            Assert.Equal(resized, resizedShot.Size);

            // 4. 尺寸为 0：取不到后备缓冲，帧被丢弃
            target.Resize(new PixelSize(0, 0), Scale);
            window.CurrentSize = new PixelSize(0, 0);
            target.Render(list, new RenderOptions(Color.White));
            Assert.False(target.LastFramePresented);

            // 5. 恢复尺寸后重新取得并呈现
            target.Resize(resized, Scale);
            window.CurrentSize = resized;
            target.Render(list, new RenderOptions(Color.White));
            Assert.True(target.LastFramePresented);
        }
    }

    [D3D11Theory]
    [InlineData(false, LcdPixelGeometry.Rgb)]
    [InlineData(false, LcdPixelGeometry.Bgr)]
    [InlineData(true, LcdPixelGeometry.Rgb)]
    public void Window_target_uses_the_lcd_geometry_of_its_surface(bool deferred, LcdPixelGeometry geometry)
    {
        var size = new PixelSize(320, 96);
        using var window = new TestWindow(size.Width, size.Height) { LcdPixelGeometry = geometry };
        // 延迟初始化：创建渲染目标时设备尚未就绪，交换链到首次 Render 才创建，走的是另一处调用。
        var init = new TaskCompletionSource<(D3D11Device?, GpuRenderBackend?, string?)>();
        using var backend = deferred ? new D3D11RenderBackend(init.Task) : D3D11Renderer.TryCreate()!;
        using var target = backend.CreateRenderTarget(window);
        if (deferred)
        {
            var device = D3D11Device.Create();
            init.SetResult((device, new GpuRenderBackend(device, ownsDevice: true), null));
        }

        var dc = new DrawingContext();
        dc.DrawGlyphRun(TextScenes.Run("Hamburg 0123", 13), new Point(6.25f, 24), Color.Black);
        var list = dc.Finish();
        target.Render(list, new RenderOptions(Color.White));
        if (backend.IsSoftwareFallback)
        {
            // SSH 会话没有交互式桌面：DXGI 无法为该 HWND 创建交换链，没有 GPU 窗口可测。
            Assert.True(IsNoDesktopSwapchainError(new GpuException(backend.FallbackReason!)), backend.FallbackReason);
            return;
        }

        using var expected = new Bitmap(size, PixelFormat.Rgba8888);
        new RasterContext { MaxThreads = 1 }.Render(list, expected, 1, new RenderOptions(Color.White), geometry);
        Assert.True(HasColorFringes(expected));
        using (var lcd = Read(target))
        {
            Assert.True(HasColorFringes(lcd));
            var diff = ImageDiff.Compare(expected, lcd);
            Assert.True(diff.MaxDiff <= 1, diff.ToString());
        }

        window.LcdPixelGeometry = LcdPixelGeometry.Unknown;
        target.Render(list, new RenderOptions(Color.White));
        using var gray = Read(target);
        Assert.False(HasColorFringes(gray));
    }

    static bool HasColorFringes(Bitmap bitmap)
    {
        for (int y = 0; y < bitmap.Height; y++)
        {
            var row = bitmap.GetRow(y);
            for (int i = 0; i < bitmap.Width * 4; i += 4)
                if (row[i] != row[i + 1] || row[i + 1] != row[i + 2]) return true;
        }
        return false;
    }

    [D3D11Fact]
    public void Surface_without_an_hwnd_is_rendered_by_the_software_backend()
    {
        using var backend = D3D11Renderer.TryCreate()!;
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

    /// <summary>原始 Win32 顶层窗口（不显示：SSH 会话没有交互式桌面，DXGI 仍然可以创建交换链）。</summary>
    sealed unsafe class TestWindow : NativeSurface, IWin32WindowSurface, ISoftwareLcdTextSurface, IDisposable
    {
        const uint WS_OVERLAPPEDWINDOW = 0x00CF0000;
        const int SW_SHOWNOACTIVATE = 4;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern ushort RegisterClassW(ref WNDCLASSW lpWndClass);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
            int x, int y, int w, int h, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool UnregisterClassW(string className, IntPtr hInstance);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? name);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int cmd);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSW
        {
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
        }

        // 默认窗口过程：DefWindowProc 的必要部分（没有消息循环，窗口不显示）
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        static readonly WndProc s_wndProc = DefWindowProcW;
        static readonly string s_className = "AwAUI.D3D11.Tests." + Guid.NewGuid().ToString("N");
        static bool s_registered;

        public TestWindow(int width, int height)
        {
            if (!s_registered)
            {
                var wc = new WNDCLASSW
                {
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProc),
                    hInstance = GetModuleHandleW(null),
                    lpszClassName = s_className,
                };
                if (RegisterClassW(ref wc) == 0) throw new InvalidOperationException("RegisterClassW failed.");
                s_registered = true;
            }
            Hwnd = CreateWindowExW(0, s_className, "AwAUI D3D11 test", WS_OVERLAPPEDWINDOW, 0, 0, width, height, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
            if (Hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowExW failed: " + Marshal.GetLastWin32Error());
            ShowWindow(Hwnd, SW_SHOWNOACTIVATE);
            CurrentSize = new PixelSize(width, height);
        }

        public IntPtr Hwnd { get; private set; }

        public LcdPixelGeometry LcdPixelGeometry { get; set; }

        /// <summary>交换链看到的后备缓冲尺寸（测试里模拟窗口大小变化）。</summary>
        public PixelSize CurrentSize { get; set; }

        public override PixelSize Size => CurrentSize;
        public override double Scale => 1;

        public void Dispose()
        {
            if (Hwnd != IntPtr.Zero)
            {
                DestroyWindow(Hwnd);
                Hwnd = IntPtr.Zero;
            }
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
