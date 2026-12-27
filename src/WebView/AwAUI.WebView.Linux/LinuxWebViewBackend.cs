using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Linux.Gtk;
using AwAUI.Linux.Gtk.Interop;
using AwAUI.Platform;
using AwAUI.Wayland;
using AwAUI.WebView.Linux.Interop;
using AwAUI.X11;

namespace AwAUI.WebView.Linux;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GError
{
    public uint Domain;
    public int Code;
    public byte* Message;
}

/// <summary>
/// Linux WebKit 后端（design/31 §4.3）：
/// 自动识别宿主窗口类型——
/// <list type="bullet">
/// <item><see cref="WaylandWindow"/>：通过 WPEPlatform 向原生 Wayland 子表面提交网页缓冲区；</item>
/// <item><see cref="GtkWindow"/>（Wayland 轻量 GTK 宿主壳 / GTK 宿主）：直接交付 <c>WebKitWebView</c> widget 指针；</item>
/// <item><see cref="X11Window"/>（纯 X11 宿主）：在 <c>X11Platform</c> 主循环注册 GLib 泵并通过 <c>XReparentWindow</c> 嵌入。</item>
/// </list>
/// </summary>
public sealed class LinuxWebViewBackend : WebViewBackend
{
    static readonly SemaphoreSlim s_wpePreparation = new(1, 1);

    /// <summary>
    /// 原生 Wayland 找不到系统 WPE 时，允许应用异步准备受信任的运行库及其子进程。
    /// 返回动态库的绝对路径，或返回 <see langword="null"/> 重新探测系统库。
    /// 默认不下载或安装任何内容。多个视图同时请求时串行准备，加载成功后复用。
    /// </summary>
    public Func<CancellationToken, Task<string?>>? PrepareWpeRuntimeAsync { get; init; }

    public override string Name => WebKitGtkNative.IsWpe ? "Linux WPE WebKit"
        : WebKitGtkNative.LoadedLibraryName is { } lib ? $"Linux WebKitGTK ({lib})" : "Linux WebKit";

    public override WebViewCapabilities Capabilities =>
        WebViewCapabilities.CustomSchemes
        | WebViewCapabilities.PreloadScripts
        | (WebKitGtkNative.IsWpe ? WebViewCapabilities.IncognitoProfile : WebViewCapabilities.DevTools)
        | WebViewCapabilities.SnapshotCapture
        | WebViewCapabilities.TransparentBackground
        | WebViewCapabilities.ProcessCrashRecovery
        | (WebKitGtkNative.SupportsUriSchemeRequestHeaders ? WebViewCapabilities.CustomSchemeRequestHeaders : WebViewCapabilities.None)
        | (WebKitGtkNative.SupportsUriSchemeRequestBody ? WebViewCapabilities.CustomSchemeRequestBody : WebViewCapabilities.None)
        | (WebKitGtkNative.SupportsUriSchemeStreamingResponse ? WebViewCapabilities.CustomSchemeStreamingResponse : WebViewCapabilities.None);

    internal enum LinuxHostKind
    {
        Unsupported,
        Wayland,
        Gtk,
        X11,
    }

    public override WebViewAvailabilityResult CheckAvailability(WindowImpl hostWindow)
    {
        if (hostWindow is null) throw new ArgumentNullException(nameof(hostWindow));

        LinuxHostKind hostKind;
        GtkApiVersion gtkVersion = default;
        bool isWindowClosed = false;
        bool hasWindowHandle = hostWindow.TryGetPlatformHandle() is not null;
        bool waylandHasSubcompositor = true;
        bool waylandOnOwningThread = true;

        switch (hostWindow)
        {
            case WaylandWindow waylandWindow:
                hostKind = LinuxHostKind.Wayland;
                isWindowClosed = waylandWindow.IsClosed;
                waylandHasSubcompositor = waylandWindow.HostPlatform.Subcompositor != IntPtr.Zero;
                waylandOnOwningThread = waylandWindow.HostPlatform.Dispatcher.CheckAccess() && !WpeDisplay.IsBoundToOtherThread();
                break;
            case GtkWindow gtkWindow:
                hostKind = LinuxHostKind.Gtk;
                gtkVersion = gtkWindow.ApiVersion;
                break;
            case X11Window:
                hostKind = LinuxHostKind.X11;
                gtkVersion = GtkApiVersion.Gtk3;
                break;
            default:
                hostKind = LinuxHostKind.Unsupported;
                break;
        }

        return EvaluateAvailability(
            isLinux: RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
            hasNativeHost: hostWindow.GetFeature<NativeViewHostManager>() is not null,
            hostKind: hostKind,
            gtkVersion: gtkVersion,
            isWindowClosed: isWindowClosed,
            hasWindowHandle: hasWindowHandle,
            windowTypeName: hostWindow.GetType().Name,
            waylandHasSubcompositor: waylandHasSubcompositor,
            waylandOnOwningThread: waylandOnOwningThread,
            hasWpePreparer: PrepareWpeRuntimeAsync is not null,
            hasConflictingPort: static v => WebKitGtkNative.HasConflictingPort(v),
            ensureWpeLoaded: static () => WebKitGtkNative.EnsureWpeLoaded(),
            ensureGtkLoaded: static v => WebKitGtkNative.EnsureLoaded(v),
            hasX11Gtk3Symbols: static () => WebKitGtkNative.HasX11Gtk3Symbols,
            getWpeLoadError: static () => WebKitGtkNative.WpeLoadError,
            backend: this,
            isWpeLibraryUnlatched: static () => WebKitGtkNative.LoadedLibraryName is null);
    }

    internal static WebViewAvailabilityResult EvaluateAvailability(
        bool isLinux,
        bool hasNativeHost,
        LinuxHostKind hostKind,
        GtkApiVersion gtkVersion,
        bool isWindowClosed,
        bool hasWindowHandle,
        string windowTypeName,
        bool waylandHasSubcompositor,
        bool waylandOnOwningThread,
        bool hasWpePreparer,
        Func<GtkApiVersion?, bool> hasConflictingPort,
        Func<bool> ensureWpeLoaded,
        Func<GtkApiVersion, bool> ensureGtkLoaded,
        Func<bool> hasX11Gtk3Symbols,
        Func<string?> getWpeLoadError,
        WebViewBackend backend,
        Func<bool>? isWpeLibraryUnlatched = null)
    {
        if (!isLinux)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.LibraryLoadFailed,
                "LinuxWebViewBackend can only run on Linux.",
                backend);
        }

        if (!hasNativeHost)
        {
            return WebViewAvailabilityResult.Unavailable(
                WebViewFailureReason.NativeHostUnsupported,
                $"Window '{windowTypeName}' does not provide a NativeViewHostManager feature.",
                backend);
        }

        switch (hostKind)
        {
            case LinuxHostKind.Wayland:
            {
                if (isWindowClosed || !hasWindowHandle)
                {
                    return WebViewAvailabilityResult.Unavailable(
                        WebViewFailureReason.NativeHostUnsupported,
                        "The target WaylandWindow is closed or has no native wl_surface handle.",
                        backend);
                }

                if (!waylandOnOwningThread)
                {
                    return WebViewAvailabilityResult.Unavailable(
                        WebViewFailureReason.NativeHostUnsupported,
                        "WPE WebKit views must be accessed on the owning Wayland window UI thread.",
                        backend);
                }

                if (!waylandHasSubcompositor)
                {
                    return WebViewAvailabilityResult.Unavailable(
                        WebViewFailureReason.NativeHostUnsupported,
                        "WPE embedding requires wl_subcompositor.",
                        backend);
                }

                if (hasConflictingPort(null))
                {
                    return WebViewAvailabilityResult.Unavailable(
                        WebViewFailureReason.LibraryLoadFailed,
                        "A different WebKit port is already loaded in this process; native Wayland requires WPE WebKit 2.0.",
                        backend);
                }

                if (ensureWpeLoaded())
                    return WebViewAvailabilityResult.Available(backend);

                if (hasWpePreparer && (isWpeLibraryUnlatched is null || isWpeLibraryUnlatched()))
                {
                    return WebViewAvailabilityResult.Indeterminate(
                        "System WPE WebKit 2.0 runtime was not found, but PrepareWpeRuntimeAsync is configured and may provide a runtime during initialization.",
                        backend);
                }

                string detail = getWpeLoadError() ?? "WPE WebKit 2.0 runtime could not be loaded.";
                return WebViewAvailabilityResult.Unavailable(
                    WebViewFailureReason.LibraryLoadFailed,
                    $"Native Wayland requires WPE WebKit 2.0 ({WpeNative.Library}, WPEPlatform with headless support and its helper processes). "
                    + "Install the distribution's WPE runtime or select the GTK host before startup. "
                    + detail,
                    backend);
            }

            case LinuxHostKind.Gtk:
            {
                if (isWindowClosed || !hasWindowHandle)
                {
                    return WebViewAvailabilityResult.Unavailable(
                        WebViewFailureReason.NativeHostUnsupported,
                        "The target GtkWindow is closed or has no native handle.",
                        backend);
                }

                if (hasConflictingPort(gtkVersion))
                {
                    return WebViewAvailabilityResult.Unavailable(
                        WebViewFailureReason.LibraryLoadFailed,
                        $"A conflicting WebKit port is already loaded in this process and cannot be used with {gtkVersion}.",
                        backend);
                }

                if (!ensureGtkLoaded(gtkVersion))
                {
                    return WebViewAvailabilityResult.Unavailable(
                        WebViewFailureReason.LibraryLoadFailed,
                        "Failed to load WebKitGTK (install libwebkitgtk-6.0-4 for GTK4/Wayland or libwebkit2gtk-4.1-0 for GTK3/X11).",
                        backend);
                }

                return WebViewAvailabilityResult.Available(backend);
            }

            case LinuxHostKind.X11:
            {
                if (isWindowClosed || !hasWindowHandle)
                {
                    return WebViewAvailabilityResult.Unavailable(
                        WebViewFailureReason.NativeHostUnsupported,
                        "The target X11Window is closed or has no native XID handle.",
                        backend);
                }

                if (hasConflictingPort(GtkApiVersion.Gtk3))
                {
                    return WebViewAvailabilityResult.Unavailable(
                        WebViewFailureReason.LibraryLoadFailed,
                        "A conflicting WebKit port is already loaded in this process; X11 embedding requires GTK3 WebKit2GTK.",
                        backend);
                }

                if (!ensureGtkLoaded(GtkApiVersion.Gtk3) || !hasX11Gtk3Symbols())
                {
                    return WebViewAvailabilityResult.Unavailable(
                        WebViewFailureReason.LibraryLoadFailed,
                        "Failed to load WebKitGTK/GTK3 for X11 embedding (install libwebkit2gtk-4.1-0 and libgtk-3-0).",
                        backend);
                }

                return WebViewAvailabilityResult.Available(backend);
            }

            default:
                return WebViewAvailabilityResult.Unavailable(
                    WebViewFailureReason.NativeHostUnsupported,
                    $"LinuxWebViewBackend requires a WaylandWindow, GtkWindow or X11Window host, got '{windowTypeName}'.",
                    backend);
        }
    }

    public override Task<WebViewInstance> CreateInstanceAsync(
        WindowImpl hostWindow,
        WebViewCreationOptions options,
        IWebViewEvents events,
        CancellationToken ct)
    {
        if (hostWindow is null) throw new ArgumentNullException(nameof(hostWindow));
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (events is null) throw new ArgumentNullException(nameof(events));
        ct.ThrowIfCancellationRequested();

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            throw new WebViewInitializationException(WebViewFailureReason.LibraryLoadFailed, "LinuxWebViewBackend can only run on Linux.");

        if (hostWindow is WaylandWindow waylandWindow)
        {
            if (!WebKitGtkNative.EnsureWpeLoaded())
            {
                if (WebKitGtkNative.LoadedLibraryName is null && PrepareWpeRuntimeAsync is { } prepare)
                    return PrepareAndCreateAsync(waylandWindow, options, events, prepare, ct);
                throw MissingWpe();
            }
            return Task.FromResult<WebViewInstance>(new LinuxWebViewInstance(hostWindow, options, events));
        }

        GtkApiVersion hostGtk = hostWindow switch
        {
            GtkWindow gw => gw.ApiVersion,
            X11Window => GtkApiVersion.Gtk3,
            _ => throw new WebViewInitializationException(WebViewFailureReason.NativeHostUnsupported,
                $"LinuxWebViewBackend requires a WaylandWindow, GtkWindow or X11Window host, got '{hostWindow.GetType().Name}'."),
        };

        if (!WebKitGtkNative.EnsureLoaded(hostGtk))
            throw new WebViewInitializationException(WebViewFailureReason.LibraryLoadFailed,
                "Failed to load WebKitGTK (install libwebkitgtk-6.0-4 for GTK4/Wayland or libwebkit2gtk-4.1-0 for GTK3/X11).");

        var instance = new LinuxWebViewInstance(hostWindow, options, events);
        return Task.FromResult<WebViewInstance>(instance);
    }

    static WebViewInitializationException MissingWpe(Exception? inner = null)
    {
        string message = $"Native Wayland requires WPE WebKit 2.0 ({WpeNative.Library}, WPEPlatform with headless support and its helper processes). "
            + "Install the distribution's WPE runtime or select the GTK host before startup. "
            + (inner?.Message ?? WebKitGtkNative.WpeLoadError ?? "A different WebKit port is already loaded.");
        WpeView.LogFailure(message);
        return new WebViewInitializationException(WebViewFailureReason.LibraryLoadFailed, message, inner);
    }

    static async Task<WebViewInstance> PrepareAndCreateAsync(WaylandWindow window, WebViewCreationOptions options,
        IWebViewEvents events, Func<CancellationToken, Task<string?>> prepare, CancellationToken ct)
    {
        // 不在加载锁内调用应用代码。等待中的标签页只在上一请求失败或取消后重试。
        await s_wpePreparation.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string? path = null;
            if (WebKitGtkNative.LoadedLibraryName is null)
            {
                try { path = await prepare(ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException and not WebViewInitializationException)
                {
                    throw MissingWpe(ex);
                }
            }
            return await CreateOnWindowThreadAsync(window, options, events, path, ct).ConfigureAwait(false);
        }
        finally
        {
            s_wpePreparation.Release();
        }
    }

    static async Task<WebViewInstance> CreateOnWindowThreadAsync(WaylandWindow window, WebViewCreationOptions options,
        IWebViewEvents events, string? libraryPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<WebViewInstance>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = ct.Register(() => completion.TrySetCanceled(ct));
        window.HostPlatform.Dispatcher.Post(() =>
        {
            if (window.IsClosed || ct.IsCancellationRequested)
            {
                completion.TrySetCanceled(ct);
                return;
            }
            try
            {
                if (!WebKitGtkNative.EnsureWpeLoaded(libraryPath)) throw MissingWpe();
                var instance = new LinuxWebViewInstance(window, options, events);
                if (!completion.TrySetResult(instance)) instance.Dispose();
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        });
        return await completion.Task.ConfigureAwait(false);
    }
}

internal sealed unsafe class LinuxWebViewInstance : WebViewInstance
{
    const int WEBKIT_LOAD_STARTED = 0;
    const int WEBKIT_LOAD_FINISHED = 3;
    const int WEBKIT_USER_CONTENT_INJECT_ALL_FRAMES = 0;
    const int WEBKIT_USER_SCRIPT_INJECT_AT_DOCUMENT_START = 0;

#if NET8_0_OR_GREATER
    static readonly IntPtr s_onLoadChangedPtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr, void>)&OnLoadChanged;
    static readonly IntPtr s_onLoadFailedPtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, byte*, IntPtr, IntPtr, int>)&OnLoadFailed;
    static readonly IntPtr s_onProcessTerminatedPtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr, void>)&OnProcessTerminated;
    static readonly IntPtr s_onTitleChangedPtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnTitleChanged;
    static readonly IntPtr s_onScriptMessagePtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnScriptMessage;
    static readonly IntPtr s_onEvalReadyPtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnEvalReady;
    static readonly IntPtr s_onSnapshotReadyPtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnSnapshotReady;
#else
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void LoadChangedCallback(IntPtr webView, int loadEvent, IntPtr userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int LoadFailedCallback(IntPtr webView, int loadEvent, byte* failingUri, IntPtr error, IntPtr userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void ProcessTerminatedCallback(IntPtr webView, int reason, IntPtr userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void NotifyTitleCallback(IntPtr webView, IntPtr pspec, IntPtr userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void ScriptMessageCallback(IntPtr ucm, IntPtr jsResultOrValue, IntPtr userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void EvalReadyCallback(IntPtr sourceObject, IntPtr asyncResult, IntPtr userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void SnapshotReadyCallback(IntPtr sourceObject, IntPtr asyncResult, IntPtr userData);

    static readonly LoadChangedCallback s_onLoadChanged = OnLoadChanged;
    static readonly LoadFailedCallback s_onLoadFailed = OnLoadFailed;
    static readonly ProcessTerminatedCallback s_onProcessTerminated = OnProcessTerminated;
    static readonly NotifyTitleCallback s_onTitleChanged = OnTitleChanged;
    static readonly ScriptMessageCallback s_onScriptMessage = OnScriptMessage;
    static readonly EvalReadyCallback s_onEvalReady = OnEvalReady;
    static readonly SnapshotReadyCallback s_onSnapshotReady = OnSnapshotReady;

    static readonly IntPtr s_onLoadChangedPtr = Marshal.GetFunctionPointerForDelegate(s_onLoadChanged);
    static readonly IntPtr s_onLoadFailedPtr = Marshal.GetFunctionPointerForDelegate(s_onLoadFailed);
    static readonly IntPtr s_onProcessTerminatedPtr = Marshal.GetFunctionPointerForDelegate(s_onProcessTerminated);
    static readonly IntPtr s_onTitleChangedPtr = Marshal.GetFunctionPointerForDelegate(s_onTitleChanged);
    static readonly IntPtr s_onScriptMessagePtr = Marshal.GetFunctionPointerForDelegate(s_onScriptMessage);
    static readonly IntPtr s_onEvalReadyPtr = Marshal.GetFunctionPointerForDelegate(s_onEvalReady);
    static readonly IntPtr s_onSnapshotReadyPtr = Marshal.GetFunctionPointerForDelegate(s_onSnapshotReady);
#endif

    sealed class EvalCall
    {
        public EvalCall(LinuxWebViewInstance owner, TaskCompletionSource<WebScriptResult> tcs, bool useEvaluateApi, CancellationToken ct)
        {
            Owner = owner;
            Tcs = tcs;
            UseEvaluateApi = useEvaluateApi;
            if (ct.CanBeCanceled)
                Registration = ct.UnsafeRegister(static (state, token) => ((EvalCall)state!).Tcs.TrySetCanceled(token), this);
        }

        public LinuxWebViewInstance Owner { get; }
        public TaskCompletionSource<WebScriptResult> Tcs { get; }
        public bool UseEvaluateApi { get; }
        public CancellationTokenRegistration Registration;
    }

    sealed class SnapshotCall
    {
        public SnapshotCall(LinuxWebViewInstance owner, TaskCompletionSource<Bitmap?> tcs, CancellationToken ct)
        {
            Owner = owner;
            Tcs = tcs;
            if (ct.CanBeCanceled)
                Registration = ct.UnsafeRegister(static (state, token) => ((SnapshotCall)state!).Tcs.TrySetCanceled(token), this);
        }

        public LinuxWebViewInstance Owner { get; }
        public TaskCompletionSource<Bitmap?> Tcs { get; }
        public CancellationTokenRegistration Registration;
    }

    static readonly ConcurrentDictionary<IntPtr, LinuxWebViewInstance> s_byWidget = new();
    static readonly ConcurrentDictionary<IntPtr, LinuxWebViewInstance> s_byUcm = new();
    static readonly ConcurrentDictionary<long, EvalCall> s_evalCalls = new();
    static readonly ConcurrentDictionary<long, SnapshotCall> s_snapshotCalls = new();
    static long s_evalTokenSeq;
    static long s_snapshotTokenSeq;

    readonly IWebViewEvents _events;
    readonly List<(IntPtr Target, ulong HandlerId)> _signalHandlers = new();
    readonly object _pendingGate = new();
    readonly HashSet<long> _pendingEvalTokens = new();
    readonly HashSet<long> _pendingSnapshotTokens = new();
    IDisposable? _x11GlibPump;
    WpeView? _wpeView;
    IntPtr _ucm; // transfer-none (owned by _webView)
    IntPtr _webView;
    IntPtr _x11ContainerWindow;
    IntPtr _webContext; // transfer-none (owned by WebKit)
    IntPtr _cancellable;
    readonly Dictionary<string, WebKitSchemeRegistration> _schemeRegistrations = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, WebResourceHandler> _resourceHandlers = new(StringComparer.OrdinalIgnoreCase);
    readonly CancellationTokenSource _disposeCts = new();
    bool _lastLoadFailed;
    bool _disposed;

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<X11Platform, IDisposable> s_x11GlibPollRegistrations = new();

    static void EnsureX11GlibPollRegistered(X11Platform platform, IntPtr glibCtx)
    {
        lock (s_x11GlibPollRegistrations)
        {
            if (s_x11GlibPollRegistrations.TryGetValue(platform, out _)) return;
            // 同一个默认 GLib 上下文仅接入一次，且保留到 X11 宿主循环结束，确保最后一个视图销毁后在途异步操作仍可排空。
            s_x11GlibPollRegistrations.Add(platform, platform.RegisterPollSource(new X11GlibPollSource(glibCtx)));
        }
    }

    internal LinuxWebViewInstance(WindowImpl hostWindow, WebViewCreationOptions options, IWebViewEvents events)
    {
        _events = events;
        try
        {
            if (hostWindow is X11Window x11Window)
            {
                // XWayland 环境下强制 GTK3 使用 x11 后端，避免 gdk_x11_window_get_xid 返回 0
                if (WebKitGtkNative.gdk_set_allowed_backends != null)
                {
                    fixed (byte* pX11 = Encoding.UTF8.GetBytes("x11\0"))
                        WebKitGtkNative.gdk_set_allowed_backends(pX11);
                }
                if (WebKitGtkNative.gtk_init_check == null || WebKitGtkNative.gtk_init_check(null, null) == 0)
                    throw new WebViewInitializationException(WebViewFailureReason.LibraryLoadFailed, "GTK3 initialization failed for X11 WebKitGTK embedding.");

                IntPtr glibCtx = WebKitGtkNative.g_main_context_default();
                if (glibCtx != IntPtr.Zero && WebKitGtkNative.SupportsGlibMainContextPoll)
                {
                    EnsureX11GlibPollRegistered(x11Window.HostPlatform, glibCtx);
                }
                else
                {
                    _x11GlibPump = x11Window.HostPlatform.RegisterLoopPump(() =>
                    {
                        for (int i = 0; i < 32 && WebKitGtkNative.g_main_context_iteration(glibCtx, 0) != 0; i++) { }
                    }, maxPollIntervalMs: 12);
                }
            }

            if (hostWindow is WaylandWindow wayland)
            {
                WpeDisplay.Initialize(wayland);
                _wpeView = new WpeView(wayland);
            }

            // Custom schemes and their security policy belong to the web context; register them before the
            // view exists so its first load (and web process) already sees them. webkit_web_view_new uses the default context.
            foreach (var scheme in WebKitSchemeRegistration.Plan(options.CustomSchemes))
                _schemeRegistrations[scheme.Scheme] = scheme;
            IntPtr defaultContext = WebKitGtkNative.webkit_web_context_get_default != null
                ? WebKitGtkNative.webkit_web_context_get_default()
                : IntPtr.Zero;
            WebKitUriSchemeBridge.Register(defaultContext, [.. _schemeRegistrations.Values]);

            _webView = _wpeView is null ? WebKitGtkNative.webkit_web_view_new() : _wpeView.CreateWebView(options.IsIncognito);
            if (_webView == IntPtr.Zero)
                throw new WebViewInitializationException(WebViewFailureReason.InternalError, "WebKit failed to create a view.");

            _webContext = WebKitGtkNative.webkit_web_view_get_context != null
                ? WebKitGtkNative.webkit_web_view_get_context(_webView)
                : defaultContext;
            if (_webContext != defaultContext)
                WebKitUriSchemeBridge.Register(_webContext, [.. _schemeRegistrations.Values]);

            // 持有强引用（sink floating ref），防止 GtkNativeViewSlot 摘除时 refcount 归零直接释放 _webView
            if (_wpeView is null && WebKitGtkNative.g_object_ref_sink != null)
                WebKitGtkNative.g_object_ref_sink(_webView);

            // WebKit2GTK 4.x 与 WebKitGTK 6.0 均提供 webkit_web_view_get_user_content_manager（transfer-none）
            _ucm = WebKitGtkNative.webkit_web_view_get_user_content_manager != null
                ? WebKitGtkNative.webkit_web_view_get_user_content_manager(_webView)
                : IntPtr.Zero;

            s_byWidget[_webView] = this;
            if (_ucm != IntPtr.Zero)
            {
                s_byUcm[_ucm] = this;
                var channel = Encoding.UTF8.GetBytes("awaui\0");
                fixed (byte* pCh = channel)
                {
                    if (WebKitGtkNative.UsesJscValues && WebKitGtkNative.webkit_user_content_manager_register_script_message_handler_v6 != null)
                        WebKitGtkNative.webkit_user_content_manager_register_script_message_handler_v6(_ucm, pCh, null);
                    else if (WebKitGtkNative.webkit_user_content_manager_register_script_message_handler_v4 != null)
                        WebKitGtkNative.webkit_user_content_manager_register_script_message_handler_v4(_ucm, pCh);
                }
            }

            ConfigureSettings(options);
            ConnectSignals();

            if (hostWindow is X11Window)
            {
                // GTK_WINDOW_POPUP (1) 无边框容器窗口，取出底层 X11 XID 交给 X11NativeViewHostManager
                _x11ContainerWindow = WebKitGtkNative.gtk_window_new(1);
                WebKitGtkNative.gtk_container_add(_x11ContainerWindow, _webView);
                WebKitGtkNative.gtk_widget_realize(_x11ContainerWindow);
                WebKitGtkNative.gtk_widget_show_all(_x11ContainerWindow);
                if (WebKitGtkNative.gdk_display_get_default != null && WebKitGtkNative.gdk_display_sync != null)
                {
                    IntPtr gdkDisplay = WebKitGtkNative.gdk_display_get_default();
                    if (gdkDisplay != IntPtr.Zero) WebKitGtkNative.gdk_display_sync(gdkDisplay);
                }
                IntPtr gdkWin = WebKitGtkNative.gtk_widget_get_window(_x11ContainerWindow);
                ulong xid = gdkWin != IntPtr.Zero && WebKitGtkNative.gdk_x11_window_get_xid != null
                    ? WebKitGtkNative.gdk_x11_window_get_xid(gdkWin)
                    : 0;
                if (xid == 0)
                    throw new WebViewInitializationException(WebViewFailureReason.InternalError, "Failed to obtain X11 Window ID from GTK container.");
                NativeHandle = new NativeViewHandle(new IntPtr((long)xid), "x11_webkitgtk");
            }
            else
            {
                NativeHandle = _wpeView is null
                    ? new NativeViewHandle(_webView, "gtk_webkitgtk")
                    : new NativeViewHandle(_wpeView.Surface, "wayland_wpe");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public override NativeViewHandle NativeHandle { get; }
    public override string NativePostMessageExpression => "window.webkit.messageHandlers.awaui.postMessage";

    public override void RegisterResourceHandler(string scheme, WebResourceHandler handler)
    {
        if (_disposed || string.IsNullOrEmpty(scheme) || handler is null || WebKitSchemeRegistration.IsBuiltInScheme(scheme)) return;
        _resourceHandlers[scheme] = handler;
        if (!_schemeRegistrations.TryGetValue(scheme, out var registration))
        {
            // Not declared in the creation options: use the defaults of a CustomSchemeRegistration.
            registration = WebKitSchemeRegistration.From(new CustomSchemeRegistration(scheme));
            _schemeRegistrations[scheme] = registration;
        }
        WebKitUriSchemeBridge.Register(_webContext, [registration]);
    }

    /// <summary>Finds the handler a view registered for <paramref name="scheme"/>. Main loop thread only.</summary>
    internal static bool TryGetResourceHandler(
        IntPtr webView,
        string scheme,
        out WebResourceHandler handler,
        out string currentUri,
        out CancellationToken instanceToken,
        out IntPtr cancellable)
    {
        handler = null!;
        currentUri = string.Empty;
        instanceToken = CancellationToken.None;
        cancellable = IntPtr.Zero;
        if (webView == IntPtr.Zero || !s_byWidget.TryGetValue(webView, out var inst) || inst._disposed
            || !inst._resourceHandlers.TryGetValue(scheme, out var found))
            return false;
        handler = found;
        instanceToken = inst._disposeCts.Token;
        cancellable = inst.EnsureCancellable();
        if (WebKitGtkNative.webkit_web_view_get_uri != null)
            currentUri = WebKitGtkNative.ReadUtf8(WebKitGtkNative.webkit_web_view_get_uri(webView));
        return true;
    }

    void ConfigureSettings(WebViewCreationOptions options)
    {
        if (WebKitGtkNative.webkit_web_view_get_settings == null) return;
        IntPtr settings = WebKitGtkNative.webkit_web_view_get_settings(_webView);
        if (settings == IntPtr.Zero) return;
        if (_wpeView is not null) WpeDisplay.ConfigureRefresh(settings);

        if (WebKitGtkNative.webkit_settings_set_enable_javascript != null)
            WebKitGtkNative.webkit_settings_set_enable_javascript(settings, options.AllowJavaScript ? 1 : 0);
        if (WebKitGtkNative.webkit_settings_set_enable_developer_extras != null)
            WebKitGtkNative.webkit_settings_set_enable_developer_extras(settings, options.EnableDevTools ? 1 : 0);
        if (!string.IsNullOrEmpty(options.UserAgent) && WebKitGtkNative.webkit_settings_set_user_agent != null)
        {
            fixed (byte* pUa = Encoding.UTF8.GetBytes(options.UserAgent + "\0"))
                WebKitGtkNative.webkit_settings_set_user_agent(settings, pUa);
        }
    }

    void ConnectSignals()
    {
        if (WebKitGtkNative.g_signal_connect_data == null) return;
        if (_wpeView is not null)
            ConnectSignal(_webView, "run-file-chooser", (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int>)&OnRunFileChooser);
        ConnectSignal(_webView, "load-changed", s_onLoadChangedPtr);
        ConnectSignal(_webView, "load-failed", s_onLoadFailedPtr);
        ConnectSignal(_webView, "web-process-terminated", s_onProcessTerminatedPtr);
        ConnectSignal(_webView, "notify::title", s_onTitleChangedPtr);
        if (_ucm != IntPtr.Zero)
            ConnectSignal(_ucm, "script-message-received::awaui", s_onScriptMessagePtr);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int OnRunFileChooser(IntPtr webView, IntPtr request, IntPtr data)
    {
        if (s_byWidget.TryGetValue(webView, out var instance) && instance._wpeView is { } view)
            view.ChooseFiles(request);
        else
            WpeNative.webkit_file_chooser_request_cancel(request);
        return 1;
    }

    void ConnectSignal(IntPtr target, string signalName, IntPtr callbackPtr)
    {
        fixed (byte* sig = Encoding.UTF8.GetBytes(signalName + "\0"))
        {
            ulong id = WebKitGtkNative.g_signal_connect_data(target, sig, callbackPtr, IntPtr.Zero, IntPtr.Zero, 0);
            if (id != 0) _signalHandlers.Add((target, id));
        }
    }

    public override void Navigate(Uri uri)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        fixed (byte* p = Encoding.UTF8.GetBytes(uri.AbsoluteUri + "\0"))
            WebKitGtkNative.webkit_web_view_load_uri(_webView, p);
    }

    public override void LoadHtml(string html, Uri? baseUri)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        var htmlBytes = Encoding.UTF8.GetBytes(html + "\0");
        var baseBytes = baseUri is not null ? Encoding.UTF8.GetBytes(baseUri.AbsoluteUri + "\0") : null;
        fixed (byte* pHtml = htmlBytes)
        fixed (byte* pBase = baseBytes)
            WebKitGtkNative.webkit_web_view_load_html(_webView, pHtml, pBase);
    }

    public override void GoBack() { if (!_disposed && _webView != IntPtr.Zero && WebKitGtkNative.webkit_web_view_go_back != null) WebKitGtkNative.webkit_web_view_go_back(_webView); }
    public override void GoForward() { if (!_disposed && _webView != IntPtr.Zero && WebKitGtkNative.webkit_web_view_go_forward != null) WebKitGtkNative.webkit_web_view_go_forward(_webView); }
    public override void Reload() { if (!_disposed && _webView != IntPtr.Zero && WebKitGtkNative.webkit_web_view_reload != null) WebKitGtkNative.webkit_web_view_reload(_webView); }
    public override void Stop() { if (!_disposed && _webView != IntPtr.Zero && WebKitGtkNative.webkit_web_view_stop_loading != null) WebKitGtkNative.webkit_web_view_stop_loading(_webView); }

    public override void SetZoomFactor(double zoom)
    {
        if (!_disposed && _webView != IntPtr.Zero && WebKitGtkNative.webkit_web_view_set_zoom_level != null)
            WebKitGtkNative.webkit_web_view_set_zoom_level(_webView, zoom);
    }

    public override void SetBackgroundColor(Color color)
    {
        if (_disposed || _webView == IntPtr.Zero || WebKitGtkNative.webkit_web_view_set_background_color == null) return;
        // GTK4 的 GdkRGBA 使用 float，GTK3 的 GdkRGBA 与 WPE 的 WebKitColor 均使用 double。
        if (WebKitGtkNative.IsWebKit6)
        {
            float* rgba = stackalloc float[4] { color.R, color.G, color.B, color.A };
            WebKitGtkNative.webkit_web_view_set_background_color(_webView, rgba);
        }
        else
        {
            double* rgba = stackalloc double[4] { color.R, color.G, color.B, color.A };
            WebKitGtkNative.webkit_web_view_set_background_color(_webView, rgba);
        }
    }

    public override void AddPreloadScript(string script)
    {
        if (_disposed || _ucm == IntPtr.Zero || WebKitGtkNative.webkit_user_script_new == null) return;
        fixed (byte* p = Encoding.UTF8.GetBytes(script + "\0"))
        {
            IntPtr s = WebKitGtkNative.webkit_user_script_new(p, WEBKIT_USER_CONTENT_INJECT_ALL_FRAMES, WEBKIT_USER_SCRIPT_INJECT_AT_DOCUMENT_START, IntPtr.Zero, IntPtr.Zero);
            if (s != IntPtr.Zero)
            {
                WebKitGtkNative.webkit_user_content_manager_add_script(_ucm, s);
                if (WebKitGtkNative.webkit_user_script_unref != null) WebKitGtkNative.webkit_user_script_unref(s);
            }
        }
    }

    public override Task<WebScriptResult> EvaluateScriptAsync(string script, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<WebScriptResult>(ct);
        if (_disposed || _webView == IntPtr.Zero)
            return Task.FromResult(WebScriptResult.Fail("WebKit instance has been disposed."));

        var tcs = new TaskCompletionSource<WebScriptResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        long token = Interlocked.Increment(ref s_evalTokenSeq);
        bool useEvaluateApi = WebKitGtkNative.webkit_web_view_evaluate_javascript != null
            && WebKitGtkNative.webkit_web_view_evaluate_javascript_finish != null;
        if (!useEvaluateApi && (WebKitGtkNative.webkit_web_view_run_javascript == null
            || WebKitGtkNative.webkit_web_view_run_javascript_finish == null))
            return Task.FromResult(WebScriptResult.Fail("WebKitGTK JavaScript evaluation API is unavailable."));

        var call = new EvalCall(this, tcs, useEvaluateApi, ct);
        s_evalCalls[token] = call;
        lock (_pendingGate) _pendingEvalTokens.Add(token);

        IntPtr cancellable = EnsureCancellable();
        var bytes = Encoding.UTF8.GetBytes(script + "\0");
        fixed (byte* p = bytes)
        {
            if (useEvaluateApi)
                WebKitGtkNative.webkit_web_view_evaluate_javascript(_webView, p, bytes.Length - 1, null, null, cancellable, s_onEvalReadyPtr, new IntPtr(token));
            else
                WebKitGtkNative.webkit_web_view_run_javascript(_webView, p, cancellable, s_onEvalReadyPtr, new IntPtr(token));
        }
        return tcs.Task;
    }

    IntPtr EnsureCancellable()
    {
        if (_cancellable == IntPtr.Zero && WebKitGtkNative.g_cancellable_new != null)
            _cancellable = WebKitGtkNative.g_cancellable_new();
        return _cancellable;
    }

    void CompleteEval(long token)
    {
        lock (_pendingGate) _pendingEvalTokens.Remove(token);
    }

    void CompleteSnapshot(long token)
    {
        lock (_pendingGate) _pendingSnapshotTokens.Remove(token);
    }

    public override void PostWebMessage(string message)
    {
        if (_disposed || _webView == IntPtr.Zero) return;
        bool useEvaluateApi = WebKitGtkNative.webkit_web_view_evaluate_javascript != null;
        if (!useEvaluateApi && WebKitGtkNative.webkit_web_view_run_javascript == null) return;

        // 单向通知直接提交脚本且不传异步完成回调（callback = NULL），省去 TaskCompletionSource、EvalCall、
        // 字典追踪与整串脚本托管分配，同时保持完整字符串语义与跨版本稳定性（#259）。
        IntPtr cancellable = EnsureCancellable();
        Span<char> stackChars = stackalloc char[512];
        Span<byte> stackUtf8 = stackalloc byte[1024];
        char[]? rentedChars = null;
        byte[]? rentedBytes = null;
        try
        {
            ReadOnlySpan<char> scriptSpan = stackChars;
            if (WebViewBridgeProtocol.TryWriteDispatchCall(message, stackChars, out int requiredChars))
            {
                scriptSpan = stackChars.Slice(0, requiredChars);
            }
            else
            {
                rentedChars = System.Buffers.ArrayPool<char>.Shared.Rent(requiredChars);
                int writtenChars = WebViewBridgeProtocol.WriteDispatchCall(message, requiredChars, rentedChars);
                scriptSpan = rentedChars.AsSpan(0, writtenChars);
            }

            int maxBytes = Encoding.UTF8.GetMaxByteCount(scriptSpan.Length);
            Span<byte> utf8 = maxBytes < stackUtf8.Length
                ? stackUtf8
                : (rentedBytes = System.Buffers.ArrayPool<byte>.Shared.Rent(maxBytes + 1));
            int writtenBytes = Encoding.UTF8.GetBytes(scriptSpan, utf8);
            utf8[writtenBytes] = 0;

            fixed (byte* p = utf8)
            {
                if (useEvaluateApi)
                    WebKitGtkNative.webkit_web_view_evaluate_javascript(_webView, p, writtenBytes, null, null, cancellable, IntPtr.Zero, IntPtr.Zero);
                else
                    WebKitGtkNative.webkit_web_view_run_javascript(_webView, p, cancellable, IntPtr.Zero, IntPtr.Zero);
            }
        }
        finally
        {
            if (rentedBytes is not null) System.Buffers.ArrayPool<byte>.Shared.Return(rentedBytes);
            if (rentedChars is not null) System.Buffers.ArrayPool<char>.Shared.Return(rentedChars);
        }
    }

    public override void OpenDevTools()
    {
        if (_disposed || _webView == IntPtr.Zero || WebKitGtkNative.webkit_web_view_get_inspector == null || WebKitGtkNative.webkit_web_inspector_show == null)
            return;
        IntPtr inspector = WebKitGtkNative.webkit_web_view_get_inspector(_webView);
        if (inspector != IntPtr.Zero) WebKitGtkNative.webkit_web_inspector_show(inspector);
    }

    public override Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<Bitmap?>(ct);
        if (_disposed || _webView == IntPtr.Zero || !WebKitGtkNative.SupportsSnapshot)
            return Task.FromResult<Bitmap?>(null);

        var tcs = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        long token = Interlocked.Increment(ref s_snapshotTokenSeq);
        var call = new SnapshotCall(this, tcs, ct);
        s_snapshotCalls[token] = call;
        lock (_pendingGate) _pendingSnapshotTokens.Add(token);

        // WEBKIT_SNAPSHOT_REGION_VISIBLE = 0, WEBKIT_SNAPSHOT_OPTIONS_NONE = 0
        WebKitGtkNative.webkit_web_view_get_snapshot(
            _webView, 0, 0, EnsureCancellable(), s_onSnapshotReadyPtr, new IntPtr(token));
        return tcs.Task;
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _disposeCts.Cancel(); } catch { }
        CancelPendingOperations();
        _x11GlibPump?.Dispose();
        _x11GlibPump = null;

        if (WebKitGtkNative.g_signal_handler_disconnect != null)
        {
            for (int i = 0; i < _signalHandlers.Count; i++)
            {
                var (target, id) = _signalHandlers[i];
                if (target != IntPtr.Zero && id != 0)
                    WebKitGtkNative.g_signal_handler_disconnect(target, id);
            }
        }
        _signalHandlers.Clear();
        _resourceHandlers.Clear();
        _webContext = IntPtr.Zero;

        if (_ucm != IntPtr.Zero)
        {
            s_byUcm.TryRemove(_ucm, out _);
            _ucm = IntPtr.Zero; // transfer-none (owned by _webView)
        }
        if (_x11ContainerWindow != IntPtr.Zero && WebKitGtkNative.gtk_widget_destroy != null)
        {
            WebKitGtkNative.gtk_widget_destroy(_x11ContainerWindow);
            _x11ContainerWindow = IntPtr.Zero;
        }
        _wpeView?.Dispose();
        _wpeView = null;
        if (_webView != IntPtr.Zero)
        {
            s_byWidget.TryRemove(_webView, out _);
            if (WebKitGtkNative.g_object_unref != null)
                WebKitGtkNative.g_object_unref(_webView);
            _webView = IntPtr.Zero;
        }
        if (_cancellable != IntPtr.Zero && WebKitGtkNative.g_object_unref != null)
        {
            WebKitGtkNative.g_object_unref(_cancellable);
            _cancellable = IntPtr.Zero;
        }
    }

    void CancelPendingOperations()
    {
        if (_webView != IntPtr.Zero && WebKitGtkNative.webkit_web_view_stop_loading != null)
            WebKitGtkNative.webkit_web_view_stop_loading(_webView);
        if (_cancellable != IntPtr.Zero && WebKitGtkNative.g_cancellable_cancel != null)
            WebKitGtkNative.g_cancellable_cancel(_cancellable);

        long[] evalTokens;
        long[] snapshotTokens;
        lock (_pendingGate)
        {
            evalTokens = new long[_pendingEvalTokens.Count];
            _pendingEvalTokens.CopyTo(evalTokens);
            snapshotTokens = new long[_pendingSnapshotTokens.Count];
            _pendingSnapshotTokens.CopyTo(snapshotTokens);
            _pendingEvalTokens.Clear();
            _pendingSnapshotTokens.Clear();
        }
        for (int i = 0; i < evalTokens.Length; i++)
        {
            if (s_evalCalls.TryRemove(evalTokens[i], out var call))
            {
                call.Tcs.TrySetResult(WebScriptResult.Fail("WebView instance has been disposed."));
                call.Registration.Dispose();
            }
        }
        for (int i = 0; i < snapshotTokens.Length; i++)
        {
            if (s_snapshotCalls.TryRemove(snapshotTokens[i], out var call))
            {
                call.Tcs.TrySetResult(null);
                call.Registration.Dispose();
            }
        }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnLoadChanged(IntPtr webView, int loadEvent, IntPtr userData)
    {
        try
        {
            if (!s_byWidget.TryGetValue(webView, out var inst) || inst._disposed) return;
            string url = WebKitGtkNative.webkit_web_view_get_uri != null
                ? WebKitGtkNative.ReadUtf8(WebKitGtkNative.webkit_web_view_get_uri(webView))
                : "about:blank";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) uri = new Uri("about:blank");

            if (loadEvent == WEBKIT_LOAD_STARTED)
            {
                inst._lastLoadFailed = false;
                var args = new WebNavigationStartingEventArgs(uri, isMainFrame: true);
                inst._events.OnNavigationStarting(args);
                if (args.Cancel && WebKitGtkNative.webkit_web_view_stop_loading != null)
                    WebKitGtkNative.webkit_web_view_stop_loading(webView);
            }
            else if (loadEvent == WEBKIT_LOAD_FINISHED)
            {
                bool canBack = WebKitGtkNative.webkit_web_view_can_go_back != null && WebKitGtkNative.webkit_web_view_can_go_back(webView) != 0;
                bool canFwd = WebKitGtkNative.webkit_web_view_can_go_forward != null && WebKitGtkNative.webkit_web_view_can_go_forward(webView) != 0;
                inst._events.OnHistoryStateChanged(canBack, canFwd);
                if (!inst._lastLoadFailed)
                    inst._events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(uri, isSuccess: true));
            }
        }
        catch { }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static int OnLoadFailed(IntPtr webView, int loadEvent, byte* failingUri, IntPtr error, IntPtr userData)
    {
        try
        {
            if (!s_byWidget.TryGetValue(webView, out var inst) || inst._disposed) return 0;
            inst._lastLoadFailed = true;
            string url = WebKitGtkNative.ReadUtf8(failingUri);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) uri = new Uri("about:blank");
            var nativeError = (GError*)error;
            string errorMessage = nativeError == null ? string.Empty : WebKitGtkNative.ReadUtf8(nativeError->Message);
            if (string.IsNullOrEmpty(errorMessage)) errorMessage = "Navigation failed.";
            int? platformErrorCode = nativeError == null ? null : nativeError->Code;
            inst._events.OnNavigationCompleted(new WebNavigationCompletedEventArgs(
                uri,
                isSuccess: false,
                errorMessage: errorMessage,
                platformErrorCode: platformErrorCode));
        }
        catch { }
        return 0;
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnProcessTerminated(IntPtr webView, int reason, IntPtr userData)
    {
        try
        {
            if (!s_byWidget.TryGetValue(webView, out var inst) || inst._disposed) return;
            var kind = reason == 1 ? WebProcessTerminationKind.OutOfMemory : WebProcessTerminationKind.Crashed;
            inst._events.OnProcessTerminated(kind);
        }
        catch { }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnTitleChanged(IntPtr webView, IntPtr pspec, IntPtr userData)
    {
        try
        {
            if (!s_byWidget.TryGetValue(webView, out var inst) || inst._disposed) return;
            string title = WebKitGtkNative.webkit_web_view_get_title != null
                ? WebKitGtkNative.ReadUtf8(WebKitGtkNative.webkit_web_view_get_title(webView))
                : string.Empty;
            inst._events.OnTitleChanged(title);
        }
        catch { }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnScriptMessage(IntPtr ucm, IntPtr jsResultOrValue, IntPtr userData)
    {
        try
        {
            if (!s_byUcm.TryGetValue(ucm, out var inst) || inst._disposed) return;
            IntPtr jscVal = WebKitGtkNative.UsesJscValues
                ? jsResultOrValue
                : (WebKitGtkNative.webkit_javascript_result_get_js_value != null && jsResultOrValue != IntPtr.Zero
                    ? WebKitGtkNative.webkit_javascript_result_get_js_value(jsResultOrValue)
                    : IntPtr.Zero);
            string payload = ReadJscString(jscVal, asJson: false);
            string url = WebKitGtkNative.webkit_web_view_get_uri != null && inst._webView != IntPtr.Zero
                ? WebKitGtkNative.ReadUtf8(WebKitGtkNative.webkit_web_view_get_uri(inst._webView))
                : string.Empty;
            string origin = WebViewBridgeProtocol.NormalizeOrigin(url);
            inst._events.OnWebMessageReceived(payload, origin);
        }
        catch { }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnEvalReady(IntPtr sourceObject, IntPtr asyncResult, IntPtr userData)
    {
        EvalCall? call = null;
        IntPtr gError = IntPtr.Zero;
        try
        {
            long token = userData.ToInt64();
            s_evalCalls.TryRemove(token, out call);
            call?.Owner.CompleteEval(token);
            bool useEvaluateApi = call?.UseEvaluateApi ?? (WebKitGtkNative.webkit_web_view_evaluate_javascript != null
                && WebKitGtkNative.webkit_web_view_evaluate_javascript_finish != null);
            if (useEvaluateApi)
            {
                IntPtr jscVal = WebKitGtkNative.webkit_web_view_evaluate_javascript_finish(sourceObject, asyncResult, &gError);
                if (gError != IntPtr.Zero || jscVal == IntPtr.Zero || call is null)
                {
                    if (jscVal != IntPtr.Zero && WebKitGtkNative.g_object_unref != null) WebKitGtkNative.g_object_unref(jscVal);
                    call?.Tcs.TrySetResult(WebScriptResult.Fail("WebKitGTK evaluate_javascript failed."));
                    return;
                }
                try
                {
                    string json = ReadJscString(jscVal, asJson: true);
                    call.Tcs.TrySetResult(WebScriptResult.Ok(string.IsNullOrEmpty(json) ? "null" : json));
                }
                finally
                {
                    if (WebKitGtkNative.g_object_unref != null) WebKitGtkNative.g_object_unref(jscVal);
                }
            }
            else if (WebKitGtkNative.webkit_web_view_run_javascript_finish != null)
            {
                IntPtr jsRes = WebKitGtkNative.webkit_web_view_run_javascript_finish(sourceObject, asyncResult, &gError);
                if (gError != IntPtr.Zero || jsRes == IntPtr.Zero || call is null)
                {
                    if (jsRes != IntPtr.Zero && WebKitGtkNative.webkit_javascript_result_unref != null)
                        WebKitGtkNative.webkit_javascript_result_unref(jsRes);
                    call?.Tcs.TrySetResult(WebScriptResult.Fail("WebKitGTK run_javascript failed."));
                    return;
                }
                try
                {
                    IntPtr jscVal = WebKitGtkNative.webkit_javascript_result_get_js_value != null
                        ? WebKitGtkNative.webkit_javascript_result_get_js_value(jsRes)
                        : IntPtr.Zero;
                    string json = ReadJscString(jscVal, asJson: true);
                    call.Tcs.TrySetResult(WebScriptResult.Ok(string.IsNullOrEmpty(json) ? "null" : json));
                }
                finally
                {
                    if (WebKitGtkNative.webkit_javascript_result_unref != null) WebKitGtkNative.webkit_javascript_result_unref(jsRes);
                }
            }
            else
            {
                call?.Tcs.TrySetResult(WebScriptResult.Fail("WebKitGTK JavaScript evaluation API is unavailable."));
            }
        }
        catch
        {
            call?.Tcs.TrySetResult(WebScriptResult.Fail("WebKitGTK JavaScript evaluation failed."));
        }
        finally
        {
            if (gError != IntPtr.Zero && WebKitGtkNative.g_error_free != null)
                WebKitGtkNative.g_error_free(gError);
            call?.Registration.Dispose();
        }
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnSnapshotReady(IntPtr sourceObject, IntPtr asyncResult, IntPtr userData)
    {
        SnapshotCall? call = null;
        TaskCompletionSource<Bitmap?>? tcs = null;
        IntPtr gError = IntPtr.Zero;
        IntPtr snapshot = IntPtr.Zero;
        bool isTexture = WebKitGtkNative.IsWebKit6;
        try
        {
            long token = userData.ToInt64();
            s_snapshotCalls.TryRemove(token, out call);
            call?.Owner.CompleteSnapshot(token);
            tcs = call?.Tcs;
            // 即使请求已取消，也要完成异步操作并释放 WebKit 交付的对象。
            snapshot = WebKitGtkNative.webkit_web_view_get_snapshot_finish(sourceObject, asyncResult, &gError);
            if (tcs is null || gError != IntPtr.Zero || snapshot == IntPtr.Zero)
            {
                tcs?.TrySetResult(null);
                return;
            }
            var bitmap = WebKitGtkNative.IsWpe ? ReadWpeImage(snapshot)
                : isTexture ? DownloadTexture(snapshot) : ReadCairoSurface(snapshot);
            if (!tcs.TrySetResult(bitmap)) bitmap?.Dispose();
        }
        catch
        {
            tcs?.TrySetResult(null);
        }
        finally
        {
            if (snapshot != IntPtr.Zero)
            {
                if (isTexture || WebKitGtkNative.IsWpe) WebKitGtkNative.g_object_unref(snapshot);
                else WebKitGtkNative.cairo_surface_destroy(snapshot);
            }
            if (gError != IntPtr.Zero && WebKitGtkNative.g_error_free != null)
                WebKitGtkNative.g_error_free(gError);
            call?.Registration.Dispose();
        }
    }

    static Bitmap? ReadWpeImage(IntPtr image)
    {
        int width = WpeNative.webkit_image_get_width(image);
        int height = WpeNative.webkit_image_get_height(image);
        int stride = WpeNative.webkit_image_get_stride(image);
        IntPtr bytes = WpeNative.webkit_image_as_bytes(image);
        if (bytes == IntPtr.Zero || width <= 0 || height <= 0 || stride < (long)width * 4) return null;

        // WebKitImage 拥有 GBytes，按本机字节序存放预乘 ARGB32，与 Cairo 仅共享像素转换逻辑。
        IntPtr data = WpeNative.g_bytes_get_data(bytes, out nuint length);
        if (data == IntPtr.Zero || length > int.MaxValue || (long)stride * height > (long)length) return null;
        return CairoSnapshotConverter.Convert(width, height, stride, CairoSnapshotConverter.CairoFormatArgb32,
            new ReadOnlySpan<byte>((void*)data, (int)length), BitConverter.IsLittleEndian);
    }

    static Bitmap? DownloadTexture(IntPtr texture)
    {
        int width = WebKitGtkNative.gdk_texture_get_width(texture);
        int height = WebKitGtkNative.gdk_texture_get_height(texture);
        if (width <= 0 || height <= 0 || (long)width * height > int.MaxValue / 4) return null;

        // gdk_texture_download 输出本机字节序的预乘 ARGB32，小端下可直接写入 BGRA 位图。
        var bitmap = new Bitmap(new PixelSize(width, height), PixelFormat.Bgra8888);
        WebKitGtkNative.gdk_texture_download(texture, (byte*)bitmap.Address, (nuint)bitmap.RowBytes);
        if (!BitConverter.IsLittleEndian)
        {
            for (int y = 0; y < height; y++)
            {
                var row = MemoryMarshal.Cast<byte, uint>(bitmap.GetRow(y));
                BinaryPrimitives.ReverseEndianness(row, row);
            }
        }
        bitmap.Invalidate();
        return bitmap;
    }

    static Bitmap? ReadCairoSurface(IntPtr surface)
    {
        if (WebKitGtkNative.cairo_surface_status(surface) != 0) return null;
        int width = WebKitGtkNative.cairo_image_surface_get_width(surface);
        int height = WebKitGtkNative.cairo_image_surface_get_height(surface);
        int stride = WebKitGtkNative.cairo_image_surface_get_stride(surface);
        int format = WebKitGtkNative.cairo_image_surface_get_format(surface);
        IntPtr data = WebKitGtkNative.cairo_image_surface_get_data(surface);
        if (width <= 0 || height <= 0 || stride < (long)width * 4 || (long)stride * height > int.MaxValue || data == IntPtr.Zero)
            return null;

        var pixels = new ReadOnlySpan<byte>((void*)data, stride * height);
        return CairoSnapshotConverter.Convert(width, height, stride, format, pixels, BitConverter.IsLittleEndian);
    }

    static string ReadJscString(IntPtr jscVal, bool asJson)
    {
        if (jscVal == IntPtr.Zero) return string.Empty;
        byte* strPtr = asJson && WebKitGtkNative.jsc_value_to_json != null
            ? WebKitGtkNative.jsc_value_to_json(jscVal, 0)
            : (WebKitGtkNative.jsc_value_to_string != null ? WebKitGtkNative.jsc_value_to_string(jscVal) : null);
        if (strPtr is null) return string.Empty;
        try
        {
            return WebKitGtkNative.ReadUtf8(strPtr);
        }
        finally
        {
            if (WebKitGtkNative.g_free != null) WebKitGtkNative.g_free((IntPtr)strPtr);
        }
    }
}
