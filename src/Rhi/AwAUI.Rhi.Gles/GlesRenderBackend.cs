using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Gles;

/// <summary>
/// 窗口呈现用的 GLES 后端：延迟创建设备 + 软件回退。
/// <list type="bullet">
/// <item>EGL 设备不能在拿到窗口表面之前创建：X11 的 <c>Display*</c> / Wayland 的 <c>wl_display*</c> 决定 EGLDisplay，
/// 上下文与交换链必须共享同一个 EGLDisplay 与 EGL config。因此本后端在第一次 <see cref="CreateRenderTarget"/> 时
/// 才用该表面调用 <see cref="GlesDevice.CreateForSurface"/>（组合根的 <c>UseGpuRenderer()</c> 用的就是这个入口）。</item>
/// <item>EGL / OpenGL ES 初始化失败（没有驱动、远程会话、表面不提供原生窗口）时，整个后端退回软件渲染，
/// 并通过 <see cref="RenderBackend.Degraded"/> 上报诊断与 <see cref="FallbackCode"/>；因此创建后端本身不会失败。</item>
/// <item>窗口视觉与设备的 EGL config 不匹配（例如透明窗口的 ARGB visual 与普通窗口需要不同 config）时，只有这个窗口
/// 回退软件：后端仍为其他窗口使用 GPU，诊断码是 <see cref="VisualMismatchCode"/>，经 <see cref="WindowFallback"/>
/// 与 <see cref="LastWindowFallbackCode"/> 上报，而不是把整个应用永久降级。</item>
/// <item>渲染抛出 <see cref="GpuException"/> 而上下文仍然有效时，先用 GPU 重画这一帧并上报诊断；短时间内反复失败
/// （见 <see cref="GlesFailureBudget"/>）才永久切换到软件。设备丢失则立即切换。切换后已有渲染目标改建为软件目标
/// 并重画这一帧（窗口表面须提供 <see cref="IFramebufferSurface"/>）。</item>
/// </list>
/// 线程模型与 <see cref="GpuRenderBackend"/> 相同：后端与它的渲染目标只在一个线程（渲染线程）上使用。
/// </summary>
public sealed class GlesRenderBackend : RenderBackend
{
    /// <summary>EGL / OpenGL ES 初始化失败时 <see cref="FallbackCode"/> 的取值。</summary>
    public const string InitializationFailedCode = "GLES-INIT-FAILED";

    /// <summary>设备丢失时 <see cref="FallbackCode"/> 的取值。</summary>
    public const string DeviceLostCode = "GLES-DEVICE-LOST";

    /// <summary>窗口视觉与设备的 EGL config 不匹配时 <see cref="LastWindowFallbackCode"/> 的取值（只回退该窗口）。</summary>
    public const string VisualMismatchCode = "GLES-VISUAL-MISMATCH";

    /// <summary>渲染反复抛出 <see cref="GpuException"/> 而放弃 GPU 时 <see cref="FallbackCode"/> 的取值。</summary>
    public const string RenderFailedCode = "GLES-RENDER-FAILED";

    readonly List<GlesFallbackRenderTarget> _targets = new();
    readonly GlesFailureBudget _failures = new();
    GpuRenderBackend? _gpu;
    SoftwareRenderBackend? _software;
    string? _fallbackCode;
    string? _fallbackReason;
    bool _capture;
    bool _disposed;

    internal GlesRenderBackend()
    {
    }

    /// <summary>
    /// 测试用：用一个已经创建好的 GPU 后端（设备）构造，跳过延迟创建。生产路径始终用无参构造，
    /// 在第一次 <see cref="CreateRenderTarget"/> 时才用窗口表面创建设备。
    /// </summary>
    internal GlesRenderBackend(GpuRenderBackend gpu)
    {
        if (gpu is null) throw new ArgumentNullException(nameof(gpu));
        AttachGpu(gpu);
    }

    public override string Name =>
        _fallbackReason is null
            ? (_gpu is null ? "OpenGL ES (deferred)" : _gpu.Name)
            : "Software (GLES fallback)";

    /// <summary>回退前是 GPU 后端的能力；回退后是软件后端的能力（UI 宿主据此启用局部光栅化）。</summary>
    public override BackendCapabilities Capabilities =>
        _fallbackReason is null
            ? _gpu?.Capabilities ?? (BackendCapabilities.Gpu | BackendCapabilities.AdvancedBlendModes | BackendCapabilities.RetainedLayers)
            : Software.Capabilities;

    /// <summary>内部的 GPU 后端；设备还没有创建（或创建失败）时为 null。</summary>
    public GpuRenderBackend? Gpu => _gpu;

    /// <summary>内部的 GLES 设备；设备还没有创建（或创建失败）时为 null。</summary>
    public GlesDevice? Device => _gpu?.Device as GlesDevice;

    /// <summary>是否已退回软件渲染（EGL 初始化失败、设备丢失或渲染失败）。</summary>
    public bool IsSoftwareFallback => _fallbackReason is not null;

    /// <summary>回退的诊断码（<see cref="InitializationFailedCode"/> 等）；没有回退时为 null。</summary>
    public string? FallbackCode => _fallbackCode;

    /// <summary>回退的原因；没有回退时为 null。</summary>
    public string? FallbackReason => _fallbackReason;

    /// <summary>
    /// 最近一次因窗口视觉与设备的 EGL config 不匹配而只让该窗口回退软件时记录诊断码
    /// （<see cref="VisualMismatchCode"/>）；没有发生过时为 null。后端本身仍在 GPU 上。
    /// </summary>
    public string? LastWindowFallbackCode { get; private set; }

    /// <summary>最近一次窗口级回退的原因；没有发生过时为 null。</summary>
    public string? LastWindowFallbackReason { get; private set; }

    /// <summary>
    /// 某个窗口因视觉 / EGL config 不匹配而单独回退软件时触发（参数是 <see cref="VisualMismatchCode"/>）。
    /// 这与 <see cref="RenderBackend.Degraded"/> 不同：其他窗口仍由 GPU 渲染，后端没有降级。
    /// </summary>
    public event Action<string>? WindowFallback;

    /// <summary>
    /// The deferred EGL / OpenGL ES device was created for the first window surface (diagnostics: <see cref="GlesDevice.Name"/>
    /// is <c>GL_RENDERER</c>). Raised once, on the render thread; failures are reported through <see cref="RenderBackend.Degraded"/>.
    /// </summary>
    public event Action<GlesDevice>? DeviceCreated;

    /// <summary>
    /// 诊断：窗口交换链每次呈现前复制一份实际送到窗口的像素，供 <see cref="ReadPresentedFrame"/> 读回（每帧多一次整帧回读）。
    /// 对已有与以后创建的窗口目标都生效。
    /// </summary>
    public bool CapturePresentedFrames
    {
        get => _capture;
        set
        {
            _capture = value;
            foreach (var target in _targets) target.SetCapture(value);
        }
    }

    /// <summary>
    /// 读回最近一次呈现到窗口的帧（RGBA8，预乘，行序与逻辑像素从上到下一致）；需要先打开
    /// <see cref="CapturePresentedFrames"/>。多个窗口时取最近渲染的那个；还没有捕获到帧或已回退到软件时返回 null。
    /// </summary>
    public Bitmap? ReadPresentedFrame()
    {
        GlesFallbackRenderTarget? latest = null;
        foreach (var target in _targets)
            if (target.Swapchain is not null && (latest is null || target.LastRenderedFrame > latest.LastRenderedFrame)) latest = target;
        return latest?.Swapchain?.ReadPresentedFrame();
    }

    /// <summary>
    /// 诊断：读取最近一次由 GPU 交换链呈现的窗口帧信息（交换链尺寸、缓存 EGL 尺寸、有效呈现区域与实际 blit 矩形）；
    /// 尚未呈现或已回退到软件时返回 null。
    /// </summary>
    public GlesPresentationInfo? LastPresentation
    {
        get
        {
            GlesFallbackRenderTarget? latest = null;
            foreach (var target in _targets)
                if (target.Swapchain is not null && (latest is null || target.LastRenderedFrame > latest.LastRenderedFrame)) latest = target;
            return latest?.Swapchain?.LastPresentation;
        }
    }

    /// <summary>模拟设备丢失（测试与诊断用）：后端按真实设备丢失处理，下一帧起改用软件渲染。</summary>
    public void SimulateDeviceLoss()
    {
        ThrowIfDisposed();
        Device?.SimulateDeviceLoss();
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

    /// <summary>
    /// 第一次拿到窗口表面时创建 EGL 设备。失败时永久回退到软件并上报诊断，返回 false。
    /// </summary>
    bool EnsureGpu(NativeSurface surface)
    {
        if (_fallbackReason is not null) return false;
        if (_gpu is not null) return true;

        var gpu = GlesRenderer.TryCreateForSurface(surface, out string? reason);
        if (gpu is null)
        {
            FallBack(InitializationFailedCode, reason ?? "EGL / OpenGL ES initialization failed.");
            return false;
        }
        AttachGpu(gpu);
        if (gpu.Device is GlesDevice device) DeviceCreated?.Invoke(device);
        return true;
    }

    void AttachGpu(GpuRenderBackend gpu)
    {
        if (_cacheOptions is not null) gpu.ConfigureCacheOptions(_cacheOptions);
        gpu.Degraded += ReportDegradation;
        gpu.Device.DeviceLost += OnDeviceLost;
        _gpu = gpu;
    }

    public override RenderTarget CreateRenderTarget(NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        ThrowIfDisposed();
        if (!EnsureGpu(surface)) return Software.CreateRenderTarget(surface);

        GlesSwapchain swapchain;
        GpuRenderTarget gpuTarget;
        try
        {
            swapchain = (GlesSwapchain)_gpu!.Device.CreateSwapchain(surface);
            try
            {
                gpuTarget = _gpu.CreateRenderTarget(swapchain, surface.Scale, surface.GetFeature<ISoftwareLcdTextSurface>());
            }
            catch
            {
                swapchain.Dispose();
                throw;
            }
        }
        catch (GlesVisualMismatchException e)
        {
            // 该窗口的视觉需要另一个 EGL config：只为这个窗口回退软件，后端继续为其他窗口使用 GPU。
            ReportWindowFallback(VisualMismatchCode, e.Message);
            return Software.CreateRenderTarget(surface);
        }
        catch (Exception e) when (GlesTargetFailure.IsInitializationFailure(e))
        {
            FallBack(InitializationFailedCode, e.Message);
            return Software.CreateRenderTarget(surface);
        }

        var target = new GlesFallbackRenderTarget(this, surface, gpuTarget, swapchain);
        target.SetCapture(_capture);
        _targets.Add(target);
        return target;
    }

    public override RenderTarget CreateOffscreenTarget(PixelSize size, double scale)
    {
        ThrowIfDisposed();
        // 离屏目标没有窗口表面可用：设备尚未创建时不要用默认显示抢先创建设备
        // （默认 EGLDisplay 与之后的 X11 / Wayland 窗口不同，会导致窗口交换链无法共享上下文）。
        if (_fallbackReason is not null || _gpu is null) return Software.CreateOffscreenTarget(size, scale);
        var target = new GlesFallbackRenderTarget(this, null, (GpuRenderTarget)_gpu.CreateOffscreenTarget(size, scale), null);
        _targets.Add(target);
        return target;
    }

    long _frameCounter;
    internal long NextFrameNumber() => ++_frameCounter;

    internal void Remove(GlesFallbackRenderTarget target) => _targets.Remove(target);

    public override void InvalidateDeviceResources() => _gpu?.InvalidateDeviceResources();

    RenderCacheOptions? _cacheOptions;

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

    public override T? GetFeature<T>() where T : class =>
        this as T ?? (!_disposed && _fallbackReason is null ? _gpu?.GetFeature<T>() : null);

    /// <summary>
    /// 记录一次窗口级回退并上报独立诊断（不影响后端整体的 GPU 状态）。
    /// 既有诊断订阅者从 <see cref="RenderBackend.Degraded"/> 看到带 <see cref="VisualMismatchCode"/> 的说明，
    /// 需要结构化处理的调用方订阅 <see cref="WindowFallback"/>。
    /// </summary>
    void ReportWindowFallback(string code, string reason)
    {
        LastWindowFallbackCode = code;
        LastWindowFallbackReason = reason;
        ReportDegradation("[" + code + "] this window falls back to the software backend (other windows keep using the GPU): " + reason);
        WindowFallback?.Invoke(code);
    }

    void OnDeviceLost() => FallBack(DeviceLostCode, "the OpenGL ES device was lost.");

    /// <summary>一帧由 GPU 正常画完。</summary>
    internal void OnFrameSucceeded() => _failures.RecordSuccess();

    /// <summary>
    /// 渲染抛出 <see cref="GpuException"/>：返回 true 表示上下文仍然有效且额度未用尽，调用方应当用 GPU 重画这一帧；
    /// 否则已经切换到软件后端。
    /// </summary>
    internal bool OnRenderFailed(string reason)
    {
        if (IsSoftwareFallback) return false;
        if (_failures.RecordFailure())
        {
            FallBack(RenderFailedCode, reason);
            return false;
        }
        ReportDegradation($"[{RenderFailedCode}] frame failed, redrawing it on the GPU ({_failures.Failures}/{GlesFailureBudget.MaxFailures}): {reason}");
        return true;
    }

    /// <summary>永久切换到软件后端（幂等），诊断经 <see cref="RenderBackend.Degraded"/> 上报。</summary>
    internal void FallBack(string code, string reason)
    {
        if (_fallbackReason is not null) return;
        _fallbackCode = code;
        _fallbackReason = reason;
        ReportDegradation("[" + code + "] GPU rendering disabled, falling back to the software backend: " + reason);
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GlesRenderBackend));
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_gpu is not null)
        {
            _gpu.Device.DeviceLost -= OnDeviceLost;
            _gpu.Degraded -= ReportDegradation;
        }
        _targets.Clear();
        _gpu?.Dispose();
        _gpu = null;
        _software?.Dispose();
        _software = null;
    }
}

/// <summary>
/// <see cref="GlesRenderBackend"/> 的渲染目标：平时转发给 GPU 目标；后端回退后为同一表面
/// （或同尺寸的离屏位图）改建软件目标。
/// </summary>
internal sealed class GlesFallbackRenderTarget : RenderTarget
{
    readonly GlesRenderBackend _owner;
    readonly NativeSurface? _surface;
    RenderTarget? _active;
    bool _isGpu = true;
    PixelSize _size;
    double _scale;
    bool _disposed;

    public GlesFallbackRenderTarget(GlesRenderBackend owner, NativeSurface? surface, GpuRenderTarget gpu, GlesSwapchain? swapchain)
    {
        _owner = owner;
        _surface = surface;
        _active = gpu;
        Swapchain = swapchain;
        _size = gpu.PixelSize;
        _scale = gpu.Scale;
    }

    /// <summary>窗口目标的交换链（离屏目标或回退后为 null）。</summary>
    public GlesSwapchain? Swapchain { get; private set; }

    /// <summary>最近一次渲染的序号（选出最近渲染的窗口）。</summary>
    public long LastRenderedFrame { get; private set; }

    /// <summary>当前是否由 GPU 渲染。</summary>
    public bool IsGpu => _isGpu;

    public override PixelSize PixelSize => _active?.PixelSize ?? _size;
    public override double Scale => _active?.Scale ?? _scale;
    public override bool LastFramePresented => _active?.LastFramePresented ?? true;

    public void SetCapture(bool capture)
    {
        if (_isGpu && Swapchain is not null) Swapchain.CapturePresentedFrames = capture;
    }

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
            _owner.FallBack(GlesRenderBackend.RenderFailedCode, e.Message);
        }
    }

    public override void Render(DisplayList content, in RenderOptions options)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GlesFallbackRenderTarget));
        while (_isGpu && !_owner.IsSoftwareFallback)
        {
            try
            {
                _active!.Render(content, options);
                LastRenderedFrame = _owner.NextFrameNumber();
                _owner.OnFrameSucceeded();
            }
            catch (Exception e) when (e is GpuException || _owner.IsSoftwareFallback)
            {
                if (_owner.OnRenderFailed(e.Message))
                {
                    // 切到后台时系统会销毁窗口表面，正在提交的帧因此失败；原表面不会恢复，重建后再画
                    if (_owner.Device?.TakeWindowSurfaceFailure() == true) Swapchain?.ReleaseWindowSurface();
                    continue;
                }
            }
            if (!_owner.IsSoftwareFallback) return;
            // 设备在这一帧里丢失，或反复失败：本帧改用软件重画，避免丢帧
        }
        bool switched = _isGpu;
        if (switched) SwitchToSoftware();
        if (_active is null) return;
        // 软件目标保留上一帧像素才能局部重画；刚切换时没有上一帧，忽略受损区域整帧重画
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
            _owner.Gpu?.Device.WaitIdle();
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
        // 宿主可能请求了不同于表面 DPI 的缩放（UIHost.ContentScale）：软件目标沿用最近一次 Resize 的缩放
        if (_scale > 0) _active.Resize(_active.PixelSize, _scale);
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
