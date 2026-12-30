using System;
using System.Globalization;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Metal.Interop;
using static AwAUI.Rhi.Metal.Interop.ObjC;

namespace AwAUI.Rhi.Metal;

/// <summary>
/// 基于 CAMetalLayer 的交换链。层由平台窗口创建并挂在 NSView 上（AwAUI.MacOS 把它作为子层铺满视图的后备层，
/// 并负责 <c>frame</c> 与 <c>contentsScale</c>）；这里只配置设备、像素格式（BGRA8Unorm）与可绘制尺寸，每帧取 nextDrawable。
/// <c>framebufferOnly</c> 在支持片上 Framebuffer Fetch 的 Apple TBDR GPU 上默认开启，以启用无损帧缓冲压缩并节省内存带宽；
/// 本帧需要读回或开启 <see cref="CapturePresentedFrames"/> 时动态关闭。显式启用低内存合成时，
/// 首次处理兼容的纯色批次后保持可写，未使用分块合成的窗口继续沿用默认设置。
/// <para>
/// 呈现方式跟随层的 <c>presentsWithTransaction</c>（由平台层设置，例如 AwAUI.MacOS 在拖动缩放期间打开）：关闭时命令缓冲
/// <c>presentDrawable:</c>（GPU 完成后异步上屏）；打开时提交后等待命令缓冲被调度，再在调用线程上 <c>[drawable present]</c>，
/// 让新帧与当前 Core Animation 事务（例如窗口的新尺寸）一起上屏。
/// </para>
/// </summary>
public sealed class MetalSwapchain : GpuSwapchain, ISolidFrameSurface
{
    /// <summary>
    /// 覆盖 CAMetalLayer 可绘制缓冲数量的环境变量名（支持 <c>2</c> 或 <c>3</c>）。
    /// 默认采用三缓冲（<c>3</c>），避免 macOS 60Hz/120Hz ProMotion 连续滚动与动画期间主线程在 <c>nextDrawable</c> 阻塞；
    /// 极端省显存场景可设为 <c>2</c> 切换双缓冲。
    /// </summary>
    public const string MaxDrawablesEnvironmentVariable = "AWAUI_METAL_MAX_DRAWABLES";

    readonly MetalDevice _device;
    readonly IntPtr _layer;
    PixelSize _size;
    IntPtr _drawable;
    MetalTexture? _texture;
    bool _framebufferOnly;
    bool _solidFrames;
    bool _needsFramebufferRead;
    bool _capturePresentedFrames;

    internal MetalSwapchain(MetalDevice device, IntPtr layer, PixelSize size)
    {
        _device = device;
        _layer = Retain(layer);
        SendVoid(_layer, Sel("setDevice:"), device.Handle);
        SendVoid(_layer, Sel("setPixelFormat:"), Mtl.PixelFormatBgra8Unorm);
        _framebufferOnly = device.Capabilities.SupportsFramebufferFetch;
        SendBool(_layer, MetalSelectors.SetFramebufferOnly, _framebufferOnly ? (byte)1 : (byte)0);
        // 默认三缓冲（3UL）以消除连续帧在 nextDrawable 上的主线程阻塞；可通过 AWAUI_METAL_MAX_DRAWABLES=2 切回双缓冲
        MaximumDrawableCount = ReadMaximumDrawableCount();
        SendVoid(_layer, Sel("setMaximumDrawableCount:"), MaximumDrawableCount);
        Resize(size);
    }

    /// <summary>配置给 CAMetalLayer 的 <c>maximumDrawableCount</c>（2 或 3）。</summary>
    internal ulong MaximumDrawableCount { get; }

    internal static ulong ResolveMaximumDrawableCount(string? value)
    {
        if (value is not null
            && ulong.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong count)
            && (count == 2UL || count == 3UL))
        {
            return count;
        }
        return 3UL;
    }

    static ulong ReadMaximumDrawableCount()
    {
        try { return ResolveMaximumDrawableCount(Environment.GetEnvironmentVariable(MaxDrawablesEnvironmentVariable)); }
        catch (System.Security.SecurityException) { return 3UL; }
    }

    /// <summary>CAMetalLayer* 指针。</summary>
    public IntPtr Layer => _layer;

    public override PixelSize Size => _size;
    public override GpuTextureFormat Format => GpuTextureFormat.Bgra8Unorm;

    /// <summary>是否与显示器同步呈现（CAMetalLayer.displaySyncEnabled，默认开）。关闭后用于测量不受刷新率限制的帧时间。</summary>
    public bool DisplaySync
    {
        get => _displaySync;
        set
        {
            _displaySync = value;
            SendBool(_layer, Sel("setDisplaySyncEnabled:"), value ? (byte)1 : (byte)0);
        }
    }

    bool _displaySync = true;

    /// <summary>
    /// 最近一次 <c>nextDrawable</c> 的耗时（诊断）。三张可绘制纹理都还在使用（GPU 或显示器尚未释放）时它会阻塞，
    /// 这段时间是等待而不是 CPU 工作，测量每帧 CPU 耗时时应扣除。
    /// </summary>
    public TimeSpan LastAcquireTime { get; private set; }

    /// <summary>层当前是否要求随 Core Animation 事务呈现（每帧读取，平台层可随时切换）。</summary>
    internal bool PresentsWithTransaction => SendByte(_layer, MetalSelectors.PresentsWithTransaction) != 0;

    /// <summary>
    /// 诊断：为 true 时每次呈现前把可绘制纹理复制到回读缓冲（每帧多一次整帧 blit），<see cref="ReadPresentedFrame"/> 读回最近呈现的那一帧。
    /// 用于在无法截屏的环境里自检窗口里实际呈现的像素。
    /// </summary>
    public bool CapturePresentedFrames
    {
        get => _capturePresentedFrames;
        set
        {
            _capturePresentedFrames = value;
            SyncFramebufferOnly();
        }
    }

    public override void PrepareForFrame(bool needsFramebufferRead)
    {
        _needsFramebufferRead = needsFramebufferRead;
        SyncFramebufferOnly();
    }

    int ISolidFrameSurface.PendingSolidInstanceLimit =>
        !_solidFrames && _device.ComputeSolidEnabled
        && MetalCommandList.TryGetSolidGrid(_size.Width, _size.Height, out _, out _)
            ? MetalCommandList.MaxSolidInstances : 0;

    void ISolidFrameSurface.EnableSolidFrames()
    {
        // 只在首个兼容批次进入可写模式。混合内容不逐帧切换图层属性或丢弃已取得的 drawable。
        if (_device.GetComputeSolidPipeline() == IntPtr.Zero) return;
        _solidFrames = true;
        SyncFramebufferOnly();
    }

    void SyncFramebufferOnly()
    {
        bool desired = _device.Capabilities.SupportsFramebufferFetch && !_solidFrames
            && !_needsFramebufferRead
            && !_capturePresentedFrames;
        if (desired == _framebufferOnly) return;
        if (_drawable != IntPtr.Zero)
        {
            _texture?.Dispose();
            _texture = null;
            ObjC.Release(_drawable);
            _drawable = IntPtr.Zero;
        }
        _framebufferOnly = desired;
        SendBool(_layer, MetalSelectors.SetFramebufferOnly, desired ? (byte)1 : (byte)0);
    }

    GpuReadback? _capture;

    /// <summary>本帧取得、尚未呈现的可绘制纹理。</summary>
    internal MetalTexture? CurrentTexture => _texture;

    internal void SetCapture(GpuReadback readback)
    {
        _capture?.Dispose();
        _capture = readback;
    }

    /// <summary>
    /// 读回最近一次呈现的可绘制纹理（RGBA8，预乘）；需要先打开 <see cref="CapturePresentedFrames"/>，还没有捕获到帧时返回 null。
    /// 会等待那一帧在 GPU 上执行完毕。
    /// </summary>
    public Bitmap? ReadPresentedFrame()
    {
        var capture = _capture;
        if (capture is null || capture.Size.IsEmpty) return null;
        using var bgra = new Bitmap(capture.Size, PixelFormat.Bgra8888);
        unsafe
        {
            capture.CopyTo(new Span<byte>((void*)bgra.Address, bgra.RowBytes * bgra.Height), bgra.RowBytes);
        }
        var rgba = new Bitmap(capture.Size);
        bgra.CopyTo(rgba);
        return rgba;
    }

    public override void Resize(PixelSize size)
    {
        if (size != _size && _drawable != IntPtr.Zero)
        {
            // 取得后没有呈现的可绘制对象（上一帧在编码中途失败）还是旧尺寸：丢弃，下一帧按新的可绘制尺寸重新取得，
            // 否则 AcquireNextTexture 会复用它，新尺寸的内容被画进旧尺寸的纹理
            _texture?.Dispose();
            _texture = null;
            ObjC.Release(_drawable);
            _drawable = IntPtr.Zero;
        }
        _size = size;
        if (!size.IsEmpty) SendSize(_layer, MetalSelectors.SetDrawableSize, new CGSize(size.Width, size.Height));
    }

    public override GpuTexture? AcquireNextTexture()
    {
        if (_size.IsEmpty) return null;
        if (_drawable != IntPtr.Zero)
        {
            // 上一张取得后没有呈现：直接复用
            return _texture;
        }
        IntPtr drawable, texture;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        using (AutoreleasePool.Push())
        {
            drawable = Retain(Send(_layer, MetalSelectors.NextDrawable));
            LastAcquireTime = TimeSpan.FromTicks((long)((System.Diagnostics.Stopwatch.GetTimestamp() - start) * (double)TimeSpan.TicksPerSecond / System.Diagnostics.Stopwatch.Frequency));
            texture = drawable == IntPtr.Zero ? IntPtr.Zero : Retain(Send(drawable, MetalSelectors.Texture));
        }
        if (drawable == IntPtr.Zero || texture == IntPtr.Zero)
        {
            ObjC.Release(drawable);
            return null;
        }
        _drawable = drawable;
        int w = (int)SendULong(texture, MetalSelectors.Width), h = (int)SendULong(texture, MetalSelectors.Height);
        var usage = _framebufferOnly
            ? GpuTextureUsage.RenderTarget
            : (GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled);
        _texture = new MetalTexture(texture, w, h, GpuTextureFormat.Bgra8Unorm, usage, owned: true)
        {
            WritableDrawable = _solidFrames && !_framebufferOnly
                && SendULong(texture, Sel("pixelFormat")) == Mtl.PixelFormatBgra8Unorm
                && (SendULong(texture, Sel("usage")) & Mtl.TextureUsageShaderWrite) != 0,
        };
        return _texture;
    }

    /// <summary>交出当前可绘制对象（+1 引用）给命令缓冲呈现；之后需要重新取得。</summary>
    internal IntPtr TakeDrawable()
    {
        var d = _drawable;
        _drawable = IntPtr.Zero;
        _texture?.Dispose();
        _texture = null;
        return d;
    }

    protected override void Release()
    {
        _capture?.Dispose();
        _capture = null;
        _texture?.Dispose();
        _texture = null;
        ObjC.Release(_drawable);
        _drawable = IntPtr.Zero;
        ObjC.Release(_layer);
        GC.KeepAlive(_device);
    }
}
