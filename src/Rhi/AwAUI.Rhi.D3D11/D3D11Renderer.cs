using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.D3D11;

/// <summary>
/// 组合根的渲染后端选择（design/01 <c>UseAwRenderer(o =&gt; o.PreferGpu = true)</c> 的现阶段形态）：
/// <code>
/// using var backend = D3D11Renderer.Create(preferGpu: !args.Contains("--software"));
/// </code>
/// 有 Direct3D 11 时得到 <see cref="D3D11RenderBackend"/>（GPU，设备丢失时自动回退到软件），否则得到软件后端。
/// 环境变量 <c>AWAUI_RENDERER=software</c> 强制软件后端。
/// 在任何系统上都可以调用：非 Windows 上 <see cref="IsSupported"/> 为 false，<see cref="Create"/> 返回软件后端。
/// </summary>
public static class D3D11Renderer
{
    /// <summary>选择后端的环境变量名。值为 <c>software</c> 时 <see cref="Create"/> 总是返回软件后端。</summary>
    public const string EnvironmentVariable = "AWAUI_RENDERER";

    /// <summary>当前进程能否使用 Direct3D 11（只在 Windows 上）。</summary>
    public static bool IsSupported => D3D11Device.IsSupported;

    /// <summary>创建 GPU（Direct3D 11）后端；不支持或设备与着色器初始化失败时返回 null。</summary>
    public static D3D11RenderBackend? TryCreate()
    {
        if (!D3D11Device.IsSupported) return null;
        D3D11Device device;
        try
        {
            device = D3D11Device.Create();
        }
        catch (GpuException) { return null; }
        catch (PlatformNotSupportedException) { return null; }
        catch (DllNotFoundException) { return null; }
        catch (EntryPointNotFoundException) { return null; }

        try
        {
            return new D3D11RenderBackend(device);
        }
        catch (GpuException)
        {
            device.Dispose();
            return null;
        }
    }

    /// <summary>
    /// GPU 可用且 <paramref name="preferGpu"/> 时返回 <see cref="D3D11RenderBackend"/>，否则返回 <see cref="SoftwareRenderBackend"/>。
    /// </summary>
    public static RenderBackend Create(bool preferGpu = true)
    {
        if (preferGpu && !SoftwareForced(ReadEnvironment()) && TryCreate() is { } gpu) return gpu;
        return new SoftwareRenderBackend();
    }

    internal static bool SoftwareForced(string? value) =>
        value is not null && string.Equals(value.Trim(), "software", StringComparison.OrdinalIgnoreCase);

    static string? ReadEnvironment()
    {
        try { return Environment.GetEnvironmentVariable(EnvironmentVariable); }
        catch (System.Security.SecurityException) { return null; }
    }
}

/// <summary>
/// Direct3D 11 GPU 后端 + 软件回退：内部是一个 <see cref="GpuRenderBackend"/>（D3D11 设备）和按需创建的 <see cref="SoftwareRenderBackend"/>。
/// <list type="bullet">
/// <item>窗口表面提供 <see cref="IWin32WindowSurface"/> 时渲染到 DXGI 交换链；不提供时直接用软件后端，并上报一次降级。</item>
/// <item>设备丢失（Present 失败、命令完成查询报告设备移除）或渲染抛出 <see cref="GpuException"/> 后，整个后端永久切换到软件：
/// 已有的渲染目标在下一次 <see cref="RenderTarget.Render"/> 时为同一表面改建软件目标并重画这一帧
/// （窗口表面须同时提供 <see cref="IFramebufferSurface"/>），离屏目标改为同尺寸的位图。切换经 <see cref="RenderBackend.Degraded"/> 上报。</item>
/// </list>
/// 线程模型与 <see cref="GpuRenderBackend"/> 相同：后端与它的渲染目标只在一个线程上使用。
/// </summary>
public sealed class D3D11RenderBackend : RenderBackend
{
    readonly D3D11Device _device;
    readonly GpuRenderBackend _gpu;
    readonly List<FallbackRenderTarget> _targets = new List<FallbackRenderTarget>();
    SoftwareRenderBackend? _software;
    string? _fallbackReason;
    bool _disposed;

    internal D3D11RenderBackend(D3D11Device device)
    {
        _device = device;
        _gpu = new GpuRenderBackend(device, ownsDevice: true);
        _gpu.Degraded += ReportDegradation;
        device.DeviceLost += OnDeviceLost;
    }

    public override string Name => _fallbackReason is null ? _gpu.Name : "Software (Direct3D 11 fallback)";

    public override BackendCapabilities Capabilities => _fallbackReason is null ? _gpu.Capabilities : Software.Capabilities;

    /// <summary>内部的 GPU 后端（统计、图集信息）。回退后仍可访问，但不再用于渲染。</summary>
    public GpuRenderBackend Gpu => _gpu;

    /// <summary>Direct3D 11 设备。</summary>
    public D3D11Device Device => _device;

    /// <summary>是否已因设备丢失或 GPU 错误回退到软件渲染。</summary>
    public bool IsSoftwareFallback => _fallbackReason is not null;

    /// <summary>回退的原因；没有回退时为 null。</summary>
    public string? FallbackReason => _fallbackReason;

    /// <summary>最近一次由 GPU 渲染的帧的统计。</summary>
    public GpuFrameStats? LastFrameStats { get; private set; }

    /// <summary>模拟设备丢失（测试手段）：后端按真实的设备丢失处理，下一帧起全部渲染目标改用软件后端。</summary>
    public void SimulateDeviceLoss()
    {
        ThrowIfDisposed();
        _device.SimulateDeviceLoss();
    }

    internal SoftwareRenderBackend Software
    {
        get
        {
            if (_software is null)
            {
                _software = new SoftwareRenderBackend();
                _software.Degraded += ReportDegradation;
            }
            return _software;
        }
    }

    long _frameCounter;
    internal long NextFrameNumber() => ++_frameCounter;

    GpuRenderTarget? _lastGpuTarget;

    /// <summary>等待最近一次由 GPU 渲染的帧执行完毕，并填入 <see cref="GpuFrameStats.GpuTime"/>。</summary>
    public void WaitForGpu() => _lastGpuTarget?.WaitForGpu();

    internal void SetLastFrameStats(GpuRenderTarget target)
    {
        _lastGpuTarget = target;
        LastFrameStats = target.LastFrameStats;
    }

    void OnDeviceLost() => FallBack("the Direct3D 11 device was lost");

    /// <summary>永久切换到软件后端（幂等）。</summary>
    internal void FallBack(string reason)
    {
        if (_fallbackReason is not null) return;
        _fallbackReason = reason;
        ReportDegradation("GPU rendering disabled, falling back to the software backend: " + reason);
    }

    public override RenderTarget CreateRenderTarget(NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        ThrowIfDisposed();
        if (_fallbackReason is not null) return Software.CreateRenderTarget(surface);
        if (surface.GetFeature<IWin32WindowSurface>() is not { } window || window.Hwnd == IntPtr.Zero)
        {
            ReportDegradation("The surface does not provide an HWND; rendering it with the software backend.");
            return Software.CreateRenderTarget(surface);
        }

        var swapchain = (D3D11Swapchain)_device.CreateSwapchain(surface);
        GpuRenderTarget gpu;
        try
        {
            gpu = _gpu.CreateRenderTarget(swapchain, surface.Scale);
        }
        catch
        {
            swapchain.Dispose();
            throw;
        }
        var target = new FallbackRenderTarget(this, surface, gpu, swapchain);
        _targets.Add(target);
        return target;
    }

    public override RenderTarget CreateOffscreenTarget(PixelSize size, double scale)
    {
        ThrowIfDisposed();
        if (_fallbackReason is not null) return Software.CreateOffscreenTarget(size, scale);
        var target = new FallbackRenderTarget(this, null, (GpuRenderTarget)_gpu.CreateOffscreenTarget(size, scale), null);
        _targets.Add(target);
        return target;
    }

    internal void Remove(FallbackRenderTarget target) => _targets.Remove(target);

    public override void InvalidateDeviceResources() => _gpu.InvalidateDeviceResources();

    public override T? GetFeature<T>() where T : class =>
        this as T ?? (!_disposed && _fallbackReason is null ? _gpu.GetFeature<T>() : null);

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(D3D11RenderBackend));
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _device.DeviceLost -= OnDeviceLost;
        _targets.Clear();
        _lastGpuTarget = null;
        _gpu.Dispose();
        _software?.Dispose();
    }
}

/// <summary>
/// <see cref="D3D11RenderBackend"/> 的渲染目标：平时转发给 GPU 目标；后端回退后为同一表面（或同尺寸的离屏位图）改建软件目标。
/// </summary>
internal sealed class FallbackRenderTarget : RenderTarget
{
    readonly D3D11RenderBackend _owner;
    readonly NativeSurface? _surface;
    RenderTarget? _active;
    bool _isGpu = true;
    PixelSize _size;
    double _scale;
    bool _disposed;

    public FallbackRenderTarget(D3D11RenderBackend owner, NativeSurface? surface, GpuRenderTarget gpu, D3D11Swapchain? swapchain)
    {
        _owner = owner;
        _surface = surface;
        _active = gpu;
        Swapchain = swapchain;
        _size = gpu.PixelSize;
        _scale = gpu.Scale;
    }

    /// <summary>窗口目标的交换链（离屏目标或回退后为 null）。</summary>
    public D3D11Swapchain? Swapchain { get; private set; }

    /// <summary>最近一次渲染的序号。</summary>
    public long LastRenderedFrame { get; private set; }

    /// <summary>当前是否由 GPU 渲染。</summary>
    public bool IsGpu => _isGpu;

    public override PixelSize PixelSize => _active?.PixelSize ?? _size;
    public override double Scale => _active?.Scale ?? _scale;

    public override bool LastFramePresented => _active?.LastFramePresented ?? true;

    public override void Resize(PixelSize size, double scale)
    {
        _size = size;
        _scale = scale;
        if (_active is null) return;
        try
        {
            _active.Resize(size, scale);
        }
        catch (GpuException e) when (_isGpu)
        {
            _owner.FallBack(e.Message);
        }
    }

    public override void Render(DisplayList content, in RenderOptions options)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(FallbackRenderTarget));
        if (_isGpu && !_owner.IsSoftwareFallback)
        {
            try
            {
                _active!.Render(content, options);
                _owner.SetLastFrameStats((GpuRenderTarget)_active);
                LastRenderedFrame = _owner.NextFrameNumber();
            }
            catch (Exception e) when (e is GpuException || _owner.IsSoftwareFallback)
            {
                _owner.FallBack(e.Message);
            }
            if (!_owner.IsSoftwareFallback) return;
            // 设备在这一帧里丢失：本帧改用软件重画，避免丢帧
        }
        bool switched = _isGpu;
        if (switched) SwitchToSoftware();
        if (_active is null) return;
        if (switched) _active.Render(content, new RenderOptions(options.ClearColor));
        else _active.Render(content, options);
    }

    void SwitchToSoftware()
    {
        _isGpu = false;
        var gpu = _active;
        _active = null;
        Swapchain = null;
        try
        {
            _owner.Gpu.Device.WaitIdle();
        }
        catch (Exception)
        {
            // 设备已丢失：等待可能失败，资源照常释放
        }
        gpu?.Dispose();
        if (_surface is null)
        {
            _active = _owner.Software.CreateOffscreenTarget(_size.IsEmpty ? new PixelSize(1, 1) : _size, _scale);
            return;
        }
        if (_surface.GetFeature<IFramebufferSurface>() is null)
        {
            // 表面只能用 GPU 呈现：之后的帧只能丢弃
            return;
        }
        _active = _owner.Software.CreateRenderTarget(_surface);
    }

    public override void ReadPixels(PixelRect rect, Span<byte> destination, PixelFormat format) =>
        _active?.ReadPixels(rect, destination, format);

    public override T? GetFeature<T>() where T : class => _active?.GetFeature<T>() ?? base.GetFeature<T>();

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner.Remove(this);
        _active?.Dispose();
        _active = null;
    }
}
