using System;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.D3D11.Interop;

namespace AwAUI.Rhi.D3D11;

/// <summary>
/// 基于 HWND 的 DXGI 翻转模型交换链（IDXGIFactory2.CreateSwapChainForHwnd）。
/// 后备缓冲格式为 BGRA8；每帧 <see cref="AcquireNextTexture"/> 取得当前后备缓冲、渲染、<see cref="GpuCommandList.Present"/>
/// 之后由命令列表提交时调用 <see cref="PresentFrame"/>。优先 DXGI_SWAP_EFFECT_FLIP_DISCARD，
/// 系统不支持时依次回退 FLIP_SEQUENTIAL、DISCARD。
/// </summary>
public sealed class D3D11Swapchain : GpuSwapchain
{
    public const string BufferCountEnvironmentVariable = "AWAUI_D3D11_BUFFER_COUNT";
    public const string VSyncEnvironmentVariable = "AWAUI_D3D11_VSYNC";

    readonly D3D11Device _device;
    readonly IWin32WindowSurface? _surface;
    readonly IntPtr _hwnd;
    readonly bool _syncToVBlank;
    IntPtr _swapChain;
    IntPtr _dcompDevice;
    IntPtr _dcompTarget;
    IntPtr _dcompVisual;
    int _swapEffect;
    bool _usingComposition;
    bool _usingPremultipliedAlpha;
    bool _attachedToHostComposition;
    bool _compositionUnavailable;
    PixelSize _size;
    D3D11Texture? _texture;
    long _backBufferGeneration;
    long _appliedResetGeneration;
    bool _firstPresent = true;
    bool _disposed;

    internal D3D11Swapchain(D3D11Device device, IWin32WindowSurface surface, PixelSize size)
    {
        _device = device;
        _surface = surface;
        _hwnd = surface.Hwnd;
        _size = size;
        _syncToVBlank = ReadVSyncEnabled();
        _appliedResetGeneration = surface.PresentationResetGeneration;
        CreateSwapchain(size);
        _device.RegisterSwapchain();
        _surface.SetGpuPresented(true);
    }

    static uint ReadFlipBufferCount()
    {
        try
        {
            var v = Environment.GetEnvironmentVariable(BufferCountEnvironmentVariable);
            if (v is not null && uint.TryParse(v.Trim(), out uint n) && (n == 2u || n == 3u))
                return n;
        }
        catch (System.Security.SecurityException) { }
        // 与 D3D11Device.MaxFramesInFlight = 3 对齐，确保非阻塞 Present(0, 0) 与 DWM / 虚拟显示器合成不发生缓冲争用
        return 3u;
    }

    static bool ReadVSyncEnabled()
    {
        try
        {
            var v = Environment.GetEnvironmentVariable(VSyncEnvironmentVariable);
            return v is not null && (v.Trim() == "1" || string.Equals(v.Trim(), "true", StringComparison.OrdinalIgnoreCase));
        }
        catch (System.Security.SecurityException) { return false; }
    }

    /// <summary>IDXGISwapChain1* 指针（诊断与需要直接访问 DXGI 的代码）。</summary>
    public IntPtr Handle => _swapChain;

    /// <summary>当前是否采用 DirectComposition 透明预乘 Alpha 合成交换链（Mica / Acrylic / 透明窗口路径）。</summary>
    public bool IsCompositionSwapChain => _usingComposition;

    public override PixelSize Size => _size;
    public override GpuTextureFormat Format => GpuTextureFormat.Bgra8Unorm;
    public override bool SupportsCopy => true;

    /// <summary>计算交换链期望的 DXGI AlphaMode（透明/材质合成走 PREMULTIPLIED，不透明合成与 HWND 翻转走 IGNORE）。</summary>
    internal static int ResolveAlphaMode(bool useComposition) =>
        ResolveAlphaMode(useComposition, premultiplied: useComposition);

    internal static int ResolveAlphaMode(bool useComposition, bool premultiplied) =>
        useComposition && premultiplied
            ? D3D11Constants.DxgiAlphaModePremultiplied
            : D3D11Constants.DxgiAlphaModeIgnore;

    internal static bool IsFlipSwapEffect(int swapEffect) =>
        swapEffect == D3D11Constants.DxgiSwapEffectFlipDiscard
        || swapEffect == D3D11Constants.DxgiSwapEffectFlipSequential;

    /// <summary>
    /// 计算交换链期望的 DXGI Scaling：
    /// DirectComposition 合成交换链与传统 BitBlt（DISCARD）只支持 <c>DXGI_SCALING_STRETCH</c>；
    /// HWND 翻转模型（FLIP_DISCARD / FLIP_SEQUENTIAL）优先使用 <c>DXGI_SCALING_NONE</c>，
    /// 防止窗口拖拽缩放时 DWM 将旧后备缓冲等比拉伸，创建失败时再回退 <c>DXGI_SCALING_STRETCH</c>。
    /// </summary>
    internal static int ResolveScaling(bool useComposition, int swapEffect, bool preferNoScaling = true)
    {
        if (useComposition || !preferNoScaling)
            return D3D11Constants.DxgiScalingStretch;
        return IsFlipSwapEffect(swapEffect)
            ? D3D11Constants.DxgiScalingNone
            : D3D11Constants.DxgiScalingStretch;
    }

    internal static int ResolveHwndScaling(int swapEffect, bool preferNoScaling = true) =>
        ResolveScaling(useComposition: false, swapEffect, preferNoScaling);

    static readonly (int SwapEffect, int Scaling)[] s_hwndSwapchainCandidates =
    [
        (D3D11Constants.DxgiSwapEffectFlipDiscard, ResolveHwndScaling(D3D11Constants.DxgiSwapEffectFlipDiscard, preferNoScaling: true)),
        (D3D11Constants.DxgiSwapEffectFlipDiscard, ResolveHwndScaling(D3D11Constants.DxgiSwapEffectFlipDiscard, preferNoScaling: false)),
        (D3D11Constants.DxgiSwapEffectFlipSequential, ResolveHwndScaling(D3D11Constants.DxgiSwapEffectFlipSequential, preferNoScaling: true)),
        (D3D11Constants.DxgiSwapEffectFlipSequential, ResolveHwndScaling(D3D11Constants.DxgiSwapEffectFlipSequential, preferNoScaling: false)),
        (D3D11Constants.DxgiSwapEffectDiscard, ResolveHwndScaling(D3D11Constants.DxgiSwapEffectDiscard, preferNoScaling: true)),
    ];

    /// <summary>返回 HWND 交换链创建的回退候选序列：优先保持翻转模型（NONE → STRETCH），再降级交换效果。</summary>
    internal static ReadOnlySpan<(int SwapEffect, int Scaling)> GetHwndSwapchainCandidates() => s_hwndSwapchainCandidates;

    internal static DxgiSwapChainDesc1 BuildSwapChainDesc(
        uint width,
        uint height,
        uint flipBuffers,
        int swapEffect,
        int scaling,
        bool useComposition) =>
        BuildSwapChainDesc(width, height, flipBuffers, swapEffect, scaling, useComposition, premultiplied: useComposition);

    internal static DxgiSwapChainDesc1 BuildSwapChainDesc(
        uint width,
        uint height,
        uint flipBuffers,
        int swapEffect,
        int scaling,
        bool useComposition,
        bool premultiplied) => new()
    {
        Width = width,
        Height = height,
        Format = D3D11Constants.DxgiFormatB8G8R8A8Unorm,
        Stereo = 0,
        SampleDesc = new DxgiSampleDesc { Count = 1, Quality = 0 },
        BufferUsage = D3D11Constants.DxgiUsageRenderTargetOutput,
        // 翻转模型默认三缓冲（与 MaxFramesInFlight 对齐；可通过 AWAUI_D3D11_BUFFER_COUNT 覆盖）
        BufferCount = swapEffect == D3D11Constants.DxgiSwapEffectDiscard ? 1u : flipBuffers,
        Scaling = scaling,
        SwapEffect = swapEffect,
        AlphaMode = ResolveAlphaMode(useComposition, premultiplied),
        Flags = 0,
    };

    internal delegate int TryCreateSwapChainCallback(in DxgiSwapChainDesc1 desc, out IntPtr swapChain);

    internal static int TryCreateHwndSwapchain(
        uint width,
        uint height,
        uint flipBuffers,
        TryCreateSwapChainCallback createCallback,
        out IntPtr swapChain,
        out int chosenEffect,
        out int chosenScaling)
    {
        var candidates = GetHwndSwapchainCandidates();
        int last = D3D11Constants.DxgiErrorInvalidCall;
        for (int i = 0; i < candidates.Length; i++)
        {
            var (effect, scaling) = candidates[i];
            var desc = BuildSwapChainDesc(width, height, flipBuffers, effect, scaling, useComposition: false);
            int hr = createCallback(in desc, out IntPtr created);
            if (hr >= 0 && created != IntPtr.Zero)
            {
                swapChain = created;
                chosenEffect = effect;
                chosenScaling = scaling;
                return hr;
            }
            last = hr;
        }
        swapChain = IntPtr.Zero;
        chosenEffect = 0;
        chosenScaling = D3D11Constants.DxgiScalingStretch;
        return last;
    }

    unsafe void CreateSwapchain(PixelSize size)
    {
        uint width = (uint)(size.IsEmpty ? 1 : size.Width);
        uint height = (uint)(size.IsEmpty ? 1 : size.Height);
        uint flipBuffers = ReadFlipBufferCount();

        if (_surface?.RequiresCompositionSwapChain == true && !_compositionUnavailable)
        {
            bool premultiplied = _surface.RequiresPremultipliedSwapChainAlpha;
            if (TryCreateCompositionSwapchain(width, height, flipBuffers, premultiplied))
                return;
            _compositionUnavailable = true;
        }

        int hr = TryCreateHwndSwapchain(
            width,
            height,
            flipBuffers,
            (in DxgiSwapChainDesc1 desc, out IntPtr created) =>
            {
                var local = desc;
                return Com.CreateSwapChainForHwnd(_device.Factory, _device.Handle, _hwnd, &local, IntPtr.Zero, IntPtr.Zero, out created);
            },
            out _swapChain,
            out _swapEffect,
            out _);
        if (hr >= 0 && _swapChain != IntPtr.Zero)
        {
            _usingComposition = false;
            _usingPremultipliedAlpha = false;
            _attachedToHostComposition = false;
            return;
        }
        _swapChain = IntPtr.Zero;
        ThrowPresentError(hr, "create the D3D11 swapchain");
    }

    unsafe bool TryCreateCompositionSwapchain(uint width, uint height, uint flipBuffers, bool premultiplied)
    {
        IntPtr dxgiDevice = IntPtr.Zero;
        IntPtr dcompDevice = IntPtr.Zero;
        IntPtr dcompTarget = IntPtr.Zero;
        IntPtr dcompVisual = IntPtr.Zero;
        IntPtr swapChain = IntPtr.Zero;
        try
        {
            ReadOnlySpan<int> effects =
            [
                D3D11Constants.DxgiSwapEffectFlipDiscard,
                D3D11Constants.DxgiSwapEffectFlipSequential,
            ];
            int chosenEffect = 0;
            for (int i = 0; i < effects.Length; i++)
            {
                var desc = BuildSwapChainDesc(
                    width,
                    height,
                    flipBuffers,
                    effects[i],
                    ResolveScaling(useComposition: true, effects[i]),
                    useComposition: true,
                    premultiplied: premultiplied);
                if (Com.CreateSwapChainForComposition(_device.Factory, _device.Handle, &desc, IntPtr.Zero, out swapChain) >= 0 && swapChain != IntPtr.Zero)
                {
                    chosenEffect = effects[i];
                    break;
                }
                swapChain = IntPtr.Zero;
            }
            if (swapChain == IntPtr.Zero) return false;

            // 优先挂接到窗口级 Win32CompositionHost（design/60 D101），避免与合成型原生视图（如 WebView2）争抢 CreateTargetForHwnd。
            if (_surface?.TryAttachCompositionSwapChain(swapChain) == true)
            {
                _swapChain = swapChain;
                _swapEffect = chosenEffect;
                _usingComposition = true;
                _usingPremultipliedAlpha = premultiplied;
                _attachedToHostComposition = true;
                swapChain = IntPtr.Zero;
                return true;
            }

            Guid dxgiIid = D3D11Iids.IdxgiDevice;
            if (Com.QueryInterface(_device.Handle, ref dxgiIid, out dxgiDevice) < 0 || dxgiDevice == IntPtr.Zero)
                return false;

            Guid dcompIid = D3D11Iids.IdCompositionDevice;
            if (DCompNative.DCompositionCreateDevice(dxgiDevice, ref dcompIid, out dcompDevice) < 0 || dcompDevice == IntPtr.Zero)
                return false;

            if (Com.DCompCreateTargetForHwnd(dcompDevice, _hwnd, topmost: 0, out dcompTarget) < 0 || dcompTarget == IntPtr.Zero)
                return false;
            if (Com.DCompCreateVisual(dcompDevice, out dcompVisual) < 0 || dcompVisual == IntPtr.Zero)
                return false;
            if (Com.DCompVisualSetContent(dcompVisual, swapChain) < 0)
                return false;
            if (Com.DCompTargetSetRoot(dcompTarget, dcompVisual) < 0)
                return false;
            if (Com.DCompCommit(dcompDevice) < 0)
                return false;

            _dcompDevice = dcompDevice;
            _dcompTarget = dcompTarget;
            _dcompVisual = dcompVisual;
            _swapChain = swapChain;
            _swapEffect = chosenEffect;
            _usingComposition = true;
            _usingPremultipliedAlpha = premultiplied;
            _attachedToHostComposition = false;
            dcompDevice = dcompTarget = dcompVisual = swapChain = IntPtr.Zero;
            return true;
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        finally
        {
            if (dcompVisual != IntPtr.Zero) Com.Release(dcompVisual);
            if (dcompTarget != IntPtr.Zero) Com.Release(dcompTarget);
            if (dcompDevice != IntPtr.Zero) Com.Release(dcompDevice);
            if (swapChain != IntPtr.Zero) Com.Release(swapChain);
            if (dxgiDevice != IntPtr.Zero) Com.Release(dxgiDevice);
        }
    }

    void ReleaseBackBufferForResize(bool waitIdle = true)
    {
        // 1. 等待在途 GPU 提交完成，避免驱动（如 Intel Arc）仍在读写旧后备缓冲或刚释放的离屏纹理时
        //    与 ResizeBuffers / SwapChain 销毁并发操作内部资源表。
        if (waitIdle && !_device.IsLost && !_device.IsDisposed)
            _device.WaitIdle();

        // 2. 先解除立即上下文的渲染目标/深度模板与全部管线绑定，清除上下文对后备缓冲 RTV 与离屏 SRV 的内部引用。
        _device.UnbindContextState();

        // 3. 释放托管层持有的后备缓冲 ID3D11Texture2D 与 ID3D11RenderTargetView。
        ReleaseTexture();

        // 4. 必须调用 ID3D11DeviceContext::Flush()：D3D11 立即上下文对已 Release 的对象采用延迟销毁，
        //    不 Flush 则 DXGI ResizeBuffers 仍可能看到残留内部引用并触发原生 AV。
        _device.FlushContext();
    }

    void ReleaseSwapchainResources()
    {
        ReleaseBackBufferForResize(waitIdle: !_device.IsLost && !_device.IsDisposed);
        if (_attachedToHostComposition)
        {
            _attachedToHostComposition = false;
            _surface?.DetachCompositionSwapChain();
        }
        if (_dcompVisual != IntPtr.Zero)
        {
            _ = Com.DCompVisualSetContent(_dcompVisual, IntPtr.Zero);
        }
        if (_dcompTarget != IntPtr.Zero)
        {
            _ = Com.DCompTargetSetRoot(_dcompTarget, IntPtr.Zero);
        }
        if (_dcompDevice != IntPtr.Zero)
        {
            _ = Com.DCompCommit(_dcompDevice);
        }
        if (_dcompVisual != IntPtr.Zero) { Com.Release(_dcompVisual); _dcompVisual = IntPtr.Zero; }
        if (_dcompTarget != IntPtr.Zero) { Com.Release(_dcompTarget); _dcompTarget = IntPtr.Zero; }
        if (_dcompDevice != IntPtr.Zero) { Com.Release(_dcompDevice); _dcompDevice = IntPtr.Zero; }
        if (_swapChain != IntPtr.Zero) { Com.Release(_swapChain); _swapChain = IntPtr.Zero; }
        _usingComposition = false;
        _usingPremultipliedAlpha = false;
    }

    public override void Resize(PixelSize size)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(D3D11Swapchain));
        if (size == _size) return;
        if (size.IsEmpty)
        {
            _size = size;
            ReleaseBackBufferForResize();
            return;
        }
        ReleaseBackBufferForResize();
        if (_swapChain == IntPtr.Zero)
        {
            CreateSwapchain(size);
            _size = size;
            return;
        }
        int hr = Com.ResizeBuffers(_swapChain, 0, (uint)size.Width, (uint)size.Height, 0 /* DXGI_FORMAT_UNKNOWN */, 0);
        if (hr < 0)
        {
            _size = default;
            ThrowPresentError(hr, "resize the D3D11 swapchain");
        }
        _size = size;
    }

    public override GpuTexture? AcquireNextTexture()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(D3D11Swapchain));
        if (_size.IsEmpty) return null;
        long surfaceResetGen = _surface?.PresentationResetGeneration ?? 0;
        bool wantsComposition = _surface?.RequiresCompositionSwapChain == true && !_compositionUnavailable;
        bool wantsPremultiplied = wantsComposition && (_surface?.RequiresPremultipliedSwapChainAlpha ?? true);
        if (_swapChain != IntPtr.Zero
            && (wantsComposition != _usingComposition
                || (wantsComposition && wantsPremultiplied != _usingPremultipliedAlpha)
                || surfaceResetGen != _appliedResetGeneration))
        {
            ReleaseSwapchainResources();
            _appliedResetGeneration = surfaceResetGen;
            CreateSwapchain(_size);
            _firstPresent = true;
        }
        if (_swapChain == IntPtr.Zero) return null;
        if (_texture is not null) return _texture;

        Guid iid = D3D11Iids.Id3D11Texture2D;
        int hr = Com.GetBuffer(_swapChain, 0, ref iid, out IntPtr backBuffer);
        if (hr < 0 || backBuffer == IntPtr.Zero)
        {
            if (hr == D3D11Constants.DxgiErrorDeviceRemoved || hr == D3D11Constants.DxgiErrorDeviceReset)
                _device.NotifyDeviceLost("the Direct3D 11 device was removed while acquiring a swapchain buffer");
            return null;
        }

        IntPtr rtv = IntPtr.Zero;
        hr = Com.CreateRenderTargetView(_device.Handle, backBuffer, IntPtr.Zero, out rtv);
        if (hr < 0)
        {
            Com.Release(backBuffer);
            ThrowPresentError(hr, "create the swapchain back-buffer render target view");
        }
        // 后备缓冲由交换链拥有；在 D3D11 翻转模型下 GetBuffer(0) 与其 RTV 可跨帧复用，仅在 Resize / Release / 错误时释放。
        _texture = new D3D11Texture(backBuffer, IntPtr.Zero, rtv, _size.Width, _size.Height,
            GpuTextureFormat.Bgra8Unorm, D3D11Constants.DxgiFormatB8G8R8A8Unorm, GpuTextureUsage.RenderTarget,
            backBufferGeneration: ++_backBufferGeneration);
        return _texture;
    }

    /// <summary>
    /// 命令列表提交时呈现最近一次取得的图像。窗口化翻转模型（FLIP_DISCARD / FLIP_SEQUENTIAL）由 DWM
    /// 按显示器 VSync 无撕裂合成，默认使用 <c>Present(0, 0)</c> 避免在 WM_PAINT 阻塞 UI 线程及跨虚拟显卡（IDD）卡顿；
    /// 连续动画节拍由平台层低优先级帧定时器控制。可通过 <c>AWAUI_D3D11_VSYNC=1</c> 显式恢复同步等待。
    /// </summary>
    internal void PresentFrame()
    {
        if (_disposed || _swapChain == IntPtr.Zero)
        {
            ReleaseTexture();
            return;
        }
        bool isFlipModel = _swapEffect == D3D11Constants.DxgiSwapEffectFlipDiscard
            || _swapEffect == D3D11Constants.DxgiSwapEffectFlipSequential;
        uint syncInterval = (_firstPresent || (isFlipModel && !_syncToVBlank)) ? 0u : 1u;
        _firstPresent = false;
        int hr = Com.Present(_swapChain, syncInterval, 0);
        if (hr >= 0)
        {
            _surface?.NotifyGpuFramePresented();
            _device.PrepareFilterShader();
        }
        if (hr < 0)
        {
            ReleaseBackBufferForResize(waitIdle: false);
            ThrowPresentError(hr, "present the D3D11 swapchain");
        }
    }

    void ThrowPresentError(int hr, string operation)
    {
        if (hr == D3D11Constants.DxgiErrorDeviceRemoved || hr == D3D11Constants.DxgiErrorDeviceReset)
            _device.NotifyDeviceLost("the Direct3D 11 device was removed");
        throw new GpuException($"Could not {operation} (HRESULT 0x{hr:X8}).");
    }

    void ReleaseTexture()
    {
        var texture = _texture;
        _texture = null;
        texture?.Dispose();
    }

    protected override void Release()
    {
        if (_disposed) return;
        _disposed = true;
        _device.UnregisterSwapchain();
        _surface?.SetGpuPresented(false);
        ReleaseSwapchainResources();
        GC.KeepAlive(_device);
    }
}
