using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Gpu;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Vulkan;

/// <summary>
/// 窗口呈现用的 Vulkan 后端：延迟创建设备 + 设备丢失/异常自动软件回退（与 <c>GlesRenderBackend</c> 对称）。
/// <list type="bullet">
/// <item>首次 <see cref="CreateRenderTarget"/> 时依据原生表面创建 <see cref="VulkanDevice"/>，确保所选物理设备支持该表面呈现。</item>
/// <item>系统无 Vulkan 驱动、表面不支持或渲染过程抛出 <see cref="GpuException"/> / 设备丢失时，自动切换到软件渲染并经
/// <see cref="RenderBackend.Degraded"/> 上报诊断码与原因。</item>
/// </list>
/// </summary>
public sealed class VulkanRenderBackend : RenderBackend
{
    public const string InitializationFailedCode = "VULKAN-INIT-FAILED";
    public const string DeviceLostCode = "VULKAN-DEVICE-LOST";
    public const string RenderFailedCode = "VULKAN-RENDER-FAILED";

    readonly List<VulkanFallbackRenderTarget> _targets = new();
    GpuRenderBackend? _gpu;
    SoftwareRenderBackend? _software;
    string? _fallbackCode;
    string? _fallbackReason;
    bool _capture;
    bool _disposed;
    long _frameCounter;

    internal VulkanRenderBackend()
    {
    }

    internal VulkanRenderBackend(GpuRenderBackend gpu)
    {
        if (gpu is null) throw new ArgumentNullException(nameof(gpu));
        AttachGpu(gpu);
    }

    public override string Name =>
        _fallbackReason is null
            ? (_gpu is null ? "Vulkan (deferred)" : _gpu.Name)
            : "Software (Vulkan fallback)";

    public override BackendCapabilities Capabilities =>
        _fallbackReason is null
            ? _gpu?.Capabilities ?? (BackendCapabilities.Gpu | BackendCapabilities.AdvancedBlendModes | BackendCapabilities.RetainedLayers)
            : Software.Capabilities;

    public GpuRenderBackend? Gpu => _gpu;
    public VulkanDevice? Device => _gpu?.Device as VulkanDevice;
    /// <summary>首个窗口表面成功创建设备时触发，可用于记录实际渲染设备。</summary>
    public event Action<VulkanDevice>? DeviceCreated;

    public bool IsSoftwareFallback => _fallbackReason is not null;
    public string? FallbackCode => _fallbackCode;
    public string? FallbackReason => _fallbackReason;

    public bool CapturePresentedFrames
    {
        get => _capture;
        set
        {
            _capture = value;
            foreach (var t in _targets) t.SetCapture(value);
        }
    }

    public Bitmap? ReadPresentedFrame()
    {
        VulkanFallbackRenderTarget? latest = null;
        foreach (var t in _targets)
            if (t.Swapchain is not null && (latest is null || t.LastRenderedFrame > latest.LastRenderedFrame)) latest = t;
        return latest?.Swapchain?.ReadPresentedFrame();
    }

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

    bool EnsureGpu(NativeSurface surface)
    {
        if (_fallbackReason is not null) return false;
        if (_gpu is not null) return true;

        if (!VulkanDevice.HasSupportedSurfaceFeature(surface, out _))
        {
            FallBack(InitializationFailedCode, "The native window has no Vulkan presentation surface.");
            return false;
        }
        var gpu = VulkanRenderer.TryCreateForSurface(surface, out string? reason);
        if (gpu is null)
        {
            FallBack(InitializationFailedCode, reason ?? "Vulkan initialization failed.");
            return false;
        }
        AttachGpu(gpu);
        return true;
    }

    void AttachGpu(GpuRenderBackend gpu)
    {
        if (_cacheOptions is not null) gpu.ConfigureCacheOptions(_cacheOptions);
        gpu.Degraded += ReportDegradation;
        gpu.Device.DeviceLost += OnDeviceLost;
        _gpu = gpu;
        if (gpu.Device is VulkanDevice device) DeviceCreated?.Invoke(device);
    }

    public override RenderTarget CreateRenderTarget(NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        ThrowIfDisposed();
        if (!EnsureGpu(surface)) return Software.CreateRenderTarget(surface);

        VulkanSwapchain swapchain;
        GpuRenderTarget gpuTarget;
        try
        {
            swapchain = (VulkanSwapchain)_gpu!.Device.CreateSwapchain(surface);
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
        catch (Exception e) when (e is NotSupportedException or GpuException)
        {
            FallBack(InitializationFailedCode, e.Message);
            return Software.CreateRenderTarget(surface);
        }

        var target = new VulkanFallbackRenderTarget(this, surface, gpuTarget, swapchain);
        target.SetCapture(_capture);
        _targets.Add(target);
        return target;
    }

    public override RenderTarget CreateOffscreenTarget(PixelSize size, double scale)
    {
        ThrowIfDisposed();
        if (_fallbackReason is not null) return Software.CreateOffscreenTarget(size, scale);
        if (_gpu is null)
        {
            var gpu = VulkanRenderer.TryCreate();
            if (gpu is null)
            {
                FallBack(InitializationFailedCode, "Vulkan offscreen device initialization failed.");
                return Software.CreateOffscreenTarget(size, scale);
            }
            AttachGpu(gpu);
        }
        var target = new VulkanFallbackRenderTarget(this, null, (GpuRenderTarget)_gpu!.CreateOffscreenTarget(size, scale), null);
        _targets.Add(target);
        return target;
    }

    internal long NextFrameNumber() => ++_frameCounter;
    internal void Remove(VulkanFallbackRenderTarget target) => _targets.Remove(target);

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

    void OnDeviceLost() => FallBack(DeviceLostCode, "the Vulkan device was lost.");

    internal void FallBack(string code, string reason)
    {
        if (_fallbackReason is not null) return;
        _fallbackCode = code;
        _fallbackReason = reason;
        ReportDegradation("[" + code + "] GPU rendering disabled, falling back to the software backend: " + reason);
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(VulkanRenderBackend));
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

internal sealed class VulkanFallbackRenderTarget : RenderTarget
{
    readonly VulkanRenderBackend _owner;
    readonly NativeSurface? _surface;
    RenderTarget? _active;
    bool _isGpu = true;
    bool _needsFullRepaint;
    PixelSize _size;
    double _scale;
    bool _disposed;

    public VulkanFallbackRenderTarget(VulkanRenderBackend owner, NativeSurface? surface, GpuRenderTarget gpu, VulkanSwapchain? swapchain)
    {
        _owner = owner;
        _surface = surface;
        _active = gpu;
        Swapchain = swapchain;
        _size = gpu.PixelSize;
        _scale = gpu.Scale;
    }

    public VulkanSwapchain? Swapchain { get; private set; }
    public long LastRenderedFrame { get; private set; }
    public bool IsGpu => _isGpu;

    public override PixelSize PixelSize => _active?.PixelSize ?? _size;
    public override double Scale => _active?.Scale ?? _scale;
    public override bool LastFramePresented => _active?.LastFramePresented != false && Swapchain?.LastPresentAccepted != false;
    public override T? GetFeature<T>() where T : class => _active?.GetFeature<T>() ?? base.GetFeature<T>();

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
            _owner.FallBack(VulkanRenderBackend.RenderFailedCode, e.Message);
        }
    }

    public override void Render(DisplayList content, in RenderOptions options)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(VulkanFallbackRenderTarget));
        if (_isGpu && !_owner.IsSoftwareFallback)
        {
            try
            {
                _active!.Render(content, options);
                LastRenderedFrame = _owner.NextFrameNumber();
                return;
            }
            catch (GpuException e)
            {
                _owner.FallBack(VulkanRenderBackend.RenderFailedCode, e.Message);
            }
        }
        SwitchToSoftware();
        // 新软件缓冲区没有 GPU 的上一帧，首次呈现不能沿用局部损伤或滚动搬移。
        var softwareOptions = _needsFullRepaint
            ? new RenderOptions(options.ClearColor, visualSlots: options.VisualSlots)
            : options;
        _active!.Render(content, softwareOptions);
        _needsFullRepaint = false;
    }

    public override void ReadPixels(PixelRect rect, Span<byte> destination, PixelFormat format)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(VulkanFallbackRenderTarget));
        if (_isGpu && _owner.IsSoftwareFallback) SwitchToSoftware();
        _active!.ReadPixels(rect, destination, format);
    }

    void SwitchToSoftware()
    {
        if (!_isGpu) return;
        _isGpu = false;
        _needsFullRepaint = true;
        Swapchain = null;
        _active?.Dispose();
        _active = _surface is not null
            ? _owner.Software.CreateRenderTarget(_surface)
            : _owner.Software.CreateOffscreenTarget(_size, _scale);
        // 宿主可能请求了不同于表面 DPI 的缩放（UIHost.ContentScale）：软件目标沿用最近一次 Resize 的缩放
        if (_surface is not null && _scale > 0) _active.Resize(_active.PixelSize, _scale);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner.Remove(this);
        Swapchain = null;
        _active?.Dispose();
        _active = null;
    }
}
