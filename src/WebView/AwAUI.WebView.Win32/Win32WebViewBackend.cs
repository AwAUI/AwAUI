using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.WebView;
using AwAUI.WebView.Win32.Interop;
using AwAUI.Win32;

namespace AwAUI.WebView.Win32;

/// <summary>
/// Windows 平台 WebView2 后端（design/31 §4.1，D56）：
/// 纯 C# COM 裸 vtable 直连系统 Edge WebView2 Runtime（<c>EmbeddedBrowserWebView.dll</c>），
/// 零第三方 NuGet、零打包 <c>WebView2Loader.dll</c>、NativeAOT 友好。
/// </summary>
public sealed unsafe class Win32WebViewBackend : WebViewBackend
{
    public const string CompositionEnvironmentVariable = "AWAUI_WIN32_WEBVIEW_COMPOSITION";

    static readonly object s_loadGate = new();
    internal static readonly WebView2EnvironmentCache s_environmentCache =
        new(ptr => WebView2Com.AddRef(ptr), ptr => { WebView2Com.Release(ptr); });
    static IntPtr s_embeddedModule;
    static IntPtr s_createEnvInternal;

    public override string Name => "Windows WebView2 (COM vtable)";

    // Windows 10+ 默认启用 DirectComposition 合成宿主（design/60，#199），支持逐像素透明背景与抗锯齿圆角；
    // 通过 AWAUI_WIN32_WEBVIEW_COMPOSITION=0 禁用或在不支持 DirectComposition 的环境回退至窗口化 HWND 时不声明此能力。
    public override WebViewCapabilities Capabilities =>
        WebViewCapabilities.CustomSchemes
        | WebViewCapabilities.PreloadScripts
        | WebViewCapabilities.DevTools
        | WebViewCapabilities.SnapshotCapture
        | WebViewCapabilities.IncognitoProfile
        | WebViewCapabilities.ProcessCrashRecovery
        | WebViewCapabilities.CustomSchemeRequestHeaders
        | WebViewCapabilities.CustomSchemeRequestBody
        | WebViewCapabilities.CustomSchemeStreamingResponse
        | (IsCompositionPreferred(
            isWindows10OrGreater: !RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || OperatingSystem.IsWindowsVersionAtLeast(10, 0),
            envValue: ReadCompositionEnvironmentVariable())
            ? WebViewCapabilities.TransparentBackground
            : WebViewCapabilities.None);

    internal static bool IsCompositionPreferred(bool isWindows10OrGreater, string? envValue)
    {
        if (!isWindows10OrGreater) return false;
        if (string.IsNullOrWhiteSpace(envValue)) return true;
        string trimmed = envValue.Trim();
        return trimmed != "0" && !string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase);
    }

    static string? ReadCompositionEnvironmentVariable()
    {
        try { return Environment.GetEnvironmentVariable(CompositionEnvironmentVariable); }
        catch (System.Security.SecurityException) { return null; }
    }

    public override WebViewAvailabilityResult CheckAvailability(WindowImpl hostWindow)
    {
        if (hostWindow is null) throw new ArgumentNullException(nameof(hostWindow));
        return EvaluateAvailability(
            isWindows: RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
            hasNativeHost: hostWindow.GetFeature<NativeViewHostManager>() is not null,
            isWin32Window: hostWindow is Win32Window,
            hasWindowHandle: hostWindow.TryGetPlatformHandle() is not null,
            windowTypeName: hostWindow.GetType().Name,
            apartmentState: Thread.CurrentThread.GetApartmentState(),
            isRuntimeLoaded: Volatile.Read(ref s_createEnvInternal) != IntPtr.Zero,
            locateRuntime: static () => WebView2RuntimeLocator.TryLocate(out _, out _),
            backend: this);
    }

    internal static WebViewAvailabilityResult EvaluateAvailability(
        bool isWindows,
        bool hasNativeHost,
        bool isWin32Window,
        bool hasWindowHandle,
        string windowTypeName,
        ApartmentState apartmentState,
        bool isRuntimeLoaded,
        Func<bool> locateRuntime,
        WebViewBackend backend)
    {
        if (!isWindows)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.LibraryLoadFailed,
                "Win32WebViewBackend can only run on Windows.",
                backend);
        }

        if (!hasNativeHost)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.NativeHostUnsupported,
                $"Window '{windowTypeName}' does not provide a NativeViewHostManager feature.",
                backend);
        }

        if (!isWin32Window)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.NativeHostUnsupported,
                $"Win32WebViewBackend requires a Win32Window host, got '{windowTypeName}'.",
                backend);
        }

        if (!hasWindowHandle)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.NativeHostUnsupported,
                "The target Win32Window is closed or has no native HWND handle.",
                backend);
        }

        if (apartmentState != ApartmentState.STA)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.ThreadingModelUnsupported,
                $"WebView2 must be initialized on a single-threaded apartment (STA) UI thread. Current thread apartment state: {apartmentState}.",
                backend);
        }

        if (!isRuntimeLoaded && !locateRuntime())
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.RuntimeNotFound,
                "Microsoft Edge WebView2 Runtime was not found on this machine.",
                backend);
        }

        return WebViewAvailabilityResult.Available(backend);
    }

    public override async Task<WebViewInstance> CreateInstanceAsync(
        WindowImpl hostWindow,
        WebViewCreationOptions options,
        IWebViewEvents events,
        CancellationToken ct)
    {
        if (hostWindow is null) throw new ArgumentNullException(nameof(hostWindow));
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (events is null) throw new ArgumentNullException(nameof(events));
        ct.ThrowIfCancellationRequested();

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            throw new WebViewInitializationException(WebViewFailureReason.LibraryLoadFailed, "Win32WebViewBackend can only run on Windows.");

        EnsureSta(Thread.CurrentThread.GetApartmentState());
        if (hostWindow is not Win32Window win32Window || win32Window.Handle == IntPtr.Zero)
            throw new WebViewInitializationException(
                WebViewFailureReason.NativeHostUnsupported,
                $"Win32WebViewBackend requires a live Win32Window host, got '{hostWindow.GetType().Name}'.");

        IntPtr createEnvFn = EnsureEmbeddedRuntimeLoaded();
        bool preferComposition = IsCompositionPreferred(
            OperatingSystem.IsWindowsVersionAtLeast(10, 0),
            ReadCompositionEnvironmentVariable()) && win32Window.CanHostCompositionViews;
        var instance = new Win32WebViewInstance(win32Window, preferComposition, options, events);
        try
        {
            // 保持 STA 线程亲和：不加 ConfigureAwait(false)，确保 WebView2 回调在 UI STA 线程上直接延续
            await instance.InitializeAsync(createEnvFn, ct);
            return instance;
        }
        catch
        {
            instance.Dispose();
            throw;
        }
    }

    internal static void EnsureSta(ApartmentState apartmentState)
    {
        if (apartmentState != ApartmentState.STA)
            throw new WebViewInitializationException(
                WebViewFailureReason.ThreadingModelUnsupported,
                $"WebView2 must be initialized on a single-threaded apartment (STA) UI thread. Current thread apartment state: {apartmentState}.");
    }

    static IntPtr EnsureEmbeddedRuntimeLoaded()
    {
        IntPtr cached = Volatile.Read(ref s_createEnvInternal);
        if (cached != IntPtr.Zero) return cached;
        lock (s_loadGate)
        {
            cached = Volatile.Read(ref s_createEnvInternal);
            if (cached != IntPtr.Zero) return cached;
            if (!WebView2RuntimeLocator.TryLocate(out string dllPath, out _))
                throw new WebViewInitializationException(WebViewFailureReason.RuntimeNotFound,
                    "Microsoft Edge WebView2 Runtime was not found on this machine.");

            IntPtr module;
            fixed (char* pPath = dllPath)
                module = WebView2Com.LoadLibraryW(pPath);
            if (module == IntPtr.Zero)
                throw new WebViewInitializationException(WebViewFailureReason.LibraryLoadFailed,
                    $"Failed to load WebView2 runtime library '{dllPath}' (Win32 error {Marshal.GetLastWin32Error()}).");

            var procName = Encoding.ASCII.GetBytes("CreateWebViewEnvironmentWithOptionsInternal\0");
            IntPtr proc;
            fixed (byte* pName = procName)
                proc = WebView2Com.GetProcAddress(module, pName);
            if (proc == IntPtr.Zero)
                throw new WebViewInitializationException(WebViewFailureReason.LibraryLoadFailed,
                    "EmbeddedBrowserWebView.dll does not export CreateWebViewEnvironmentWithOptionsInternal.");

            s_embeddedModule = module;
            Volatile.Write(ref s_createEnvInternal, proc);
            return proc;
        }
    }
}

/// <summary>单个 Win32 WebView2 实例（通过裸 COM vtable 驱动 <c>ICoreWebView2CompositionController / ICoreWebView2Controller / ICoreWebView2</c>）。</summary>
internal sealed unsafe partial class Win32WebViewInstance : WebViewInstance
{
    const uint WS_CHILD = 0x40000000;
    const uint WS_CLIPSIBLINGS = 0x04000000;
    const uint WS_CLIPCHILDREN = 0x02000000;
    const uint WM_SIZE = 0x0005;
    const uint WM_SETFOCUS = 0x0007;
    const uint WM_NCDESTROY = 0x0082;
    // WM_APP range: runs work queued from background threads (resource handlers) back on the UI STA thread.
    const uint WM_RUN_QUEUED = 0x8000 + 0x57;
    static readonly IntPtr HWND_MESSAGE = new(-3);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, Win32WebViewInstance> s_byHwnd = new();

#if NET8_0_OR_GREATER
    static readonly IntPtr s_wndProcPtr = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, IntPtr>)&HostWndProc;
#else
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    static readonly WndProcDelegate s_wndProc = HostWndProc;
    static readonly IntPtr s_wndProcPtr = Marshal.GetFunctionPointerForDelegate(s_wndProc);
#endif

    readonly Win32Window? _hostWindow;
    readonly bool _preferComposition;
    readonly WebViewCreationOptions _options;
    readonly IWebViewEvents _events;
    readonly List<(IntPtr TargetCom, int RemoveSlot, EventRegistrationToken Token, WebView2ComCallback Handler)> _eventHandlers = new();
    bool _isCompositionMode;
    IntPtr _compositionToken;
    IntPtr _hostHwnd;
    IntPtr _prevWndProc;
    IntPtr _environment;
    IntPtr _environment3;
    IntPtr _controller;
    IntPtr _controller2;
    IntPtr _controller3;
    IntPtr _compositionController;
    IntPtr _compositionController3;
    IntPtr _webView;
    IntPtr _attachedContentVisual;
    IntPtr _currentCursor;
    Action<IntPtr>? _onCursorChanged;
    Action<bool>? _onFocusChanged;
    Action<bool>? _onFocusExitRequested;
    bool _compositionVisible;
    bool _hasLastBounds;
    RECT _lastBounds;
    NativeViewHandle _nativeHandle;
    WebView2EnvironmentCache.Lease? _environmentLease;
    bool _disposed;
    readonly int _uiThreadId = Environment.CurrentManagedThreadId;
    readonly Dictionary<string, WebResourceHandler> _resourceHandlers = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _filteredSchemes = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentQueue<Action> _uiQueue = new();
    readonly CancellationTokenSource _disposeCts = new();

    internal Win32WebViewInstance(Win32Window hostWindow, bool preferComposition, WebViewCreationOptions options, IWebViewEvents events)
    {
        _hostWindow = hostWindow;
        _preferComposition = preferComposition;
        _options = options;
        _events = events;

        if (!_preferComposition)
            EnsureWindowedHostHwnd();
    }

    void EnsureWindowedHostHwnd()
    {
        if (_hostHwnd != IntPtr.Zero) return;
        IntPtr hInstance = WebView2Com.GetModuleHandleW(null);
        fixed (char* cls = "STATIC")
        fixed (char* empty = "")
        {
            _hostHwnd = WebView2Com.CreateWindowExW(
                0, cls, empty, WS_CHILD | WS_CLIPSIBLINGS | WS_CLIPCHILDREN,
                0, 0, 1, 1, HWND_MESSAGE, IntPtr.Zero, hInstance, IntPtr.Zero);
        }
        if (_hostHwnd == IntPtr.Zero)
            throw new WebViewInitializationException(WebViewFailureReason.InternalError,
                $"Failed to create WebView2 host HWND (Win32 error {Marshal.GetLastWin32Error()}).");

        s_byHwnd[_hostHwnd] = this;
        _prevWndProc = WebView2Com.SetWndProc(_hostHwnd, s_wndProcPtr);
        _nativeHandle = new NativeViewHandle(_hostHwnd);
    }

    public override NativeViewHandle NativeHandle => _nativeHandle;
    public override string NativePostMessageExpression => "window.chrome.webview.postMessage";

    internal async Task InitializeAsync(IntPtr createEnvFn, CancellationToken ct)
    {
        // 1. 按 UserDataFolder 共享环境，调用与后续控制器创建仍保持 UI STA 线程亲和
        string? userDataFolder = WebView2EnvironmentCache.NormalizeUserDataFolder(_options.ProfileDirectory);
        // Custom schemes are environment options: WebView2 only serves a registered scheme through WebResourceRequested.
        var customSchemes = new List<CustomSchemeRegistration>(_options.CustomSchemes);
        WebView2EnvironmentCache.Lease environmentLease = await Win32WebViewBackend.s_environmentCache.AcquireAsync(
            userDataFolder,
            () => CreateEnvironmentAsync(createEnvFn, userDataFolder, customSchemes),
            ct,
            WebView2EnvironmentOptions.Signature(customSchemes));
        if (!TryAdoptEnvironmentLease(environmentLease, _disposed, ct, out _environment))
        {
            throw new OperationCanceledException("WebView2 instance was disposed during initialization.");
        }

        _environmentLease = environmentLease;

        // 2. 优先创建 DirectComposition 合成控制器（design/60 D103）；不可用时回退传统窗口化控制器
        bool initializedComposition = false;
        if (_preferComposition && _hostWindow is not null && !_hostWindow.IsClosed && _hostWindow.Handle != IntPtr.Zero)
        {
            initializedComposition = await TryInitializeCompositionControllerAsync(ct);
        }

        if (!initializedComposition)
        {
            EnsureWindowedHostHwnd();
            await InitializeWindowedControllerAsync(ct);
        }

        // 3. 获取 ICoreWebView2 与可选 ICoreWebView2Controller2 / Controller3
        _webView = GetCoreWebView2(_controller);

        if (WebView2Com.QueryInterface(_controller, WebView2Guids.ICoreWebView2Controller2, out IntPtr ctrl2) >= 0)
            _controller2 = ctrl2;
        if (WebView2Com.QueryInterface(_controller, WebView2Guids.ICoreWebView2Controller3, out IntPtr ctrl3) >= 0)
            _controller3 = ctrl3;

        ApplySettingsAndWireEvents();
    }

    async Task<bool> TryInitializeCompositionControllerAsync(CancellationToken ct)
    {
        if (_hostWindow is null || _hostWindow.IsClosed || _hostWindow.Handle == IntPtr.Zero)
            return false;

        if (WebView2Com.QueryInterface(_environment, WebView2Guids.ICoreWebView2Environment3, out IntPtr env3) < 0 || env3 == IntPtr.Zero)
            return false;
        _environment3 = env3;

        IntPtr parentHwnd = _hostWindow.Handle;
        var compTcs = new TaskCompletionSource<IntPtr>();
        var compCb = WebView2ComCallback.CreateCompletedHandler(WebView2Guids.CreateCompositionControllerCompletedHandler, (hr, compPtr) =>
        {
            if (hr < 0 || compPtr == IntPtr.Zero)
            {
                compTcs.TrySetResult(IntPtr.Zero);
                return;
            }
            WebView2Com.AddRef(compPtr);
            if (_disposed || !compTcs.TrySetResult(compPtr))
                CloseCompositionController(compPtr);
        });

        int callHr;
        try
        {
            callHr = CreateCompositionController(parentHwnd, compCb.ComPointer);
        }
        finally
        {
            compCb.ReleaseManagedRef();
        }

        if (callHr < 0)
        {
            compTcs.TrySetResult(IntPtr.Zero);
        }

        IntPtr compController;
        using (ct.Register(static s => ((TaskCompletionSource<IntPtr>)s!).TrySetCanceled(), compTcs))
            compController = await compTcs.Task;

        if (compController == IntPtr.Zero)
        {
            WebView2Com.Release(_environment3);
            _environment3 = IntPtr.Zero;
            return false;
        }

        if (_disposed)
        {
            CloseCompositionController(compController);
            return false;
        }

        // ICoreWebView2CompositionController 直接继承 IUnknown，须通过 QI 取得 ICoreWebView2Controller
        if (WebView2Com.QueryInterface(compController, WebView2Guids.ICoreWebView2Controller, out IntPtr ctrl) < 0 || ctrl == IntPtr.Zero)
        {
            CloseCompositionController(compController);
            WebView2Com.Release(_environment3);
            _environment3 = IntPtr.Zero;
            return false;
        }

        _compositionController = compController;
        _controller = ctrl;
        if (WebView2Com.QueryInterface(compController, WebView2Guids.ICoreWebView2CompositionController3, out IntPtr comp3) >= 0)
            _compositionController3 = comp3;

        _isCompositionMode = true;
        _compositionToken = new IntPtr(Interlocked.Increment(ref s_nextCompositionToken));
        _nativeHandle = new NativeViewHandle(_compositionToken, "dcomp");
        if (_hostWindow.GetFeature<NativeViewHostManager>() is Win32NativeViewHostManager hostManager)
            hostManager.Register(this);

        return true;
    }

    int CreateCompositionController(IntPtr parentHwnd, IntPtr completionHandler)
    {
        bool needsOptions = _options.IsIncognito || _options.DefaultBackgroundColor.HasValue;
        if (needsOptions)
        {
            int env10Hr = WebView2Com.QueryInterface(_environment, WebView2Guids.ICoreWebView2Environment10, out IntPtr environment10);
            if (env10Hr < 0 || environment10 == IntPtr.Zero)
            {
                WebView2Com.Release(environment10);
                if (_options.IsIncognito)
                    throw new WebViewInitializationException(WebViewFailureReason.InternalError,
                        "The installed WebView2 Runtime does not support InPrivate profiles. Update it to version 1.0.1210.39 or later.");
            }
            else
            {
                IntPtr controllerOptions = IntPtr.Zero;
                try
                {
                    var createOptions = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
                        WebView2Com.GetVtableSlot(environment10, WebView2VtableSlots.Env10_CreateCoreWebView2ControllerOptions);
                    int optionsHr = createOptions(environment10, &controllerOptions);
                    if (optionsHr < 0 || controllerOptions == IntPtr.Zero)
                    {
                        if (_options.IsIncognito)
                            throw new WebViewInitializationException(WebViewFailureReason.InternalError,
                                $"CreateCoreWebView2ControllerOptions failed: 0x{optionsHr:X8}.");
                    }
                    else
                    {
                        if (_options.IsIncognito)
                        {
                            var setPrivateMode = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)
                                WebView2Com.GetVtableSlot(controllerOptions, WebView2VtableSlots.ControllerOptions_put_IsInPrivateModeEnabled);
                            int privateModeHr = setPrivateMode(controllerOptions, 1);
                            if (privateModeHr < 0)
                                throw new WebViewInitializationException(WebViewFailureReason.InternalError,
                                    $"Enabling the WebView2 InPrivate profile failed: 0x{privateModeHr:X8}.");
                        }

                        if (_options.DefaultBackgroundColor is { } initialBg
                            && WebView2Com.QueryInterface(controllerOptions, WebView2Guids.ICoreWebView2ControllerOptions3, out IntPtr options3) >= 0
                            && options3 != IntPtr.Zero)
                        {
                            try
                            {
                                var color = ToWebView2Color(initialBg, allowTransparent: true);
                                var putBg = (delegate* unmanaged[Stdcall]<IntPtr, COREWEBVIEW2_COLOR, int>)
                                    WebView2Com.GetVtableSlot(options3, WebView2VtableSlots.ControllerOptions3_put_DefaultBackgroundColor);
                                _ = putBg(options3, color);
                            }
                            finally
                            {
                                WebView2Com.Release(options3);
                            }
                        }

                        var createWithOptions = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, int>)
                            WebView2Com.GetVtableSlot(environment10, WebView2VtableSlots.Env10_CreateCoreWebView2CompositionControllerWithOptions);
                        return createWithOptions(environment10, parentHwnd, controllerOptions, completionHandler);
                    }
                }
                finally
                {
                    WebView2Com.Release(controllerOptions);
                    WebView2Com.Release(environment10);
                }
            }
        }

        var createComp = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)
            WebView2Com.GetVtableSlot(_environment3, WebView2VtableSlots.Env3_CreateCoreWebView2CompositionController);
        return createComp(_environment3, parentHwnd, completionHandler);
    }

    async Task InitializeWindowedControllerAsync(CancellationToken ct)
    {
        var ctrlTcs = new TaskCompletionSource<IntPtr>();
        var ctrlCb = WebView2ComCallback.CreateCompletedHandler(WebView2Guids.CreateControllerCompletedHandler, (hr, ctrlPtr) =>
        {
            if (hr < 0 || ctrlPtr == IntPtr.Zero)
            {
                ctrlTcs.TrySetException(new WebViewInitializationException(WebViewFailureReason.InternalError, $"CreateCoreWebView2Controller failed: 0x{hr:X8}"));
                return;
            }
            WebView2Com.AddRef(ctrlPtr);
            if (_disposed || !ctrlTcs.TrySetResult(ctrlPtr))
            {
                CloseController(ctrlPtr);
            }
        });

        int ctrlHr = 0;
        try
        {
            ctrlHr = CreateController(ctrlCb.ComPointer);
        }
        finally
        {
            ctrlCb.ReleaseManagedRef();
        }

        WebViewInitializationException? controllerCallError = null;
        if (ctrlHr < 0)
        {
            controllerCallError = new WebViewInitializationException(WebViewFailureReason.InternalError,
                $"CreateCoreWebView2Controller returned 0x{ctrlHr:X8}.");
            ctrlTcs.TrySetException(controllerCallError);
        }

        using (ct.Register(static s => ((TaskCompletionSource<IntPtr>)s!).TrySetCanceled(), ctrlTcs))
            _controller = await ctrlTcs.Task;

        if (controllerCallError is not null)
        {
            CloseController(_controller);
            _controller = IntPtr.Zero;
            throw controllerCallError;
        }
    }

    static void CloseCompositionController(IntPtr compController)
    {
        if (compController == IntPtr.Zero) return;
        var putTarget = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)
            WebView2Com.GetVtableSlot(compController, WebView2VtableSlots.CompositionController_put_RootVisualTarget);
        _ = putTarget(compController, IntPtr.Zero);
        if (WebView2Com.QueryInterface(compController, WebView2Guids.ICoreWebView2Controller, out IntPtr ctrl) >= 0 && ctrl != IntPtr.Zero)
            CloseController(ctrl);
        WebView2Com.Release(compController);
    }

    internal static bool TryAdoptEnvironmentLease(
        WebView2EnvironmentCache.Lease environmentLease,
        bool isDisposed,
        CancellationToken cancellationToken,
        out IntPtr environment)
    {
        if (isDisposed || cancellationToken.IsCancellationRequested)
        {
            environmentLease.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            environment = IntPtr.Zero;
            return false;
        }

        environment = environmentLease.Environment;
        return true;
    }

    int CreateController(IntPtr completionHandler)
    {
        if (!_options.IsIncognito)
        {
            var createController = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)
                WebView2Com.GetVtableSlot(_environment, WebView2VtableSlots.Env_CreateCoreWebView2Controller);
            return createController(_environment, _hostHwnd, completionHandler);
        }

        int environment10Hr = WebView2Com.QueryInterface(
            _environment,
            WebView2Guids.ICoreWebView2Environment10,
            out IntPtr environment10);
        if (environment10Hr < 0 || environment10 == IntPtr.Zero)
        {
            WebView2Com.Release(environment10);
            throw new WebViewInitializationException(WebViewFailureReason.InternalError,
                "The installed WebView2 Runtime does not support InPrivate profiles. Update it to version 1.0.1210.39 or later.");
        }

        IntPtr controllerOptions = IntPtr.Zero;
        try
        {
            var createOptions = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
                WebView2Com.GetVtableSlot(environment10, WebView2VtableSlots.Env10_CreateCoreWebView2ControllerOptions);
            int optionsHr = createOptions(environment10, &controllerOptions);
            if (optionsHr < 0 || controllerOptions == IntPtr.Zero)
                throw new WebViewInitializationException(WebViewFailureReason.InternalError,
                    $"CreateCoreWebView2ControllerOptions failed: 0x{optionsHr:X8}.");

            var setPrivateMode = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)
                WebView2Com.GetVtableSlot(controllerOptions, WebView2VtableSlots.ControllerOptions_put_IsInPrivateModeEnabled);
            int privateModeHr = setPrivateMode(controllerOptions, 1);
            if (privateModeHr < 0)
                throw new WebViewInitializationException(WebViewFailureReason.InternalError,
                    $"Enabling the WebView2 InPrivate profile failed: 0x{privateModeHr:X8}.");

            var createController = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, int>)
                WebView2Com.GetVtableSlot(environment10, WebView2VtableSlots.Env10_CreateCoreWebView2ControllerWithOptions);
            return createController(environment10, _hostHwnd, controllerOptions, completionHandler);
        }
        finally
        {
            WebView2Com.Release(controllerOptions);
            WebView2Com.Release(environment10);
        }
    }

    async Task<IntPtr> CreateEnvironmentAsync(IntPtr createEnvFn, string? userDataFolder, IReadOnlyList<CustomSchemeRegistration> customSchemes)
    {
        WebView2EnvironmentOptions? environmentOptions = WebView2EnvironmentOptions.Create(customSchemes);
        try
        {
            return await CreateEnvironmentAsync(createEnvFn, userDataFolder, environmentOptions?.ComPointer ?? IntPtr.Zero);
        }
        finally
        {
            // The runtime AddRefs the options if it keeps them; drop the creator's reference.
            environmentOptions?.Release();
        }
    }

    async Task<IntPtr> CreateEnvironmentAsync(IntPtr createEnvFn, string? userDataFolder, IntPtr environmentOptions)
    {
        var envTcs = new TaskCompletionSource<IntPtr>();
        var envCb = WebView2ComCallback.CreateCompletedHandler(WebView2Guids.CreateEnvironmentCompletedHandler, (hr, envPtr) =>
        {
            if (hr < 0 || envPtr == IntPtr.Zero)
            {
                envTcs.TrySetException(new WebViewInitializationException(WebViewFailureReason.InternalError, $"CreateWebView2Environment failed: 0x{hr:X8}"));
                return;
            }
            WebView2Com.AddRef(envPtr);
            if (!envTcs.TrySetResult(envPtr))
                WebView2Com.Release(envPtr);
        });

        int callHr;
        var createEnv = (delegate* unmanaged[Stdcall]<int, int, char*, IntPtr, IntPtr, int>)createEnvFn;
        fixed (char* userData = userDataFolder)
        {
            callHr = createEnv(1, 0, userDataFolder is null ? null : userData, environmentOptions, envCb.ComPointer);
        }
        envCb.ReleaseManagedRef();
        if (callHr < 0)
        {
            var exception = new WebViewInitializationException(WebViewFailureReason.InternalError,
                $"CreateWebViewEnvironmentWithOptionsInternal returned 0x{callHr:X8}.");
            if (!envTcs.TrySetException(exception) && envTcs.Task.Status == TaskStatus.RanToCompletion)
            {
                WebView2Com.Release(envTcs.Task.Result);
                throw exception;
            }
        }

        return await envTcs.Task;
    }

    static void CloseController(IntPtr controller)
    {
        var closeFn = (delegate* unmanaged[Stdcall]<IntPtr, int>)
            WebView2Com.GetVtableSlot(controller, WebView2VtableSlots.Controller_Close);
        closeFn(controller);
        WebView2Com.Release(controller);
    }

    static IntPtr GetCoreWebView2(IntPtr controller)
    {
        IntPtr wv = IntPtr.Zero;
        var getWv = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
            WebView2Com.GetVtableSlot(controller, WebView2VtableSlots.Controller_get_CoreWebView2);
        if (getWv(controller, &wv) < 0 || wv == IntPtr.Zero)
            throw new WebViewInitializationException(WebViewFailureReason.InternalError, "get_CoreWebView2 failed.");
        return wv;
    }

    internal static void ApplySettings(IntPtr webView, WebViewCreationOptions options)
    {
        if (webView == IntPtr.Zero) return;
        IntPtr settings = IntPtr.Zero;
        var getSettings = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
            WebView2Com.GetVtableSlot(webView, WebView2VtableSlots.WebView_get_Settings);
        if (getSettings(webView, &settings) >= 0 && settings != IntPtr.Zero)
        {
            try
            {
                ApplyCoreSettings(settings, options);
            }
            finally
            {
                WebView2Com.Release(settings);
            }
        }
    }

    internal static void ApplyCoreSettings(IntPtr settings, WebViewCreationOptions options)
    {
        var putScript = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)WebView2Com.GetVtableSlot(settings, WebView2VtableSlots.Settings_put_IsScriptEnabled);
        putScript(settings, options.AllowJavaScript ? 1 : 0);

        var putWebMsg = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)WebView2Com.GetVtableSlot(settings, WebView2VtableSlots.Settings_put_IsWebMessageEnabled);
        putWebMsg(settings, 1);

        var putDevTools = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)WebView2Com.GetVtableSlot(settings, WebView2VtableSlots.Settings_put_AreDevToolsEnabled);
        putDevTools(settings, options.EnableDevTools ? 1 : 0);

        if (!string.IsNullOrEmpty(options.UserAgent)
            && WebView2Com.QueryInterface(settings, WebView2Guids.ICoreWebView2Settings2, out IntPtr settings2) >= 0
            && settings2 != IntPtr.Zero)
        {
            try
            {
                var putUserAgent = (delegate* unmanaged[Stdcall]<IntPtr, char*, int>)WebView2Com.GetVtableSlot(settings2, WebView2VtableSlots.Settings2_put_UserAgent);
                fixed (char* uaPtr = options.UserAgent)
                {
                    putUserAgent(settings2, uaPtr);
                }
            }
            finally
            {
                WebView2Com.Release(settings2);
            }
        }
    }

    void ApplySettingsAndWireEvents()
    {
        ApplySettings(_webView, _options);

        if (_isCompositionMode)
        {
            if (_controller3 != IntPtr.Zero)
            {
                var putBoundsMode = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)
                    WebView2Com.GetVtableSlot(_controller3, WebView2VtableSlots.Controller3_put_BoundsMode);
                _ = putBoundsMode(_controller3, WebView2VtableSlots.BoundsMode_UseRawPixels);

                var putDetectScale = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)
                    WebView2Com.GetVtableSlot(_controller3, WebView2VtableSlots.Controller3_put_ShouldDetectMonitorScaleChanges);
                _ = putDetectScale(_controller3, 1);
            }

            // 在首次可见之前先应用初始底色，防止旧运行时未支持 ControllerOptions3 时出现初始白闪
            if (_options.DefaultBackgroundColor is { } initialBg)
                SetBackgroundColor(initialBg);

            // 合成模式初始保持不可见，待 SetLayout 拿到有效物理边界后再 put_IsVisible(1)
            var putVisible = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)WebView2Com.GetVtableSlot(_controller, WebView2VtableSlots.Controller_put_IsVisible);
            _ = putVisible(_controller, 0);

            RegisterEvent(_compositionController, WebView2VtableSlots.CompositionController_add_CursorChanged, WebView2Guids.CursorChangedHandler,
                (_, _) => RefreshCompositionCursor());

            RegisterEvent(_controller, WebView2VtableSlots.Controller_add_GotFocus, WebView2Guids.FocusChangedHandler,
                (_, _) => { if (!_disposed) _onFocusChanged?.Invoke(true); });

            RegisterEvent(_controller, WebView2VtableSlots.Controller_add_LostFocus, WebView2Guids.FocusChangedHandler,
                (_, _) => { if (!_disposed) _onFocusChanged?.Invoke(false); });

            RegisterEvent(_controller, WebView2VtableSlots.Controller_add_MoveFocusRequested, WebView2Guids.MoveFocusRequestedHandler, (_, argsPtr) =>
            {
                if (_disposed || argsPtr == IntPtr.Zero) return;
                int reason = 0;
                var getReason = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)
                    WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.MoveFocusArgs_get_Reason);
                if (getReason(argsPtr, &reason) < 0) return;
                if (reason is WebView2VtableSlots.MoveFocusReason_Next or WebView2VtableSlots.MoveFocusReason_Previous)
                {
                    var putHandled = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)
                        WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.MoveFocusArgs_put_Handled);
                    _ = putHandled(argsPtr, 1);
                    _onFocusExitRequested?.Invoke(reason == WebView2VtableSlots.MoveFocusReason_Next);
                }
            });
        }
        else
        {
            // 设为可见并同步宿主 HWND 客户区大小
            var putVisible = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)WebView2Com.GetVtableSlot(_controller, WebView2VtableSlots.Controller_put_IsVisible);
            putVisible(_controller, 1);
            SyncControllerBounds();
        }

        // NavigationStarting
        RegisterEvent(_webView, WebView2VtableSlots.WebView_add_NavigationStarting, WebView2Guids.NavigationStartingHandler, (_, argsPtr) =>
        {
            if (_disposed || argsPtr == IntPtr.Zero) return;
            IntPtr uriPtr = IntPtr.Zero;
            var getUri = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.NavStartingArgs_get_Uri);
            if (getUri(argsPtr, &uriPtr) < 0) return;
            string url = WebView2Com.TakeCoTaskMemString(uriPtr);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;

            int isUser = 0, isRedirect = 0;
            var getUser = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.NavStartingArgs_get_IsUserInitiated);
            getUser(argsPtr, &isUser);
            var getRedir = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.NavStartingArgs_get_IsRedirected);
            getRedir(argsPtr, &isRedirect);

            var e = new WebNavigationStartingEventArgs(uri, isMainFrame: true, isUserInitiated: isUser != 0, isRedirect: isRedirect != 0);
            _events.OnNavigationStarting(e);
            if (e.Cancel)
            {
                var putCancel = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.NavStartingArgs_put_Cancel);
                putCancel(argsPtr, 1);
            }
        });

        // NavigationCompleted
        RegisterEvent(_webView, WebView2VtableSlots.WebView_add_NavigationCompleted, WebView2Guids.NavigationCompletedHandler, (_, argsPtr) =>
        {
            if (_disposed || argsPtr == IntPtr.Zero) return;
            int success = 0;
            var getOk = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.NavCompletedArgs_get_IsSuccess);
            getOk(argsPtr, &success);
            int? platformErrorCode = null;
            if (success == 0)
            {
                int webErrorStatus = 0;
                var getErrorStatus = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.NavCompletedArgs_get_WebErrorStatus);
                if (getErrorStatus(argsPtr, &webErrorStatus) >= 0)
                    platformErrorCode = webErrorStatus;
            }
            int? httpStatusCode = null;
            if (WebView2Com.QueryInterface(argsPtr, WebView2Guids.ICoreWebView2NavigationCompletedEventArgs2, out IntPtr args2) >= 0
                && args2 != IntPtr.Zero)
            {
                try
                {
                    int statusCode = 0;
                    var getStatusCode = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)WebView2Com.GetVtableSlot(
                        args2,
                        WebView2VtableSlots.NavCompletedArgs2_get_HttpStatusCode);
                    if (getStatusCode(args2, &statusCode) >= 0 && statusCode > 0)
                        httpStatusCode = statusCode;
                }
                finally
                {
                    WebView2Com.Release(args2);
                }
            }

            IntPtr srcPtr = IntPtr.Zero;
            var getSource = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_get_Source);
            getSource(_webView, &srcPtr);
            string url = WebView2Com.TakeCoTaskMemString(srcPtr);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) uri = new Uri("about:blank");

            int canBack = 0, canFwd = 0;
            var getBack = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_get_CanGoBack);
            getBack(_webView, &canBack);
            var getFwd = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_get_CanGoForward);
            getFwd(_webView, &canFwd);
            _events.OnHistoryStateChanged(canBack != 0, canFwd != 0);
            _events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(
                uri,
                success != 0,
                httpStatusCode,
                platformErrorCode: platformErrorCode));
        });

        // WebMessageReceived
        RegisterEvent(_webView, WebView2VtableSlots.WebView_add_WebMessageReceived, WebView2Guids.WebMessageReceivedHandler, (_, argsPtr) =>
        {
            if (_disposed || argsPtr == IntPtr.Zero) return;
            IntPtr msgPtr = IntPtr.Zero, srcPtr = IntPtr.Zero;
            var tryGetMsg = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.WebMessageArgs_TryGetWebMessageAsString);
            if (tryGetMsg(argsPtr, &msgPtr) < 0) return;
            var getSrc = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.WebMessageArgs_get_Source);
            getSrc(argsPtr, &srcPtr);
            // IWebViewEvents.OnWebMessageReceived 的第二个参数约定是 origin，
            // 而 WebView2 的 Source 是完整文档 URL；统一规范化后再交给宿主。
            string message = WebView2Com.TakeCoTaskMemString(msgPtr);
            string sourceOrigin = WebViewBridgeProtocol.NormalizeOrigin(WebView2Com.TakeCoTaskMemString(srcPtr));
            _events.OnWebMessageReceived(message, sourceOrigin);
        });

        // DocumentTitleChanged
        RegisterEvent(_webView, WebView2VtableSlots.WebView_add_DocumentTitleChanged, WebView2Guids.DocumentTitleChangedHandler, (_, _) =>
        {
            if (_disposed) return;
            IntPtr titlePtr = IntPtr.Zero;
            var getTitle = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_get_DocumentTitle);
            if (getTitle(_webView, &titlePtr) >= 0)
                _events.OnTitleChanged(WebView2Com.TakeCoTaskMemString(titlePtr));
        });

        // NewWindowRequested
        RegisterEvent(_webView, WebView2VtableSlots.WebView_add_NewWindowRequested, WebView2Guids.NewWindowRequestedHandler, (_, argsPtr) =>
        {
            if (_disposed || argsPtr == IntPtr.Zero) return;
            IntPtr uriPtr = IntPtr.Zero;
            var getUri = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.NewWindowArgs_get_Uri);
            if (getUri(argsPtr, &uriPtr) < 0) return;
            string url = WebView2Com.TakeCoTaskMemString(uriPtr);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;

            int isUser = 0;
            var getUser = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.NewWindowArgs_get_IsUserInitiated);
            getUser(argsPtr, &isUser);

            var e = new WebNewWindowRequestedEventArgs(uri, isUser != 0);
            _events.OnNewWindowRequested(e);
            if (e.Handled)
            {
                var putHandled = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.NewWindowArgs_put_Handled);
                putHandled(argsPtr, 1);
            }
        });

        // ProcessFailed
        RegisterEvent(_webView, WebView2VtableSlots.WebView_add_ProcessFailed, WebView2Guids.ProcessFailedHandler, (_, argsPtr) =>
        {
            if (_disposed || argsPtr == IntPtr.Zero) return;
            int kind = 0;
            var getKind = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.ProcessFailedArgs_get_ProcessFailedKind);
            getKind(argsPtr, &kind);
            _events.OnProcessTerminated(kind == 0 || kind == 1 ? WebProcessTerminationKind.Crashed : WebProcessTerminationKind.Unknown);
        });

        // WebResourceRequested: serves registered custom schemes through WebResourceHandler.
        RegisterEvent(_webView, WebView2VtableSlots.WebView_add_WebResourceRequested, WebView2Guids.WebResourceRequestedHandler,
            (_, argsPtr) => OnWebResourceRequested(argsPtr));
        foreach (var scheme in _resourceHandlers.Keys)
            AddResourceFilter(scheme);
    }

    public override void RegisterResourceHandler(string scheme, WebResourceHandler handler)
    {
        if (_disposed || string.IsNullOrEmpty(scheme) || handler is null) return;
        _resourceHandlers[scheme] = handler;
        if (_webView != IntPtr.Zero) AddResourceFilter(scheme);
    }

    void AddResourceFilter(string scheme)
    {
        if (!_filteredSchemes.Add(scheme)) return;
        var addFilter = (delegate* unmanaged[Stdcall]<IntPtr, char*, int, int>)
            WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_AddWebResourceRequestedFilter);
        int hr;
        fixed (char* pattern = scheme + ":*")
            hr = addFilter(_webView, pattern, WebView2VtableSlots.WebResourceContext_All);
        if (hr < 0) _filteredSchemes.Remove(scheme);
    }

    void OnWebResourceRequested(IntPtr argsPtr)
    {
        if (_disposed || argsPtr == IntPtr.Zero || _environment == IntPtr.Zero) return;

        IntPtr request = IntPtr.Zero;
        var getRequest = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
            WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.WebResourceRequestedArgs_get_Request);
        if (getRequest(argsPtr, &request) < 0 || request == IntPtr.Zero) return;
        string url, method;
        List<KeyValuePair<string, string>>? headers;
        System.IO.Stream? content;
        long? contentLength;
        try
        {
            IntPtr uriPtr = IntPtr.Zero, methodPtr = IntPtr.Zero;
            var getUri = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
                WebView2Com.GetVtableSlot(request, WebView2VtableSlots.WebResourceRequest_get_Uri);
            if (getUri(request, &uriPtr) < 0) return;
            url = WebView2Com.TakeCoTaskMemString(uriPtr);
            var getMethod = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
                WebView2Com.GetVtableSlot(request, WebView2VtableSlots.WebResourceRequest_get_Method);
            method = getMethod(request, &methodPtr) >= 0 ? WebView2Com.TakeCoTaskMemString(methodPtr) : "GET";
            headers = WebView2RequestHeaders.ReadEntries(request);
            (content, contentLength) = WebView2RequestBody.Read(request);
        }
        finally
        {
            WebView2Com.Release(request);
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !_resourceHandlers.TryGetValue(uri.Scheme, out var handler))
            return;

        int context = WebView2VtableSlots.WebResourceContext_All;
        var getContext = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)
            WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.WebResourceRequestedArgs_get_ResourceContext);
        getContext(argsPtr, &context);

        CancellationToken ct = _disposeCts.Token;
        Task<WebResourceResponse?> pending;
        try
        {
            // DOCUMENT also covers iframes; it is the closest WebView2 gives to "main frame" here.
            var resourceRequest = new WebResourceRequest(
                uri,
                method,
                headers,
                isMainFrame: context == WebView2VtableSlots.WebResourceContext_Document,
                content: content,
                contentLength: contentLength);
            pending = handler.HandleAsync(resourceRequest, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ArgumentException)
        {
            RespondToResourceRequest(argsPtr, WebView2ResourceResponse.StreamingResolution.Error(400), ct);
            return;
        }
        catch
        {
            RespondToResourceRequest(argsPtr, WebView2ResourceResponse.StreamingResolution.Error(500), ct);
            return;
        }

        if (pending.IsCompleted)
        {
            var resolved = WebView2ResourceResponse.ResolveCompletedForStreaming(pending, ct);
            RespondToResourceRequest(argsPtr, resolved, ct);
            return;
        }

        // The handler is still running: hold the request open with a deferral and answer on the UI thread later.
        IntPtr deferral = IntPtr.Zero;
        var getDeferral = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
            WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.WebResourceRequestedArgs_GetDeferral);
        if (getDeferral(argsPtr, &deferral) < 0 || deferral == IntPtr.Zero)
        {
            // If we cannot take a deferral, ensure any late response from the still-running task is disposed.
            _ = DisposeLateResponseAsync(pending);
            RespondToResourceRequest(argsPtr, WebView2ResourceResponse.StreamingResolution.Error(500), ct);
            return;
        }
        WebView2Com.AddRef(argsPtr);
        _ = CompleteDeferredResourceAsync(pending, argsPtr, deferral, ct);
    }

    static async Task DisposeLateResponseAsync(Task<WebResourceResponse?> pending)
    {
        try
        {
            var late = await pending.ConfigureAwait(false);
            late?.Dispose();
        }
        catch { }
    }

    async Task CompleteDeferredResourceAsync(Task<WebResourceResponse?> pending, IntPtr argsPtr, IntPtr deferral, CancellationToken ct)
    {
        var resolved = await WebView2ResourceResponse.ResolveForStreamingAsync(pending, ct).ConfigureAwait(false);

        PostToUi(() =>
        {
            try
            {
                if (!resolved.IsCancelled && !_disposed && !ct.IsCancellationRequested && Environment.CurrentManagedThreadId == _uiThreadId)
                    RespondToResourceRequest(argsPtr, resolved, ct);
                else
                    resolved.DisposeResponse();
                var complete = (delegate* unmanaged[Stdcall]<IntPtr, int>)
                    WebView2Com.GetVtableSlot(deferral, WebView2VtableSlots.Deferral_Complete);
                complete(deferral);
            }
            catch
            {
                resolved.DisposeResponse();
            }
            finally
            {
                WebView2Com.Release(deferral);
                WebView2Com.Release(argsPtr);
            }
        });
    }

    void RespondToResourceRequest(IntPtr argsPtr, in WebView2ResourceResponse.StreamingResolution resolution, CancellationToken ct)
    {
        if (resolution.IsCancelled || _disposed || ct.IsCancellationRequested || _environment == IntPtr.Zero)
        {
            resolution.DisposeResponse();
            return;
        }

        IntPtr stream;
        if (resolution.Response is { } response)
        {
            // Managed COM IStream takes ownership of `response` and disposes it once when COM refcount reaches 0.
            var managedStream = new WebView2ManagedIStream(response, ct);
            stream = managedStream.ComPointer;
        }
        else
        {
            stream = WebView2Com.SHCreateMemStream(null, 0);
        }
        if (stream == IntPtr.Zero) return;

        IntPtr webResponse = IntPtr.Zero;
        try
        {
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, char*, char*, IntPtr*, int>)
                WebView2Com.GetVtableSlot(_environment, WebView2VtableSlots.Env_CreateWebResourceResponse);
            int hr;
            fixed (char* reason = resolution.ReasonPhrase)
            fixed (char* headers = resolution.Headers)
                hr = create(_environment, stream, resolution.StatusCode, reason, headers, &webResponse);
            if (hr < 0 || webResponse == IntPtr.Zero) return;
            var putResponse = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)
                WebView2Com.GetVtableSlot(argsPtr, WebView2VtableSlots.WebResourceRequestedArgs_put_Response);
            putResponse(argsPtr, webResponse);
        }
        finally
        {
            WebView2Com.Release(webResponse);
            WebView2Com.Release(stream);
        }
    }

    void PostToUi(Action action)
    {
        if (_isCompositionMode)
        {
            if (_disposed || _hostWindow is null || _hostWindow.IsClosed)
            {
                try { action(); } catch { }
                return;
            }
            _hostWindow.Platform.Dispatcher.Post(action);
            return;
        }

        _uiQueue.Enqueue(action);
        IntPtr hwnd = _hostHwnd;
        // After disposal (or if posting fails) the window is gone; run inline so COM references are still released.
        if (_disposed || hwnd == IntPtr.Zero || WebView2Com.PostMessageW(hwnd, WM_RUN_QUEUED, IntPtr.Zero, IntPtr.Zero) == 0)
            DrainUiQueue();
    }

    void DrainUiQueue()
    {
        while (_uiQueue.TryDequeue(out var action))
        {
            try { action(); } catch { }
        }
    }

    void RegisterEvent(IntPtr targetCom, int addSlot, Guid handlerIid, Action<IntPtr, IntPtr> callback)
    {
        var handler = WebView2ComCallback.CreateEventHandler(handlerIid, callback);
        EventRegistrationToken token = default;
        var addFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, EventRegistrationToken*, int>)WebView2Com.GetVtableSlot(targetCom, addSlot);
        int hr = addFn(targetCom, handler.ComPointer, &token);
        if (hr >= 0)
            _eventHandlers.Add((targetCom, addSlot + 1, token, handler));
        else
            handler.ReleaseManagedRef();
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
#endif
    static IntPtr HostWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (s_byHwnd.TryGetValue(hwnd, out var inst))
            {
                IntPtr prev = inst._prevWndProc;
                if (msg == WM_NCDESTROY)
                {
                    s_byHwnd.TryRemove(hwnd, out _);
                }
                else if (!inst._disposed)
                {
                    if (msg == WM_SIZE)
                    {
                        inst.SyncControllerBounds();
                    }
                    else if (msg == WM_RUN_QUEUED)
                    {
                        inst.DrainUiQueue();
                        return IntPtr.Zero;
                    }
                    else if (msg == WM_SETFOCUS && inst._controller != IntPtr.Zero)
                    {
                        var moveFocus = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)
                            WebView2Com.GetVtableSlot(inst._controller, WebView2VtableSlots.Controller_MoveFocus);
                        moveFocus(inst._controller, 0);
                    }
                }
                if (prev != IntPtr.Zero)
                    return WebView2Com.CallWindowProcW(prev, hwnd, msg, wParam, lParam);
            }
        }
        catch { }
        return WebView2Com.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    void SyncControllerBounds()
    {
        if (_controller == IntPtr.Zero || _hostHwnd == IntPtr.Zero) return;
        RECT rc;
        if (WebView2Com.GetClientRect(_hostHwnd, &rc) != 0)
        {
            var putBounds = (delegate* unmanaged[Stdcall]<IntPtr, RECT, int>)
                WebView2Com.GetVtableSlot(_controller, WebView2VtableSlots.Controller_put_Bounds);
            putBounds(_controller, rc);
        }
    }

    public override void Navigate(Uri uri)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        if (!_isCompositionMode) SyncControllerBounds();
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, char*, int>)WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_Navigate);
        fixed (char* p = uri.AbsoluteUri) fn(_webView, p);
    }

    public override void LoadHtml(string html, Uri? baseUri)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        if (!_isCompositionMode) SyncControllerBounds();
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, char*, int>)WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_NavigateToString);
        fixed (char* p = html) fn(_webView, p);
    }

    public override void GoBack()
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_GoBack);
        fn(_webView);
    }

    public override void GoForward()
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_GoForward);
        fn(_webView);
    }

    public override void Reload()
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_Reload);
        fn(_webView);
    }

    public override void Stop()
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_Stop);
        fn(_webView);
    }

    public override void SetZoomFactor(double zoom)
    {
        if (_disposed || _controller == IntPtr.Zero) return;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, double, int>)WebView2Com.GetVtableSlot(_controller, WebView2VtableSlots.Controller_put_ZoomFactor);
        fn(_controller, zoom);
    }

    public override void SetBackgroundColor(Color color)
    {
        if (_disposed || _controller2 == IntPtr.Zero) return;
        var c = ToWebView2Color(color, allowTransparent: _isCompositionMode);
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, COREWEBVIEW2_COLOR, int>)WebView2Com.GetVtableSlot(_controller2, WebView2VtableSlots.Controller2_put_DefaultBackgroundColor);
        fn(_controller2, c);
    }

    public override void AddPreloadScript(string script)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr, int>)
            WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_AddScriptToExecuteOnDocumentCreated);
        fixed (char* p = script) fn(_webView, p, IntPtr.Zero);
    }

    public override Task<WebScriptResult> EvaluateScriptAsync(string script, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<WebScriptResult>(ct);
        if (_disposed || _webView == IntPtr.Zero)
            return Task.FromResult(WebScriptResult.Fail("WebView2 instance has been disposed."));

        var tcs = new TaskCompletionSource<WebScriptResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cb = WebView2ComCallback.CreateCompletedHandler(WebView2Guids.ExecuteScriptCompletedHandler, (hr, resultPtr) =>
        {
            if (hr < 0) tcs.TrySetResult(WebScriptResult.Fail($"ExecuteScript failed: 0x{hr:X8}"));
            else tcs.TrySetResult(WebScriptResult.Ok(resultPtr == IntPtr.Zero ? "null" : (Marshal.PtrToStringUni(resultPtr) ?? "null")));
        });

        var fn = (delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr, int>)
            WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_ExecuteScript);
        int callHr;
        fixed (char* p = script) callHr = fn(_webView, p, cb.ComPointer);
        cb.ReleaseManagedRef();
        if (callHr < 0)
            tcs.TrySetResult(WebScriptResult.Fail($"ExecuteScript invocation returned 0x{callHr:X8}."));

        return tcs.Task;
    }

    public override void PostWebMessage(string message)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        // 单向通知直接提交给 ICoreWebView2::ExecuteScript 且不注册完成回调（handler = null），
        // 避免每条消息分配 TaskCompletionSource、COM 回调对象与托管脚本字符串，同时完全保持页面消息边界（#259）。
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr, int>)
            WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_ExecuteScript);
        Span<char> stack = stackalloc char[512];
        if (WebViewBridgeProtocol.TryWriteDispatchCall(message, stack.Slice(0, stack.Length - 1), out int required))
        {
            stack[required] = '\0';
            fixed (char* p = stack) _ = fn(_webView, p, IntPtr.Zero);
            return;
        }

        char[] rented = System.Buffers.ArrayPool<char>.Shared.Rent(required + 1);
        try
        {
            int written = WebViewBridgeProtocol.WriteDispatchCall(message, required, rented);
            rented[written] = '\0';
            fixed (char* p = rented) _ = fn(_webView, p, IntPtr.Zero);
        }
        finally
        {
            System.Buffers.ArrayPool<char>.Shared.Return(rented);
        }
    }

    public override Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<Bitmap?>(ct);
        if (_disposed || _webView == IntPtr.Zero) return Task.FromResult<Bitmap?>(null);
        if (WebView2Com.CreateStreamOnHGlobal(IntPtr.Zero, 1, out IntPtr stream) < 0 || stream == IntPtr.Zero)
            return Task.FromResult<Bitmap?>(null);

        var tcs = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration ctr = ct.CanBeCanceled
            ? ct.Register(static s => ((TaskCompletionSource<Bitmap?>)s!).TrySetCanceled(), tcs)
            : default;

        IntPtr ownedStream = stream;
        void ReleaseOwnedStream()
        {
            IntPtr s = Interlocked.Exchange(ref ownedStream, IntPtr.Zero);
            if (s != IntPtr.Zero) WebView2Com.Release(s);
        }

        var cb = WebView2ComCallback.CreateCompletedHandler(WebView2Guids.CapturePreviewCompletedHandler, hr =>
        {
            byte[]? png = null;
            try
            {
                if (hr >= 0 && !tcs.Task.IsCompleted)
                {
                    IntPtr s = Volatile.Read(ref ownedStream);
                    if (s != IntPtr.Zero)
                        png = WebView2Com.ReadHGlobalStreamBytes(s);
                }
            }
            finally
            {
                ReleaseOwnedStream();
            }

            if (png is null || png.Length == 0)
            {
                ctr.Dispose();
                tcs.TrySetResult(null);
                return;
            }

            _ = Task.Run(() =>
            {
                Bitmap? bitmap = null;
                try { bitmap = PngCodec.Decode(png); }
                catch { }
                finally { ctr.Dispose(); }
                if (!tcs.TrySetResult(bitmap) && bitmap is not null)
                    bitmap.Dispose();
            });
        });

        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr, IntPtr, int>)
            WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_CapturePreview);
        int callHr = fn(_webView, 0, stream, cb.ComPointer);
        cb.ReleaseManagedRef();
        if (callHr < 0)
        {
            ReleaseOwnedStream();
            ctr.Dispose();
            tcs.TrySetResult(null);
        }
        return tcs.Task;
    }

    public override void OpenDevTools()
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)WebView2Com.GetVtableSlot(_webView, WebView2VtableSlots.WebView_OpenDevToolsWindow);
        fn(_webView);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _disposeCts.Cancel(); } catch { }
        // 合成模式下先从窗口宿主注销，确保槽位视觉树先摘除 RootVisualTarget 再释放 COM 对象
        if (_isCompositionMode && _hostWindow?.NativeViewHostOrNull is { } hostManager)
            hostManager.Unregister(this);
        // 先调用 remove_* 摘除全部事件回调，再安全释放托管侧引用计数（绝不在 COM 仍持有引用时强制 free）
        for (int i = 0; i < _eventHandlers.Count; i++)
        {
            var entry = _eventHandlers[i];
            if (entry.TargetCom != IntPtr.Zero)
            {
                var removeFn = (delegate* unmanaged[Stdcall]<IntPtr, EventRegistrationToken, int>)
                    WebView2Com.GetVtableSlot(entry.TargetCom, entry.RemoveSlot);
                removeFn(entry.TargetCom, entry.Token);
            }
            entry.Handler.ReleaseManagedRef();
        }
        _eventHandlers.Clear();
        if (_compositionController != IntPtr.Zero)
        {
            var putTarget = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)
                WebView2Com.GetVtableSlot(_compositionController, WebView2VtableSlots.CompositionController_put_RootVisualTarget);
            _ = putTarget(_compositionController, IntPtr.Zero);
        }
        if (_controller != IntPtr.Zero)
        {
            var closeFn = (delegate* unmanaged[Stdcall]<IntPtr, int>)WebView2Com.GetVtableSlot(_controller, WebView2VtableSlots.Controller_Close);
            closeFn(_controller);
        }
        WebView2Com.Release(_compositionController3); _compositionController3 = IntPtr.Zero;
        WebView2Com.Release(_compositionController); _compositionController = IntPtr.Zero;
        WebView2Com.Release(_controller3); _controller3 = IntPtr.Zero;
        WebView2Com.Release(_controller2); _controller2 = IntPtr.Zero;
        WebView2Com.Release(_webView); _webView = IntPtr.Zero;
        WebView2Com.Release(_controller); _controller = IntPtr.Zero;
        WebView2Com.Release(_environment3); _environment3 = IntPtr.Zero;
        _environmentLease?.Dispose(); _environmentLease = null; _environment = IntPtr.Zero;
        if (_hostHwnd != IntPtr.Zero)
        {
            if (_prevWndProc != IntPtr.Zero)
            {
                WebView2Com.SetWndProc(_hostHwnd, _prevWndProc);
                _prevWndProc = IntPtr.Zero;
            }
            s_byHwnd.TryRemove(_hostHwnd, out _);
            WebView2Com.DestroyWindow(_hostHwnd);
            _hostHwnd = IntPtr.Zero;
        }
        // Queued resource completions only release their COM references once disposed.
        DrainUiQueue();
        _resourceHandlers.Clear();
    }
}
