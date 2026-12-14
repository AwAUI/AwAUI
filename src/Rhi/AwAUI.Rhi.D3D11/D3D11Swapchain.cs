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
    int _swapEffect;
    PixelSize _size;
    D3D11Texture? _texture;
    bool _firstPresent = true;
    bool _disposed;

    internal D3D11Swapchain(D3D11Device device, IWin32WindowSurface surface, PixelSize size)
    {
        _device = device;
        _surface = surface;
        _hwnd = surface.Hwnd;
        _size = size;
        _syncToVBlank = ReadVSyncEnabled();
        CreateSwapchain(size);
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

    public override PixelSize Size => _size;
    public override GpuTextureFormat Format => GpuTextureFormat.Bgra8Unorm;

    unsafe void CreateSwapchain(PixelSize size)
    {
        uint width = (uint)(size.IsEmpty ? 1 : size.Width);
        uint height = (uint)(size.IsEmpty ? 1 : size.Height);
        int[] effects =
        {
            D3D11Constants.DxgiSwapEffectFlipDiscard,
            D3D11Constants.DxgiSwapEffectFlipSequential,
            D3D11Constants.DxgiSwapEffectDiscard,
        };
        int last = D3D11Constants.DxgiErrorInvalidCall;
        uint flipBuffers = ReadFlipBufferCount();
        for (int i = 0; i < effects.Length; i++)
        {
            var desc = new DxgiSwapChainDesc1
            {
                Width = width,
                Height = height,
                Format = D3D11Constants.DxgiFormatB8G8R8A8Unorm,
                Stereo = 0,
                SampleDesc = new DxgiSampleDesc { Count = 1, Quality = 0 },
                BufferUsage = D3D11Constants.DxgiUsageRenderTargetOutput,
                // 翻转模型默认双缓冲（降低输入延迟与显存占用；可通过 AWAUI_D3D11_BUFFER_COUNT=3 覆盖）
                BufferCount = effects[i] == D3D11Constants.DxgiSwapEffectDiscard ? 1u : flipBuffers,
                Scaling = D3D11Constants.DxgiScalingStretch,
                SwapEffect = effects[i],
                AlphaMode = D3D11Constants.DxgiAlphaModeIgnore,
                Flags = 0,
            };
            int hr = Com.CreateSwapChainForHwnd(_device.Factory, _device.Handle, _hwnd, &desc, IntPtr.Zero, IntPtr.Zero, out _swapChain);
            if (hr >= 0 && _swapChain != IntPtr.Zero)
            {
                _swapEffect = effects[i];
                return;
            }
            last = hr;
            _swapChain = IntPtr.Zero;
        }
        ThrowPresentError(last, "create the D3D11 swapchain");
    }

    public override void Resize(PixelSize size)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(D3D11Swapchain));
        if (size == _size) return;
        _size = size;
        ReleaseTexture();
        if (size.IsEmpty) return;
        if (_swapChain == IntPtr.Zero)
        {
            CreateSwapchain(size);
            return;
        }
        int hr = Com.ResizeBuffers(_swapChain, 0, (uint)size.Width, (uint)size.Height, 0 /* DXGI_FORMAT_UNKNOWN */, 0);
        if (hr < 0) ThrowPresentError(hr, "resize the D3D11 swapchain");
    }

    public override GpuTexture? AcquireNextTexture()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(D3D11Swapchain));
        if (_size.IsEmpty || _swapChain == IntPtr.Zero) return null;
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
            GpuTextureFormat.Bgra8Unorm, D3D11Constants.DxgiFormatB8G8R8A8Unorm, GpuTextureUsage.RenderTarget);
        return _texture;
    }

    /// <summary>
    /// 命令列表提交时呈现最近一次取得的图像。窗口化翻转模型（FLIP_DISCARD / FLIP_SEQUENTIAL）由 DWM
    /// 按显示器 VSync 无撕裂合成，默认使用 <c>Present(0, 0)</c> 避免在 WM_PAINT 阻塞 UI 线程及跨虚拟显卡（IDD）卡顿；
    /// 连续动画节拍由平台层低优先级帧定时器控制。可通过 <c>AWAUI_D3D11_VSYNC=1</c> 显式恢复同步等待。
    /// </summary>
    internal void PresentFrame()
    {
        if (_swapChain == IntPtr.Zero)
        {
            ReleaseTexture();
            return;
        }
        bool isFlipModel = _swapEffect == D3D11Constants.DxgiSwapEffectFlipDiscard
            || _swapEffect == D3D11Constants.DxgiSwapEffectFlipSequential;
        uint syncInterval = (_firstPresent || (isFlipModel && !_syncToVBlank)) ? 0u : 1u;
        _firstPresent = false;
        int hr = Com.Present(_swapChain, syncInterval, 0);
        if (hr >= 0) _surface?.NotifyGpuFramePresented();
        if (hr < 0)
        {
            ReleaseTexture();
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
        _texture?.Dispose();
        _texture = null;
    }

    protected override void Release()
    {
        if (_disposed) return;
        _disposed = true;
        _surface?.SetGpuPresented(false);
        ReleaseTexture();
        Com.Release(_swapChain);
        _swapChain = IntPtr.Zero;
        GC.KeepAlive(_device);
    }
}
