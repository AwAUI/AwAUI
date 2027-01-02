using System;
using System.Diagnostics;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.D3D11.Interop;

namespace AwAUI.Rhi.D3D11;

/// <summary>
/// D3D11 交换链呈现模式（#374）：可通过环境变量 <see cref="D3D11Swapchain.SwapEffectEnvironmentVariable"/> /
/// <see cref="D3D11Swapchain.CompositionEnvironmentVariable"/> 或 <see cref="D3D11Swapchain.PreferredSwapEffectMode"/> 配置，
/// 用于在部分显卡驱动（如 MPO / G-SYNC 切换触发整屏闪烁）下显式切换至 DirectComposition 合成交换链或非翻转 BitBlt 模式。
/// </summary>
public enum D3D11SwapEffectMode
{
    /// <summary>自动模式（默认）：透明/材质/合成视图走 DirectComposition，普通不透明窗口按 FLIP_DISCARD → FLIP_SEQUENTIAL → DISCARD 尝试 HWND 交换链。</summary>
    Auto = 0,

    /// <summary>强制 DirectComposition 合成交换链（不透明窗口也挂入窗口级视觉树并保持 <c>DXGI_ALPHA_MODE_IGNORE</c>），避免触发 HWND 独立翻转 / MPO。</summary>
    Composition = 1,

    /// <summary>HWND 优先 <c>DXGI_SWAP_EFFECT_FLIP_DISCARD</c>（失败时依次回退 FLIP_SEQUENTIAL → DISCARD）。</summary>
    FlipDiscard = 2,

    /// <summary>HWND 优先 <c>DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL</c>（失败时回退 DISCARD）。</summary>
    FlipSequential = 3,

    /// <summary>传统 BitBlt 非翻转模型 <c>DXGI_SWAP_EFFECT_DISCARD</c>（不进入 Flip / MPO 路径）。</summary>
    Discard = 4,
}

/// <summary>
/// 基于 HWND 的 DXGI 翻转模型交换链（IDXGIFactory2.CreateSwapChainForHwnd）。
/// 后备缓冲格式为 BGRA8；每帧 <see cref="AcquireNextTexture"/> 取得当前后备缓冲、渲染、<see cref="GpuCommandList.Present"/>
/// 之后由命令列表提交时调用 <see cref="PresentFrame"/>。优先 DXGI_SWAP_EFFECT_FLIP_DISCARD，
/// 系统不支持时依次回退 FLIP_SEQUENTIAL、DISCARD；可通过 <see cref="SwapEffectEnvironmentVariable"/> 覆盖。
/// </summary>
public sealed class D3D11Swapchain : GpuSwapchain
{
    public const string BufferCountEnvironmentVariable = "AWAUI_D3D11_BUFFER_COUNT";
    public const string VSyncEnvironmentVariable = "AWAUI_D3D11_VSYNC";
    public const string SwapEffectEnvironmentVariable = "AWAUI_D3D11_SWAP_EFFECT";
    public const string CompositionEnvironmentVariable = "AWAUI_D3D11_COMPOSITION";

    static int s_preferredSwapEffectMode = -1;

    /// <summary>
    /// 进程级 D3D11 交换链呈现模式偏好（<c>null</c> 表示跟随环境变量
    /// <see cref="SwapEffectEnvironmentVariable"/> / <see cref="CompositionEnvironmentVariable"/>，默认 <see cref="D3D11SwapEffectMode.Auto"/>）。
    /// </summary>
    public static D3D11SwapEffectMode? PreferredSwapEffectMode
    {
        get
        {
            int raw = Volatile.Read(ref s_preferredSwapEffectMode);
            return raw >= 0 ? (D3D11SwapEffectMode)raw : null;
        }
        set => Volatile.Write(ref s_preferredSwapEffectMode, value is { } mode ? (int)mode : -1);
    }

    readonly D3D11Device _device;
    readonly IWin32WindowSurface? _surface;
    readonly IntPtr _hwnd;
    readonly bool _syncToVBlank;
    readonly D3D11SwapEffectMode _swapEffectMode;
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
        _swapEffectMode = ReadSwapEffectMode();
        _appliedResetGeneration = surface.PresentationResetGeneration;
        CreateSwapchain(size);
        _device.RegisterSwapchain();
        _surface.SetGpuPresented(true);
    }

    static D3D11SwapEffectMode ReadSwapEffectMode()
    {
        string? swapEffect = null;
        string? composition = null;
        try
        {
            swapEffect = Environment.GetEnvironmentVariable(SwapEffectEnvironmentVariable);
            composition = Environment.GetEnvironmentVariable(CompositionEnvironmentVariable);
        }
        catch (System.Security.SecurityException) { }
        return ResolveSwapEffectMode(PreferredSwapEffectMode, swapEffect, composition);
    }

    internal static D3D11SwapEffectMode ParseSwapEffectMode(string? swapEffectValue, string? compositionValue = null)
    {
        if (!string.IsNullOrWhiteSpace(swapEffectValue))
        {
            string normalized = swapEffectValue.Trim();
            if (string.Equals(normalized, "auto", StringComparison.OrdinalIgnoreCase))
                return D3D11SwapEffectMode.Auto;
            if (string.Equals(normalized, "composition", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "dcomp", StringComparison.OrdinalIgnoreCase))
                return D3D11SwapEffectMode.Composition;
            if (string.Equals(normalized, "flip_discard", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "flip-discard", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "flipdiscard", StringComparison.OrdinalIgnoreCase))
                return D3D11SwapEffectMode.FlipDiscard;
            if (string.Equals(normalized, "flip_sequential", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "flip-sequential", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "flipsequential", StringComparison.OrdinalIgnoreCase))
                return D3D11SwapEffectMode.FlipSequential;
            if (string.Equals(normalized, "discard", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "bitblt", StringComparison.OrdinalIgnoreCase))
                return D3D11SwapEffectMode.Discard;
        }

        if (!string.IsNullOrWhiteSpace(compositionValue))
        {
            string flag = compositionValue.Trim();
            if (flag == "1" || string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase))
                return D3D11SwapEffectMode.Composition;
        }

        return D3D11SwapEffectMode.Auto;
    }

    internal static D3D11SwapEffectMode ResolveSwapEffectMode(
        D3D11SwapEffectMode? configured,
        string? swapEffectEnv,
        string? compositionEnv) =>
        configured ?? ParseSwapEffectMode(swapEffectEnv, compositionEnv);

    internal static bool ResolveShouldUseComposition(
        bool surfaceRequiresComposition,
        D3D11SwapEffectMode mode,
        bool compositionUnavailable) =>
        !compositionUnavailable
        && (surfaceRequiresComposition || mode == D3D11SwapEffectMode.Composition);

    internal static bool ResolvePremultipliedAlpha(
        bool wantsComposition,
        bool surfaceRequiresPremultipliedAlpha) =>
        wantsComposition && surfaceRequiresPremultipliedAlpha;

    static void LogDCompDiagnostic(string message)
    {
        string line = "[AwAUI.Rhi.D3D11.DComp] " + message;
        try { Trace.TraceWarning(line); } catch { }
        try { Console.Error.WriteLine(line); } catch { }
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

    /// <summary>当前是否采用 DirectComposition 合成交换链（Mica / Acrylic / 透明窗口 / 合成视图 / <see cref="D3D11SwapEffectMode.Composition"/> 路径）。</summary>
    public bool IsCompositionSwapChain => _usingComposition;

    /// <summary>本交换链生效的呈现模式配置。</summary>
    public D3D11SwapEffectMode SwapEffectMode => _swapEffectMode;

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

    static readonly (int SwapEffect, int Scaling)[] s_hwndFlipSequentialCandidates =
    [
        (D3D11Constants.DxgiSwapEffectFlipSequential, ResolveHwndScaling(D3D11Constants.DxgiSwapEffectFlipSequential, preferNoScaling: true)),
        (D3D11Constants.DxgiSwapEffectFlipSequential, ResolveHwndScaling(D3D11Constants.DxgiSwapEffectFlipSequential, preferNoScaling: false)),
        (D3D11Constants.DxgiSwapEffectDiscard, ResolveHwndScaling(D3D11Constants.DxgiSwapEffectDiscard, preferNoScaling: true)),
    ];

    static readonly (int SwapEffect, int Scaling)[] s_hwndDiscardCandidates =
    [
        (D3D11Constants.DxgiSwapEffectDiscard, ResolveHwndScaling(D3D11Constants.DxgiSwapEffectDiscard, preferNoScaling: true)),
    ];

    /// <summary>返回 HWND 交换链创建的回退候选序列：优先保持翻转模型（NONE → STRETCH），再降级交换效果。</summary>
    internal static ReadOnlySpan<(int SwapEffect, int Scaling)> GetHwndSwapchainCandidates() => s_hwndSwapchainCandidates;

    internal static ReadOnlySpan<(int SwapEffect, int Scaling)> GetHwndSwapchainCandidates(D3D11SwapEffectMode mode) => mode switch
    {
        D3D11SwapEffectMode.FlipSequential => s_hwndFlipSequentialCandidates,
        D3D11SwapEffectMode.Discard => s_hwndDiscardCandidates,
        _ => s_hwndSwapchainCandidates,
    };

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

    internal delegate int TryCreateDCompTargetCallback(int topmost, out IntPtr target);

    internal readonly struct DCompTargetCreationResult
    {
        public DCompTargetCreationResult(IntPtr target, bool isTopmost, int hresult, bool retriedWithTopmost, string? diagnostic)
        {
            Target = target;
            IsTopmost = isTopmost;
            HResult = hresult;
            RetriedWithTopmost = retriedWithTopmost;
            Diagnostic = diagnostic;
        }

        public IntPtr Target { get; }
        public bool IsTopmost { get; }
        public int HResult { get; }
        public bool RetriedWithTopmost { get; }
        public string? Diagnostic { get; }
        public bool Succeeded => HResult >= 0 && Target != IntPtr.Zero;
    }

    internal static DCompTargetCreationResult TryCreateStandaloneDCompTarget(
        IntPtr hwnd,
        TryCreateDCompTargetCallback createTarget)
    {
        int hr = createTarget(topmost: 0, out IntPtr target);
        if (hr >= 0 && target != IntPtr.Zero)
            return new DCompTargetCreationResult(target, isTopmost: false, hr, retriedWithTopmost: false, diagnostic: null);

        if (hr == D3D11Constants.DCompositionErrorWindowAlreadyComposed)
        {
            int retryHr = createTarget(topmost: 1, out IntPtr retryTarget);
            if (retryHr >= 0 && retryTarget != IntPtr.Zero)
            {
                return new DCompTargetCreationResult(
                    retryTarget,
                    isTopmost: true,
                    retryHr,
                    retriedWithTopmost: true,
                    diagnostic: $"CreateTargetForHwnd(hwnd=0x{hwnd.ToInt64():X}, topmost=false) returned 0x{hr:X8} (DCOMPOSITION_ERROR_WINDOW_ALREADY_COMPOSED); retrying with topmost=true succeeded.");
            }

            string retryDetail = retryHr >= 0
                ? $"returned null target (HRESULT 0x{retryHr:X8})"
                : $"failed with HRESULT 0x{retryHr:X8}";
            return new DCompTargetCreationResult(
                IntPtr.Zero,
                isTopmost: true,
                retryHr,
                retriedWithTopmost: true,
                diagnostic: $"CreateTargetForHwnd(hwnd=0x{hwnd.ToInt64():X}, topmost=false) returned 0x{hr:X8} (DCOMPOSITION_ERROR_WINDOW_ALREADY_COMPOSED), and topmost=true fallback {retryDetail}.");
        }

        string detail = hr >= 0
            ? $"returned null target (HRESULT 0x{hr:X8})"
            : $"failed with HRESULT 0x{hr:X8}";
        return new DCompTargetCreationResult(
            IntPtr.Zero,
            isTopmost: false,
            hr,
            retriedWithTopmost: false,
            diagnostic: $"CreateTargetForHwnd(hwnd=0x{hwnd.ToInt64():X}, topmost=false) {detail}.");
    }

    internal static int TryCreateHwndSwapchain(
        uint width,
        uint height,
        uint flipBuffers,
        TryCreateSwapChainCallback createCallback,
        out IntPtr swapChain,
        out int chosenEffect,
        out int chosenScaling) =>
        TryCreateHwndSwapchain(
            width,
            height,
            flipBuffers,
            D3D11SwapEffectMode.Auto,
            createCallback,
            out swapChain,
            out chosenEffect,
            out chosenScaling);

    internal static int TryCreateHwndSwapchain(
        uint width,
        uint height,
        uint flipBuffers,
        D3D11SwapEffectMode mode,
        TryCreateSwapChainCallback createCallback,
        out IntPtr swapChain,
        out int chosenEffect,
        out int chosenScaling)
    {
        var candidates = GetHwndSwapchainCandidates(mode);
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

        bool wantsComposition = ResolveShouldUseComposition(
            _surface?.RequiresCompositionSwapChain == true,
            _swapEffectMode,
            _compositionUnavailable);
        if (wantsComposition)
        {
            bool premultiplied = ResolvePremultipliedAlpha(
                wantsComposition: true,
                _surface?.RequiresPremultipliedSwapChainAlpha == true);
            if (TryCreateCompositionSwapchain(width, height, flipBuffers, premultiplied))
                return;
            _compositionUnavailable = true;
        }

        int hr = TryCreateHwndSwapchain(
            width,
            height,
            flipBuffers,
            _swapEffectMode,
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
            int hr = Com.QueryInterface(_device.Handle, ref dxgiIid, out dxgiDevice);
            if (hr < 0 || dxgiDevice == IntPtr.Zero)
            {
                LogDCompDiagnostic($"QueryInterface(IDXGIDevice) failed for hwnd=0x{_hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return false;
            }

            Guid dcompIid = D3D11Iids.IdCompositionDevice;
            hr = DCompNative.DCompositionCreateDevice(dxgiDevice, ref dcompIid, out dcompDevice);
            if (hr < 0 || dcompDevice == IntPtr.Zero)
            {
                LogDCompDiagnostic($"DCompositionCreateDevice failed for hwnd=0x{_hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return false;
            }

            var targetResult = TryCreateStandaloneDCompTarget(
                _hwnd,
                (int topmost, out IntPtr createdTarget) => Com.DCompCreateTargetForHwnd(dcompDevice, _hwnd, topmost, out createdTarget));
            if (targetResult.Diagnostic is not null)
                LogDCompDiagnostic(targetResult.Diagnostic);
            if (!targetResult.Succeeded)
                return false;
            dcompTarget = targetResult.Target;

            hr = Com.DCompCreateVisual(dcompDevice, out dcompVisual);
            if (hr < 0 || dcompVisual == IntPtr.Zero)
            {
                LogDCompDiagnostic($"DCompCreateVisual failed for hwnd=0x{_hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return false;
            }
            hr = Com.DCompVisualSetContent(dcompVisual, swapChain);
            if (hr < 0)
            {
                LogDCompDiagnostic($"DCompVisualSetContent failed for hwnd=0x{_hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return false;
            }
            hr = Com.DCompTargetSetRoot(dcompTarget, dcompVisual);
            if (hr < 0)
            {
                LogDCompDiagnostic($"DCompTargetSetRoot failed for hwnd=0x{_hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return false;
            }
            hr = Com.DCompCommit(dcompDevice);
            if (hr < 0)
            {
                LogDCompDiagnostic($"DCompCommit failed for hwnd=0x{_hwnd.ToInt64():X} (HRESULT 0x{hr:X8}).");
                return false;
            }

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
        catch (DllNotFoundException ex)
        {
            LogDCompDiagnostic($"DirectComposition unavailable (DllNotFoundException: {ex.Message}).");
            return false;
        }
        catch (EntryPointNotFoundException ex)
        {
            LogDCompDiagnostic($"DirectComposition unavailable (EntryPointNotFoundException: {ex.Message}).");
            return false;
        }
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
        bool wantsComposition = ResolveShouldUseComposition(
            _surface?.RequiresCompositionSwapChain == true,
            _swapEffectMode,
            _compositionUnavailable);
        bool wantsPremultiplied = ResolvePremultipliedAlpha(
            wantsComposition,
            _surface?.RequiresPremultipliedSwapChainAlpha == true);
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
