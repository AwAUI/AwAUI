using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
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
        // 直接单次尝试创建设备（避免先 IsSupported 创建并销毁一次硬件设备再重建）。
        var device = D3D11Device.TryCreate();
        if (device is null) return null;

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

    /// <summary>
    /// 异步预热版工厂（供桌面组合根使用）：在后台线程启动 <see cref="D3D11Device"/> 创建与着色器初始化，
    /// 立即返回 <see cref="D3D11RenderBackend"/>，让窗口创建、样式表解析、字体加载与首帧布局/绘制与 D3D11 驱动初始化并行执行，
    /// 直到首次呈现或实际访问设备时才汇合；若设备不可用则透明退回软件后端。
    /// </summary>
    public static RenderBackend CreateDeferred(bool preferGpu = true)
    {
        if (!preferGpu || !OperatingSystem.IsWindows() || SoftwareForced(ReadEnvironment()))
            return new SoftwareRenderBackend();

        var initTask = Task.Run(static () =>
        {
            var device = D3D11Device.TryCreate();
            if (device is null)
                return ((D3D11Device?)null, (GpuRenderBackend?)null, (string?)"Direct3D 11 device is unavailable");
            try
            {
                var gpu = new GpuRenderBackend(device, ownsDevice: true);
                return ((D3D11Device?)device, (GpuRenderBackend?)gpu, (string?)null);
            }
            catch (GpuException e)
            {
                device.Dispose();
                return ((D3D11Device?)null, (GpuRenderBackend?)null, (string?)e.Message);
            }
        });
        return new D3D11RenderBackend(initTask);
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
    static readonly BackendCapabilities s_gpuCapabilities =
        BackendCapabilities.Gpu | BackendCapabilities.RetainedLayers | BackendCapabilities.BlurFilter |
        BackendCapabilities.BackdropFilter | BackendCapabilities.ColorGlyphs | BackendCapabilities.AdvancedBlendModes;

    D3D11Device? _device;
    GpuRenderBackend? _gpu;
    Task<(D3D11Device? Device, GpuRenderBackend? Gpu, string? Error)>? _initTask;
    DeferredD3D11GpuInteropFeature? _deferredInterop;
    readonly List<FallbackRenderTarget> _targets = new List<FallbackRenderTarget>();
    SoftwareRenderBackend? _software;
    RenderCacheOptions? _cacheOptions;
    string? _fallbackReason;
    bool _disposed;

    internal D3D11RenderBackend(D3D11Device device)
    {
        _device = device;
        _gpu = new GpuRenderBackend(device, ownsDevice: true);
        _gpu.Degraded += ReportDegradation;
        device.DeviceLost += OnDeviceLost;
    }

    internal D3D11RenderBackend(Task<(D3D11Device? Device, GpuRenderBackend? Gpu, string? Error)> initTask)
    {
        _initTask = initTask;
    }

    public override string Name => _fallbackReason is not null
        ? "Software (Direct3D 11 fallback)"
        : (_gpu is not null ? _gpu.Name : "GPU (Direct3D 11)");

    public override BackendCapabilities Capabilities => _fallbackReason is not null
        ? Software.Capabilities
        : (_gpu is not null ? _gpu.Capabilities : s_gpuCapabilities);

    /// <summary>内部的 GPU 后端（统计、图集信息）。回退后仍可访问，但不再用于渲染。</summary>
    public GpuRenderBackend Gpu
    {
        get
        {
            EnsureGpu();
            return _gpu ?? throw new InvalidOperationException("Direct3D 11 GPU backend failed to initialize and fell back to software.");
        }
    }

    /// <summary>Direct3D 11 设备。</summary>
    public D3D11Device Device
    {
        get
        {
            EnsureGpu();
            return _device ?? throw new InvalidOperationException("Direct3D 11 device failed to initialize and fell back to software.");
        }
    }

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
        if (EnsureGpu()) _device!.SimulateDeviceLoss();
    }

    internal bool TryGetInitializedGpu(out GpuRenderBackend? gpu)
    {
        gpu = _gpu;
        return gpu is not null;
    }

    internal bool EnsureGpu()
    {
        if (_fallbackReason is not null) return false;
        if (_gpu is not null) return true;
        var task = _initTask;
        if (task is null) return false;
        _initTask = null;

        (D3D11Device? Device, GpuRenderBackend? Gpu, string? Error) result;
        try
        {
            result = task.GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            result = (null, null, e.Message);
        }

        if (_disposed)
        {
            result.Gpu?.Dispose();
            if (result.Gpu is null) result.Device?.Dispose();
            return false;
        }

        if (result.Device is null || result.Gpu is null)
        {
            FallBack(result.Error ?? "Direct3D 11 initialization failed");
            _deferredInterop?.NotifyContextLost();
            return false;
        }

        _device = result.Device;
        _gpu = result.Gpu;
        if (_cacheOptions is not null) _gpu.ConfigureCacheOptions(_cacheOptions);
        _gpu.Degraded += ReportDegradation;
        _device.DeviceLost += OnDeviceLost;
        _deferredInterop?.Attach(_gpu.GetFeature<GpuInteropFeature>());
        return true;
    }

    internal bool TryCreateGpuWindowTarget(NativeSurface surface, PixelSize size, double scale, out GpuRenderTarget? gpu, out D3D11Swapchain? swapchain)
    {
        gpu = null;
        swapchain = null;
        if (_disposed || !EnsureGpu()) return false;
        D3D11Swapchain? sc = null;
        try
        {
            sc = (D3D11Swapchain)_device!.CreateSwapchain(surface);
            if (!size.IsEmpty && size != sc.Size) sc.Resize(size);
            gpu = _gpu!.CreateRenderTarget(sc, scale > 0 ? scale : surface.Scale, surface.GetFeature<ISoftwareLcdTextSurface>());
            swapchain = sc;
            return true;
        }
        catch (GpuException e)
        {
            sc?.Dispose();
            FallBack(e.Message);
            return false;
        }
        catch
        {
            sc?.Dispose();
            throw;
        }
    }

    internal SoftwareRenderBackend Software
    {
        get
        {
            if (_software is null)
            {
                _software = new SoftwareRenderBackend();
                if (_cacheOptions is not null) _software.ConfigureCacheOptions(_cacheOptions);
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

        // 异步预热模式且后台设备创建尚未完成时，不在此阻塞：留待首次 Render() 时再汇合并建交换链，
        // 使窗口创建、样式表、字体加载与首帧布局/绘制完全与 D3D11CreateDevice 并行。
        if (_gpu is null && _initTask is { IsCompleted: false })
        {
            var deferredTarget = new FallbackRenderTarget(this, surface);
            _targets.Add(deferredTarget);
            return deferredTarget;
        }

        if (!EnsureGpu()) return Software.CreateRenderTarget(surface);

        D3D11Swapchain swapchain;
        try
        {
            swapchain = (D3D11Swapchain)_device!.CreateSwapchain(surface);
        }
        catch (GpuException e)
        {
            FallBack(e.Message);
            return Software.CreateRenderTarget(surface);
        }
        GpuRenderTarget gpu;
        try
        {
            gpu = _gpu!.CreateRenderTarget(swapchain, surface.Scale, surface.GetFeature<ISoftwareLcdTextSurface>());
        }
        catch (GpuException e)
        {
            swapchain.Dispose();
            FallBack(e.Message);
            return Software.CreateRenderTarget(surface);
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
        if (!EnsureGpu()) return Software.CreateOffscreenTarget(size, scale);
        var target = new FallbackRenderTarget(this, null, (GpuRenderTarget)_gpu!.CreateOffscreenTarget(size, scale), null);
        _targets.Add(target);
        return target;
    }

    internal void Remove(FallbackRenderTarget target) => _targets.Remove(target);

    public override void InvalidateDeviceResources() => _gpu?.InvalidateDeviceResources();

    public override void TrimMemory(bool aggressive = false)
    {
        if (_disposed) return;
        if (_fallbackReason is null) _gpu?.TrimMemory(aggressive);
        _software?.TrimMemory(aggressive);
    }

    public override void ConfigureCacheOptions(RenderCacheOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (_disposed) return;
        _cacheOptions = options.Clone();
        _gpu?.ConfigureCacheOptions(_cacheOptions);
        _software?.ConfigureCacheOptions(_cacheOptions);
    }

    public override RenderCacheMetrics? GetCacheMetrics() =>
        _disposed ? null : (_fallbackReason is null ? _gpu?.GetCacheMetrics() : _software?.GetCacheMetrics());

    public override T? GetFeature<T>() where T : class
    {
        if (this is T self) return self;
        if (_disposed || _fallbackReason is not null) return null;
        if (_gpu is not null) return _gpu.GetFeature<T>();
        if (typeof(T) == typeof(GpuInteropFeature) && _initTask is not null)
        {
            _deferredInterop ??= new DeferredD3D11GpuInteropFeature(this);
            return _deferredInterop as T;
        }
        return EnsureGpu() ? _gpu!.GetFeature<T>() : null;
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(D3D11RenderBackend));
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_device is not null) _device.DeviceLost -= OnDeviceLost;
        _targets.Clear();
        _lastGpuTarget = null;
        _gpu?.Dispose();
        if (_initTask is { } pending)
        {
            _initTask = null;
            if (pending.IsCompleted)
            {
                DisposePendingResult(pending);
            }
            else
            {
                _ = pending.ContinueWith(static t => DisposePendingResult(t), TaskScheduler.Default);
            }
        }
        _deferredInterop?.NotifyContextLost();
        _software?.Dispose();
    }

    static void DisposePendingResult(Task<(D3D11Device? Device, GpuRenderBackend? Gpu, string? Error)> task)
    {
        if (!task.IsCompletedSuccessfully) return;
        var (device, gpu, _) = task.Result;
        gpu?.Dispose();
        if (gpu is null) device?.Dispose();
    }
}

/// <summary>
/// 后台 D3D11 设备预热期间返回的惰性互操作特性代理：避免 <c>UIHost</c> 构造期因查询
/// <see cref="GpuInteropFeature"/> 而提前阻塞等待 <c>D3D11CreateDevice</c>；实际访问属性或导入纹理时才汇合。
/// </summary>
internal sealed class DeferredD3D11GpuInteropFeature : GpuInteropFeature
{
    readonly D3D11RenderBackend _owner;
    GpuInteropFeature? _inner;
    bool _lost;

    public DeferredD3D11GpuInteropFeature(D3D11RenderBackend owner) => _owner = owner;

    GpuInteropFeature? Resolve()
    {
        if (_inner is not null) return _inner;
        if (_lost) return null;
        if (!_owner.EnsureGpu()) return null;
        if (_inner is null && _owner.TryGetInitializedGpu(out var gpu))
            Attach(gpu!.GetFeature<GpuInteropFeature>());
        return _inner;
    }

    internal void Attach(GpuInteropFeature? inner)
    {
        if (_inner is not null || inner is null) return;
        _inner = inner;
        if (_lost) return;
        inner.ContextLost += NotifyContextLost;
        inner.ResourcesInvalidated += NotifyResourcesInvalidated;
    }

    void NotifyResourcesInvalidated()
    {
        if (!_lost) OnResourcesInvalidated();
    }

    internal void NotifyContextLost()
    {
        if (_lost) return;
        _lost = true;
        OnContextLost();
    }

    public override string BackendApi => _inner?.BackendApi ?? "Direct3D 11";
    public override bool IsAvailable => !_lost && (Resolve()?.IsAvailable ?? false);
    public override IReadOnlyList<ExternalGpuHandleKind> SupportedHandleKinds =>
        Resolve()?.SupportedHandleKinds ?? Array.Empty<ExternalGpuHandleKind>();
    public override IReadOnlyList<ExternalGpuSyncKind> SupportedSyncKinds =>
        Resolve()?.SupportedSyncKinds ?? Array.Empty<ExternalGpuSyncKind>();
    public override ReadOnlyMemory<byte> AdapterLuid => Resolve()?.AdapterLuid ?? default;
    public override ReadOnlyMemory<byte> DeviceUuid => Resolve()?.DeviceUuid ?? default;
    public override nint NativeDeviceHandle => Resolve()?.NativeDeviceHandle ?? 0;

    public override ImportedGpuTexture ImportTexture(in ExternalGpuTextureDesc desc)
    {
        var inner = Resolve();
        if (inner is null)
            throw new GpuInteropException("GPU interop context is not available (Direct3D 11 initialization failed or disposed).");
        return inner.ImportTexture(in desc);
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
    bool _scaleFromResize;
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

    public FallbackRenderTarget(D3D11RenderBackend owner, NativeSurface surface)
    {
        _owner = owner;
        _surface = surface;
        _size = surface.Size;
        _scale = surface.Scale;
    }

    /// <summary>窗口目标的交换链（离屏目标或回退后为 null）。</summary>
    public D3D11Swapchain? Swapchain { get; private set; }

    /// <summary>最近一次渲染的序号。</summary>
    public long LastRenderedFrame { get; private set; }

    /// <summary>当前是否由 GPU 渲染。</summary>
    public bool IsGpu => _isGpu;

    public override PixelSize PixelSize => _active?.PixelSize ?? _surface?.Size ?? _size;
    public override double Scale => _active?.Scale ?? _surface?.Scale ?? _scale;

    public override bool LastFramePresented => _active?.LastFramePresented ?? true;

    void EnsureMaterialized()
    {
        if (_active is not null || !_isGpu || _surface is null) return;
        var size = _surface.Size.IsEmpty ? _size : _surface.Size;
        // 宿主经 Resize 指定过缩放（例如 UIHost.ContentScale 不为 1）时沿用它，否则取表面当前 DPI
        var scale = _scaleFromResize && _scale > 0 ? _scale : _surface.Scale > 0 ? _surface.Scale : _scale;
        if (_owner.TryCreateGpuWindowTarget(_surface, size, scale, out var gpu, out var swapchain))
        {
            _active = gpu;
            Swapchain = swapchain;
            _size = gpu!.PixelSize;
            _scale = gpu.Scale;
            return;
        }
        SwitchToSoftware();
    }

    public override void Resize(PixelSize size, double scale)
    {
        _size = size;
        _scale = scale;
        _scaleFromResize = true;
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
            EnsureMaterialized();
        }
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
        if (_owner.TryGetInitializedGpu(out var gpuBackend))
        {
            try
            {
                gpuBackend!.Device.WaitIdle();
            }
            catch (Exception)
            {
                // 设备已丢失：等待可能失败，资源照常释放
            }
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
        // 宿主可能请求了不同于表面 DPI 的缩放（UIHost.ContentScale）：软件目标沿用最近一次 Resize 的缩放
        if (_scale > 0) _active.Resize(_active.PixelSize, _scale);
    }

    public override void ReadPixels(PixelRect rect, Span<byte> destination, PixelFormat format)
    {
        if (_isGpu && !_owner.IsSoftwareFallback) EnsureMaterialized();
        _active?.ReadPixels(rect, destination, format);
    }

    public override T? GetFeature<T>() where T : class
    {
        if (_isGpu && !_owner.IsSoftwareFallback) EnsureMaterialized();
        return _active?.GetFeature<T>() ?? base.GetFeature<T>();
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner.Remove(this);
        _active?.Dispose();
        _active = null;
    }
}
