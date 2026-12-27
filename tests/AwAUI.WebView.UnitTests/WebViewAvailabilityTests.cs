using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Graphics;
using AwAUI.HarmonyOS;
using AwAUI.Headless;
using AwAUI.Linux.Gtk.Interop;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using AwAUI.WebView.Desktop;
using AwAUI.WebView.HarmonyOS;
using AwAUI.WebView.HarmonyOS.Interop;
using AwAUI.WebView.Linux;
using AwAUI.WebView.MacOS;
using AwAUI.WebView.Win32;
using Xunit;

namespace AwAUI.WebView.UnitTests;

[Collection("WebViewRegistry")]
public sealed class WebViewAvailabilityTests
{
    sealed class FeatureOverrideWindow : WindowImpl
    {
        readonly WindowImpl _inner;
        readonly WebViewBackend? _windowBackend;
        readonly bool _exposeNativeHost;

        public FeatureOverrideWindow(WindowImpl inner, WebViewBackend? windowBackend, bool exposeNativeHost = true)
        {
            _inner = inner;
            _windowBackend = windowBackend;
            _exposeNativeHost = exposeNativeHost;
        }

        public override NativeSurface Surface => _inner.Surface;
        public override Size ClientSize => _inner.ClientSize;
        public override double RenderScale => _inner.RenderScale;
        public override void Show() => _inner.Show();
        public override void Close() => _inner.Close();
        public override void SetTitle(string title) => _inner.SetTitle(title);
        public override void RequestFrame() => _inner.RequestFrame();

        public override T? GetFeature<T>() where T : class
        {
            if (typeof(T) == typeof(WebViewBackend)) return _windowBackend as T;
            if (typeof(T) == typeof(NativeViewHostManager) && !_exposeNativeHost) return null;
            return _inner.GetFeature<T>();
        }
    }

    sealed class NonCreatingSpyBackend : WebViewBackend
    {
        readonly Func<WindowImpl, WebViewAvailabilityResult>? _check;

        public NonCreatingSpyBackend(
            string name,
            WebViewCapabilities capabilities = WebViewCapabilities.None,
            Func<WindowImpl, WebViewAvailabilityResult>? check = null)
        {
            Name = name;
            Capabilities = capabilities;
            _check = check;
        }

        public override string Name { get; }
        public override WebViewCapabilities Capabilities { get; }
        public int CheckCalls { get; private set; }
        public int CreateCalls { get; private set; }

        public override WebViewAvailabilityResult CheckAvailability(WindowImpl hostWindow)
        {
            CheckCalls++;
            return _check is not null ? _check(hostWindow) : base.CheckAvailability(hostWindow);
        }

        public override Task<WebViewInstance> CreateInstanceAsync(
            WindowImpl hostWindow,
            WebViewCreationOptions options,
            IWebViewEvents events,
            CancellationToken ct)
        {
            CreateCalls++;
            throw new InvalidOperationException("CheckAvailability must never call CreateInstanceAsync.");
        }
    }

    sealed class DefaultBehaviorBackend : WebViewBackend
    {
        public override string Name => "CustomDefaultBehavior";
        public override WebViewCapabilities Capabilities => WebViewCapabilities.DevTools;

        public override Task<WebViewInstance> CreateInstanceAsync(
            WindowImpl hostWindow,
            WebViewCreationOptions options,
            IWebViewEvents events,
            CancellationToken ct) =>
            throw new InvalidOperationException("CreateInstanceAsync should not be called during availability checks.");
    }

    sealed class FakeOhosHostBridge : OhosHostBridge
    {
    }

    sealed class FakeOhosWebViewBridge : OhosWebViewHostBridge
    {
        public int CreateCount { get; private set; }
        public override void CreateWebComponent(string webTag, WebViewCreationOptions options) => CreateCount++;
    }

    sealed class ConfigurableOhosArkWebApi : OhosArkWebApi
    {
        public bool? RuntimeAvailable { get; set; }
        public override bool? IsRuntimeAvailable() => RuntimeAvailable;
        public override bool RegisterCustomScheme(CustomSchemeRegistration scheme) => true;
        public override void RegisterComponentCallbacks(string webTag, Action onControllerAttached, Action onPageBegin, Action onPageEnd, Action onDestroy) { }
        public override void UnregisterComponentCallbacks(string webTag) { }
        public override bool SetSchemeHandler(string webTag, string scheme, WebResourceHandler handler) => true;
        public override void RemoveSchemeHandlers(string webTag) { }
        public override Task<WebScriptResult> RunJavaScriptAsync(string webTag, string script, CancellationToken ct) => Task.FromResult(WebScriptResult.Ok("null"));
        public override void Refresh(string webTag) { }
    }

    static (HeadlessPlatform Platform, HeadlessWindow Window, UIHost Host) CreateTestHost(bool enableNativeHost = true)
    {
        var platform = new HeadlessPlatform();
        var options = new WindowOptions { Size = new Size(640, 480) };
        var window = (HeadlessWindow)platform.CreateWindow(options);
        window.NativeViewHostManager.Enabled = enableNativeHost;
        var host = new UIHost(window, new SoftwareRenderBackend(), new DefaultTextEngine(new FontCollection()),
            platform.Dispatcher, platform.HeadlessSettings, options);
        window.Show();
        return (platform, window, host);
    }

    [Fact]
    public void Resolution_order_prefers_explicit_then_window_feature_then_default_backend()
    {
        WebViewRegistry.Reset();
        try
        {
            var defaultBackend = new NonCreatingSpyBackend("Default", WebViewCapabilities.DevTools,
                _ => WebViewAvailabilityResult.Available(message: "default"));
            var windowBackend = new NonCreatingSpyBackend("WindowFeature", WebViewCapabilities.SnapshotCapture,
                _ => WebViewAvailabilityResult.Available(message: "window"));
            var explicitBackend = new NonCreatingSpyBackend("Explicit", WebViewCapabilities.CustomSchemes,
                _ => WebViewAvailabilityResult.Available(message: "explicit"));

            WebViewRegistry.RegisterDefault(defaultBackend);

            var (_, rawWindow, host) = CreateTestHost();
            using (host)
            {
                var windowWithFeature = new FeatureOverrideWindow(rawWindow, windowBackend);

                // 1. Explicit backend wins over window feature and default
                var r1 = WebViewRegistry.CheckAvailability(windowWithFeature, explicitBackend);
                Assert.Equal(WebViewAvailabilityStatus.Available, r1.Status);
                Assert.Same(explicitBackend, r1.Backend);
                Assert.Equal(WebViewCapabilities.CustomSchemes, r1.Capabilities);
                Assert.Equal("explicit", r1.Message);
                Assert.Equal(1, explicitBackend.CheckCalls);
                Assert.Equal(0, windowBackend.CheckCalls);
                Assert.Equal(0, defaultBackend.CheckCalls);

                // 2. Window feature wins over default when explicit is null
                var r2 = WebViewRegistry.CheckAvailability(windowWithFeature);
                Assert.Equal(WebViewAvailabilityStatus.Available, r2.Status);
                Assert.Same(windowBackend, r2.Backend);
                Assert.Equal(WebViewCapabilities.SnapshotCapture, r2.Capabilities);
                Assert.Equal("window", r2.Message);
                Assert.Equal(1, windowBackend.CheckCalls);
                Assert.Equal(0, defaultBackend.CheckCalls);

                // 3. Process default is used when neither explicit nor window feature is present
                var r3 = WebViewRegistry.CheckAvailability(rawWindow);
                Assert.Equal(WebViewAvailabilityStatus.Available, r3.Status);
                Assert.Same(defaultBackend, r3.Backend);
                Assert.Equal(WebViewCapabilities.DevTools, r3.Capabilities);
                Assert.Equal("default", r3.Message);
                Assert.Equal(1, defaultBackend.CheckCalls);

                // Non-creation guarantee across all resolved backends
                Assert.Equal(0, explicitBackend.CreateCalls);
                Assert.Equal(0, windowBackend.CreateCalls);
                Assert.Equal(0, defaultBackend.CreateCalls);
            }
        }
        finally
        {
            WebViewRegistry.Reset();
        }
    }

    [Fact]
    public void Missing_backend_returns_unavailable_with_BackendNotRegistered()
    {
        WebViewRegistry.Reset();
        var (_, window, host) = CreateTestHost();
        using (host)
        {
            var result = WebViewRegistry.CheckAvailability(window);
            Assert.Equal(WebViewAvailabilityStatus.Unavailable, result.Status);
            Assert.True(result.IsUnavailable);
            Assert.False(result.IsAvailable);
            Assert.False(result.IsIndeterminate);
            Assert.False(result.CanAttemptInitialization);
            Assert.Equal(WebViewFailureReason.BackendNotRegistered, result.Reason);
            Assert.False(string.IsNullOrWhiteSpace(result.Message));
            Assert.Null(result.Backend);
            Assert.Equal(WebViewCapabilities.None, result.Capabilities);

            // WebViewController.CheckAvailability forwards identically
            var viaController = WebViewController.CheckAvailability(host);
            Assert.Equal(WebViewAvailabilityStatus.Unavailable, viaController.Status);
            Assert.Equal(WebViewFailureReason.BackendNotRegistered, viaController.Reason);
        }
    }

    [Fact]
    public void Missing_native_view_host_returns_unavailable_without_calling_backend_create()
    {
        WebViewRegistry.Reset();
        try
        {
            var spy = new NonCreatingSpyBackend("Spy", WebViewCapabilities.DevTools,
                _ => WebViewAvailabilityResult.Available());
            WebViewRegistry.RegisterDefault(spy);

            var (_, window, host) = CreateTestHost(enableNativeHost: false);
            using (host)
            {
                var result = WebViewRegistry.CheckAvailability(window);
                Assert.Equal(WebViewAvailabilityStatus.Unavailable, result.Status);
                Assert.Equal(WebViewFailureReason.NativeHostUnsupported, result.Reason);
                Assert.False(result.CanAttemptInitialization);
                Assert.Same(spy, result.Backend);
                Assert.False(string.IsNullOrWhiteSpace(result.Message));
                Assert.Equal(0, spy.CheckCalls);
                Assert.Equal(0, spy.CreateCalls);
            }
        }
        finally
        {
            WebViewRegistry.Reset();
        }
    }

    [Fact]
    public void Supports_available_unavailable_and_indeterminate_states_and_allows_init_on_indeterminate()
    {
        WebViewRegistry.Reset();
        try
        {
            var (platform, window, host) = CreateTestHost();
            using (host)
            {
                var backend = new HeadlessWebViewBackend();

                // 1. Available
                var avail = WebViewRegistry.CheckAvailability(host, backend);
                Assert.Equal(WebViewAvailabilityStatus.Available, avail.Status);
                Assert.True(avail.IsAvailable);
                Assert.True(avail.CanAttemptInitialization);
                Assert.Equal(WebViewFailureReason.None, avail.Reason);
                Assert.Same(backend, avail.Backend);
                Assert.Empty(backend.Instances);

                // 2. Unavailable with structured reason
                backend.AvailabilityChecker = _ => WebViewAvailabilityResult.Unavailable(
                    WebViewFailureReason.RuntimeNotFound,
                    "Edge WebView2 Runtime is missing.");
                var unavail = WebViewController.CheckAvailability(host.Root, backend);
                Assert.Equal(WebViewAvailabilityStatus.Unavailable, unavail.Status);
                Assert.True(unavail.IsUnavailable);
                Assert.False(unavail.CanAttemptInitialization);
                Assert.Equal(WebViewFailureReason.RuntimeNotFound, unavail.Reason);
                Assert.Equal("Edge WebView2 Runtime is missing.", unavail.Message);
                Assert.Same(backend, unavail.Backend);
                Assert.Empty(backend.Instances);

                // 3. Indeterminate still allows attempting initialization
                backend.AvailabilityChecker = _ => WebViewAvailabilityResult.Indeterminate("Runtime will be checked lazily.");
                var indet = WebViewRegistry.CheckAvailability(window, backend);
                Assert.Equal(WebViewAvailabilityStatus.Indeterminate, indet.Status);
                Assert.True(indet.IsIndeterminate);
                Assert.True(indet.CanAttemptInitialization);
                Assert.Equal(WebViewFailureReason.None, indet.Reason);
                Assert.Equal("Runtime will be checked lazily.", indet.Message);
                Assert.Same(backend, indet.Backend);
                Assert.Empty(backend.Instances);

                // Attempting initialization with an Indeterminate backend still succeeds
                using var controller = new WebViewController();
                host.Mount(new WebView { Controller = controller, Backend = backend, Style = "width: 200px; height: 120px;" });
                host.RunFrame();
                platform.RunFrame();
                Assert.Equal(WebViewState.Ready, controller.State);
                Assert.Single(backend.Instances);
            }
        }
        finally
        {
            WebViewRegistry.Reset();
        }
    }

    [Fact]
    public void Base_WebViewBackend_default_CheckAvailability_checks_native_host_and_otherwise_returns_indeterminate()
    {
        var custom = new DefaultBehaviorBackend();
        var (_, windowWithHost, host1) = CreateTestHost(enableNativeHost: true);
        var (_, windowWithoutHost, host2) = CreateTestHost(enableNativeHost: false);
        using (host1)
        using (host2)
        {
            var r1 = custom.CheckAvailability(windowWithHost);
            Assert.Equal(WebViewAvailabilityStatus.Indeterminate, r1.Status);
            Assert.True(r1.CanAttemptInitialization);
            Assert.Equal(WebViewFailureReason.None, r1.Reason);
            Assert.Same(custom, r1.Backend);

            var r2 = custom.CheckAvailability(windowWithoutHost);
            Assert.Equal(WebViewAvailabilityStatus.Unavailable, r2.Status);
            Assert.Equal(WebViewFailureReason.NativeHostUnsupported, r2.Reason);
            Assert.Same(custom, r2.Backend);
        }
    }

    [Fact]
    public void Unavailable_factory_requires_non_None_reason_and_normalizes_blank_message()
    {
        Assert.Throws<ArgumentException>(() => WebViewAvailabilityResult.Unavailable(WebViewFailureReason.None, "bad"));

        var fallbackMsg = WebViewAvailabilityResult.Unavailable(WebViewFailureReason.RuntimeNotFound, "   ");
        Assert.Equal("RuntimeNotFound", fallbackMsg.Message);
    }

    [Fact]
    public void Argument_and_ui_thread_validation_guard_all_overloads()
    {
        Assert.Throws<ArgumentNullException>(() => WebViewRegistry.CheckAvailability((WindowImpl)null!));
        Assert.Throws<ArgumentNullException>(() => WebViewRegistry.CheckAvailability((Window)null!));
        Assert.Throws<ArgumentNullException>(() => WebViewRegistry.CheckAvailability((UIHost)null!));
        Assert.Throws<ArgumentNullException>(() => WebViewRegistry.CheckAvailability((UIRoot)null!));
        Assert.Throws<ArgumentNullException>(() => WebViewController.CheckAvailability((WindowImpl)null!));
        Assert.Throws<ArgumentNullException>(() => WebViewController.CheckAvailability((Window)null!));
        Assert.Throws<ArgumentNullException>(() => WebViewController.CheckAvailability((UIHost)null!));
        Assert.Throws<ArgumentNullException>(() => WebViewController.CheckAvailability((UIRoot)null!));
        Assert.Throws<ArgumentNullException>(() => new HeadlessWebViewBackend().CheckAvailability(null!));

        // Detached UIRoot and unshown Window report NativeHostUnsupported
        var detachedRoot = new UIRoot();
        var rootRes = WebViewRegistry.CheckAvailability(detachedRoot, new HeadlessWebViewBackend());
        Assert.Equal(WebViewAvailabilityStatus.Unavailable, rootRes.Status);
        Assert.Equal(WebViewFailureReason.NativeHostUnsupported, rootRes.Reason);

        var unshownWindow = new Window();
        var winRes = WebViewRegistry.CheckAvailability(unshownWindow, new HeadlessWebViewBackend());
        Assert.Equal(WebViewAvailabilityStatus.Unavailable, winRes.Status);
        Assert.Equal(WebViewFailureReason.NativeHostUnsupported, winRes.Reason);

        // Background thread calling CheckAvailability(UIHost / UIRoot) throws InvalidOperationException via Dispatcher.VerifyAccess
        var (_, _, host) = CreateTestHost();
        using (host)
        {
            var backend = new HeadlessWebViewBackend();
            Exception? hostThreadEx = null;
            Exception? rootThreadEx = null;
            var thread = new Thread(() =>
            {
                try { WebViewRegistry.CheckAvailability(host, backend); }
                catch (Exception ex) { hostThreadEx = ex; }

                try { WebViewRegistry.CheckAvailability(host.Root, backend); }
                catch (Exception ex) { rootThreadEx = ex; }
            })
            {
                IsBackground = true,
            };
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(5)));

            Assert.IsType<InvalidOperationException>(hostThreadEx);
            Assert.IsType<InvalidOperationException>(rootThreadEx);
            Assert.Empty(backend.Instances);
        }
    }

    sealed class ProbeWindowApp : Application
    {
        public Window? CreatedWindow { get; private set; }
        public WebViewAvailabilityResult? AvailabilityWhileOpen { get; private set; }
        public Exception? BackgroundThreadException { get; private set; }

        public override void OnFrameworkInitializationCompleted()
        {
            var desktop = (DesktopApplicationLifetime)Lifetime!;
            var window = new Window(new WindowOptions { Title = "Check", Size = new Size(300, 200) })
            {
                Content = new Div(),
            };
            CreatedWindow = window;
            desktop.MainWindow = window;
            window.Opened += w =>
            {
                AvailabilityWhileOpen = WebViewController.CheckAvailability(w);

                var t = new Thread(() =>
                {
                    try { WebViewController.CheckAvailability(w); }
                    catch (Exception ex) { BackgroundThreadException = ex; }
                })
                { IsBackground = true };
                t.Start();
                Assert.True(t.Join(TimeSpan.FromSeconds(5)));

                w.Close();
            };
        }
    }

    [Fact]
    public void Window_overload_checks_live_and_closed_top_level_window_on_ui_thread()
    {
        WebViewRegistry.Reset();
        var backend = new HeadlessWebViewBackend();
        try
        {
            var platform = new HeadlessPlatform();
            var app = new ProbeWindowApp();
            using var builder = AwAppBuilder.Create()
                .UsePlatform(platform)
                .UseWebView(o => o.CustomBackend = backend);

            builder.RunApplication(app);

            Assert.NotNull(app.CreatedWindow);
            Assert.NotNull(app.AvailabilityWhileOpen);
            Assert.Equal(WebViewAvailabilityStatus.Available, app.AvailabilityWhileOpen!.Status);
            Assert.Same(backend, app.AvailabilityWhileOpen.Backend);
            Assert.IsType<InvalidOperationException>(app.BackgroundThreadException);
            Assert.Empty(backend.Instances);

            var afterClose = WebViewRegistry.CheckAvailability(app.CreatedWindow!);
            Assert.Equal(WebViewAvailabilityStatus.Unavailable, afterClose.Status);
            Assert.Equal(WebViewFailureReason.NativeHostUnsupported, afterClose.Reason);
            Assert.Contains("closed", afterClose.Message!, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            WebViewRegistry.Reset();
        }
    }

    [Fact]
    public void Win32_availability_evaluation_covers_os_host_sta_and_runtime_cases()
    {
        var backend = new Win32WebViewBackend();
        int locateCalls = 0;
        bool LocateTrue() { locateCalls++; return true; }
        bool LocateFalse() { locateCalls++; return false; }

        // Wrong OS
        var wrongOs = Win32WebViewBackend.EvaluateAvailability(
            isWindows: false, hasNativeHost: true, isWin32Window: true, hasWindowHandle: true,
            windowTypeName: "Win32Window", apartmentState: ApartmentState.STA,
            isRuntimeLoaded: false, locateRuntime: LocateTrue, backend: backend);
        Assert.Equal(WebViewAvailabilityStatus.Unavailable, wrongOs.Status);
        Assert.Equal(WebViewFailureReason.LibraryLoadFailed, wrongOs.Reason);
        Assert.Equal(0, locateCalls);

        // Missing NativeViewHostManager
        var noNativeHost = Win32WebViewBackend.EvaluateAvailability(
            isWindows: true, hasNativeHost: false, isWin32Window: true, hasWindowHandle: true,
            windowTypeName: "Win32Window", apartmentState: ApartmentState.STA,
            isRuntimeLoaded: false, locateRuntime: LocateTrue, backend: backend);
        Assert.Equal(WebViewFailureReason.NativeHostUnsupported, noNativeHost.Reason);

        // Wrong window type
        var wrongWindow = Win32WebViewBackend.EvaluateAvailability(
            isWindows: true, hasNativeHost: true, isWin32Window: false, hasWindowHandle: true,
            windowTypeName: "HeadlessWindow", apartmentState: ApartmentState.STA,
            isRuntimeLoaded: false, locateRuntime: LocateTrue, backend: backend);
        Assert.Equal(WebViewFailureReason.NativeHostUnsupported, wrongWindow.Reason);

        // Closed window (no HWND)
        var noHandle = Win32WebViewBackend.EvaluateAvailability(
            isWindows: true, hasNativeHost: true, isWin32Window: true, hasWindowHandle: false,
            windowTypeName: "Win32Window", apartmentState: ApartmentState.STA,
            isRuntimeLoaded: false, locateRuntime: LocateTrue, backend: backend);
        Assert.Equal(WebViewFailureReason.NativeHostUnsupported, noHandle.Reason);

        // MTA thread
        var mta = Win32WebViewBackend.EvaluateAvailability(
            isWindows: true, hasNativeHost: true, isWin32Window: true, hasWindowHandle: true,
            windowTypeName: "Win32Window", apartmentState: ApartmentState.MTA,
            isRuntimeLoaded: false, locateRuntime: LocateTrue, backend: backend);
        Assert.Equal(WebViewFailureReason.ThreadingModelUnsupported, mta.Reason);
        Assert.Equal(0, locateCalls);

        // Runtime not found
        var missingRuntime = Win32WebViewBackend.EvaluateAvailability(
            isWindows: true, hasNativeHost: true, isWin32Window: true, hasWindowHandle: true,
            windowTypeName: "Win32Window", apartmentState: ApartmentState.STA,
            isRuntimeLoaded: false, locateRuntime: LocateFalse, backend: backend);
        Assert.Equal(WebViewAvailabilityStatus.Unavailable, missingRuntime.Status);
        Assert.Equal(WebViewFailureReason.RuntimeNotFound, missingRuntime.Reason);
        Assert.Equal(1, locateCalls);

        // Runtime found via locator
        var located = Win32WebViewBackend.EvaluateAvailability(
            isWindows: true, hasNativeHost: true, isWin32Window: true, hasWindowHandle: true,
            windowTypeName: "Win32Window", apartmentState: ApartmentState.STA,
            isRuntimeLoaded: false, locateRuntime: LocateTrue, backend: backend);
        Assert.Equal(WebViewAvailabilityStatus.Available, located.Status);
        Assert.Equal(2, locateCalls);

        // Runtime already loaded skips re-locating
        var alreadyLoaded = Win32WebViewBackend.EvaluateAvailability(
            isWindows: true, hasNativeHost: true, isWin32Window: true, hasWindowHandle: true,
            windowTypeName: "Win32Window", apartmentState: ApartmentState.STA,
            isRuntimeLoaded: true, locateRuntime: LocateFalse, backend: backend);
        Assert.Equal(WebViewAvailabilityStatus.Available, alreadyLoaded.Status);
        Assert.Equal(2, locateCalls);
    }

    [Fact]
    public void MacOS_availability_evaluation_covers_os_host_and_webkit_loading()
    {
        var backend = new MacWebViewBackend();

        var wrongOs = MacWebViewBackend.EvaluateAvailability(
            isMacOs: false, hasNativeHost: true, isMacWindow: true, hasWindowHandle: true,
            windowTypeName: "MacWindow", loadWebKit: () => true, backend: backend);
        Assert.Equal(WebViewFailureReason.LibraryLoadFailed, wrongOs.Reason);

        var wrongWindow = MacWebViewBackend.EvaluateAvailability(
            isMacOs: true, hasNativeHost: true, isMacWindow: false, hasWindowHandle: true,
            windowTypeName: "HeadlessWindow", loadWebKit: () => true, backend: backend);
        Assert.Equal(WebViewFailureReason.NativeHostUnsupported, wrongWindow.Reason);

        var closedWindow = MacWebViewBackend.EvaluateAvailability(
            isMacOs: true, hasNativeHost: true, isMacWindow: true, hasWindowHandle: false,
            windowTypeName: "MacWindow", loadWebKit: () => true, backend: backend);
        Assert.Equal(WebViewFailureReason.NativeHostUnsupported, closedWindow.Reason);

        var loadFailed = MacWebViewBackend.EvaluateAvailability(
            isMacOs: true, hasNativeHost: true, isMacWindow: true, hasWindowHandle: true,
            windowTypeName: "MacWindow", loadWebKit: () => false, backend: backend);
        Assert.Equal(WebViewFailureReason.LibraryLoadFailed, loadFailed.Reason);

        var ok = MacWebViewBackend.EvaluateAvailability(
            isMacOs: true, hasNativeHost: true, isMacWindow: true, hasWindowHandle: true,
            windowTypeName: "MacWindow", loadWebKit: () => true, backend: backend);
        Assert.Equal(WebViewAvailabilityStatus.Available, ok.Status);

        // On live macOS, passing a HeadlessWindow is rejected as NativeHostUnsupported without touching WKWebView
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            var (_, headlessWindow, host) = CreateTestHost();
            using (host)
            {
                var live = backend.CheckAvailability(headlessWindow);
                Assert.Equal(WebViewAvailabilityStatus.Unavailable, live.Status);
                Assert.Equal(WebViewFailureReason.NativeHostUnsupported, live.Reason);
            }
        }
    }

    [Fact]
    public void Linux_availability_evaluation_covers_wayland_wpe_gtk_x11_and_port_conflicts()
    {
        var backend = new LinuxWebViewBackend();

        // Wrong OS
        var wrongOs = LinuxWebViewBackend.EvaluateAvailability(
            isLinux: false, hasNativeHost: true, hostKind: LinuxWebViewBackend.LinuxHostKind.Gtk,
            gtkVersion: GtkApiVersion.Gtk4, isWindowClosed: false, hasWindowHandle: true,
            windowTypeName: "GtkWindow", waylandHasSubcompositor: true, waylandOnOwningThread: true,
            hasWpePreparer: false, hasConflictingPort: _ => false, ensureWpeLoaded: () => true,
            ensureGtkLoaded: _ => true, hasX11Gtk3Symbols: () => true, getWpeLoadError: () => null, backend: backend);
        Assert.Equal(WebViewFailureReason.LibraryLoadFailed, wrongOs.Reason);

        // Unsupported window
        var unsupported = LinuxWebViewBackend.EvaluateAvailability(
            isLinux: true, hasNativeHost: true, hostKind: LinuxWebViewBackend.LinuxHostKind.Unsupported,
            gtkVersion: default, isWindowClosed: false, hasWindowHandle: true,
            windowTypeName: "HeadlessWindow", waylandHasSubcompositor: true, waylandOnOwningThread: true,
            hasWpePreparer: false, hasConflictingPort: _ => false, ensureWpeLoaded: () => true,
            ensureGtkLoaded: _ => true, hasX11Gtk3Symbols: () => true, getWpeLoadError: () => null, backend: backend);
        Assert.Equal(WebViewFailureReason.NativeHostUnsupported, unsupported.Reason);

        // Wayland without wl_subcompositor
        var noSubcompositor = LinuxWebViewBackend.EvaluateAvailability(
            isLinux: true, hasNativeHost: true, hostKind: LinuxWebViewBackend.LinuxHostKind.Wayland,
            gtkVersion: default, isWindowClosed: false, hasWindowHandle: true,
            windowTypeName: "WaylandWindow", waylandHasSubcompositor: false, waylandOnOwningThread: true,
            hasWpePreparer: false, hasConflictingPort: _ => false, ensureWpeLoaded: () => true,
            ensureGtkLoaded: _ => true, hasX11Gtk3Symbols: () => true, getWpeLoadError: () => null, backend: backend);
        Assert.Equal(WebViewFailureReason.NativeHostUnsupported, noSubcompositor.Reason);

        // Wayland missing WPE without preparer -> Unavailable
        var missingWpe = LinuxWebViewBackend.EvaluateAvailability(
            isLinux: true, hasNativeHost: true, hostKind: LinuxWebViewBackend.LinuxHostKind.Wayland,
            gtkVersion: default, isWindowClosed: false, hasWindowHandle: true,
            windowTypeName: "WaylandWindow", waylandHasSubcompositor: true, waylandOnOwningThread: true,
            hasWpePreparer: false, hasConflictingPort: _ => false, ensureWpeLoaded: () => false,
            ensureGtkLoaded: _ => false, hasX11Gtk3Symbols: () => false, getWpeLoadError: () => "libWPEWebKit-2.0.so.1 not found", backend: backend);
        Assert.Equal(WebViewAvailabilityStatus.Unavailable, missingWpe.Status);
        Assert.Equal(WebViewFailureReason.LibraryLoadFailed, missingWpe.Reason);
        Assert.Contains("libWPEWebKit-2.0.so.1", missingWpe.Message!);

        // Wayland missing WPE WITH PrepareWpeRuntimeAsync -> Indeterminate (must NOT trigger download!)
        var preparableWpe = LinuxWebViewBackend.EvaluateAvailability(
            isLinux: true, hasNativeHost: true, hostKind: LinuxWebViewBackend.LinuxHostKind.Wayland,
            gtkVersion: default, isWindowClosed: false, hasWindowHandle: true,
            windowTypeName: "WaylandWindow", waylandHasSubcompositor: true, waylandOnOwningThread: true,
            hasWpePreparer: true, hasConflictingPort: _ => false, ensureWpeLoaded: () => false,
            ensureGtkLoaded: _ => false, hasX11Gtk3Symbols: () => false, getWpeLoadError: () => null, backend: backend,
            isWpeLibraryUnlatched: () => true);
        Assert.Equal(WebViewAvailabilityStatus.Indeterminate, preparableWpe.Status);
        Assert.True(preparableWpe.CanAttemptInitialization);

        // Wayland incompatible system WPE already latched LoadedLibraryName -> Unavailable even with preparer
        var latchedIncompatibleWpe = LinuxWebViewBackend.EvaluateAvailability(
            isLinux: true, hasNativeHost: true, hostKind: LinuxWebViewBackend.LinuxHostKind.Wayland,
            gtkVersion: default, isWindowClosed: false, hasWindowHandle: true,
            windowTypeName: "WaylandWindow", waylandHasSubcompositor: true, waylandOnOwningThread: true,
            hasWpePreparer: true, hasConflictingPort: _ => false, ensureWpeLoaded: () => false,
            ensureGtkLoaded: _ => false, hasX11Gtk3Symbols: () => false, getWpeLoadError: () => "missing headless symbols", backend: backend,
            isWpeLibraryUnlatched: () => false);
        Assert.Equal(WebViewAvailabilityStatus.Unavailable, latchedIncompatibleWpe.Status);
        Assert.Equal(WebViewFailureReason.LibraryLoadFailed, latchedIncompatibleWpe.Reason);
        Assert.Contains("missing headless symbols", latchedIncompatibleWpe.Message!);

        // Wayland conflicting WebKit port (even with preparer) -> Unavailable
        var wpeConflict = LinuxWebViewBackend.EvaluateAvailability(
            isLinux: true, hasNativeHost: true, hostKind: LinuxWebViewBackend.LinuxHostKind.Wayland,
            gtkVersion: default, isWindowClosed: false, hasWindowHandle: true,
            windowTypeName: "WaylandWindow", waylandHasSubcompositor: true, waylandOnOwningThread: true,
            hasWpePreparer: true, hasConflictingPort: _ => true, ensureWpeLoaded: () => false,
            ensureGtkLoaded: _ => false, hasX11Gtk3Symbols: () => false, getWpeLoadError: () => null, backend: backend);
        Assert.Equal(WebViewAvailabilityStatus.Unavailable, wpeConflict.Status);
        Assert.Equal(WebViewFailureReason.LibraryLoadFailed, wpeConflict.Reason);

        // Wayland WPE loaded -> Available
        var wpeOk = LinuxWebViewBackend.EvaluateAvailability(
            isLinux: true, hasNativeHost: true, hostKind: LinuxWebViewBackend.LinuxHostKind.Wayland,
            gtkVersion: default, isWindowClosed: false, hasWindowHandle: true,
            windowTypeName: "WaylandWindow", waylandHasSubcompositor: true, waylandOnOwningThread: true,
            hasWpePreparer: false, hasConflictingPort: _ => false, ensureWpeLoaded: () => true,
            ensureGtkLoaded: _ => false, hasX11Gtk3Symbols: () => false, getWpeLoadError: () => null, backend: backend);
        Assert.Equal(WebViewAvailabilityStatus.Available, wpeOk.Status);

        // GTK4 available vs missing vs port conflict
        var gtkOk = LinuxWebViewBackend.EvaluateAvailability(
            isLinux: true, hasNativeHost: true, hostKind: LinuxWebViewBackend.LinuxHostKind.Gtk,
            gtkVersion: GtkApiVersion.Gtk4, isWindowClosed: false, hasWindowHandle: true,
            windowTypeName: "GtkWindow", waylandHasSubcompositor: true, waylandOnOwningThread: true,
            hasWpePreparer: false, hasConflictingPort: _ => false, ensureWpeLoaded: () => false,
            ensureGtkLoaded: v => v == GtkApiVersion.Gtk4, hasX11Gtk3Symbols: () => false, getWpeLoadError: () => null, backend: backend);
        Assert.Equal(WebViewAvailabilityStatus.Available, gtkOk.Status);

        var gtkMissing = LinuxWebViewBackend.EvaluateAvailability(
            isLinux: true, hasNativeHost: true, hostKind: LinuxWebViewBackend.LinuxHostKind.Gtk,
            gtkVersion: GtkApiVersion.Gtk4, isWindowClosed: false, hasWindowHandle: true,
            windowTypeName: "GtkWindow", waylandHasSubcompositor: true, waylandOnOwningThread: true,
            hasWpePreparer: false, hasConflictingPort: _ => false, ensureWpeLoaded: () => false,
            ensureGtkLoaded: _ => false, hasX11Gtk3Symbols: () => false, getWpeLoadError: () => null, backend: backend);
        Assert.Equal(WebViewFailureReason.LibraryLoadFailed, gtkMissing.Reason);

        // X11 requires both WebKitGTK3 and GTK3/GDK X11 symbols
        var x11MissingSymbols = LinuxWebViewBackend.EvaluateAvailability(
            isLinux: true, hasNativeHost: true, hostKind: LinuxWebViewBackend.LinuxHostKind.X11,
            gtkVersion: GtkApiVersion.Gtk3, isWindowClosed: false, hasWindowHandle: true,
            windowTypeName: "X11Window", waylandHasSubcompositor: true, waylandOnOwningThread: true,
            hasWpePreparer: false, hasConflictingPort: _ => false, ensureWpeLoaded: () => false,
            ensureGtkLoaded: _ => true, hasX11Gtk3Symbols: () => false, getWpeLoadError: () => null, backend: backend);
        Assert.Equal(WebViewFailureReason.LibraryLoadFailed, x11MissingSymbols.Reason);

        var x11Ok = LinuxWebViewBackend.EvaluateAvailability(
            isLinux: true, hasNativeHost: true, hostKind: LinuxWebViewBackend.LinuxHostKind.X11,
            gtkVersion: GtkApiVersion.Gtk3, isWindowClosed: false, hasWindowHandle: true,
            windowTypeName: "X11Window", waylandHasSubcompositor: true, waylandOnOwningThread: true,
            hasWpePreparer: false, hasConflictingPort: _ => false, ensureWpeLoaded: () => false,
            ensureGtkLoaded: _ => true, hasX11Gtk3Symbols: () => true, getWpeLoadError: () => null, backend: backend);
        Assert.Equal(WebViewAvailabilityStatus.Available, x11Ok.Status);
    }

    [Fact]
    public void HarmonyOS_availability_checks_window_host_and_native_api_without_creating_component()
    {
        var hostBridge = new FakeOhosHostBridge();
        var webBridge = new FakeOhosWebViewBridge();
        var api = new ConfigurableOhosArkWebApi();
        var backend = new OhosWebViewBackend(webBridge, api);

        using var ohosPlatform = new OhosPlatform(hostBridge, initialPixelWidth: 1080, initialPixelHeight: 2340, initialDensity: 3.0);
        var ohosWindow = (OhosWindow)ohosPlatform.CreateWindow(new WindowOptions { Size = new Size(360, 780) });

        // Indeterminate when native API cannot determine runtime state
        api.RuntimeAvailable = null;
        var indet = WebViewRegistry.CheckAvailability(ohosWindow, backend);
        Assert.Equal(WebViewAvailabilityStatus.Indeterminate, indet.Status);
        Assert.True(indet.CanAttemptInitialization);

        // Unavailable when libohweb.so is missing
        api.RuntimeAvailable = false;
        var unavail = WebViewRegistry.CheckAvailability(ohosWindow, backend);
        Assert.Equal(WebViewAvailabilityStatus.Unavailable, unavail.Status);
        Assert.Equal(WebViewFailureReason.LibraryLoadFailed, unavail.Reason);

        // Available when libohweb.so is present
        api.RuntimeAvailable = true;
        var avail = WebViewRegistry.CheckAvailability(ohosWindow, backend);
        Assert.Equal(WebViewAvailabilityStatus.Available, avail.Status);

        // Non-OhosWindow is rejected
        var (_, headlessWindow, host) = CreateTestHost();
        using (host)
        {
            var wrongWin = WebViewRegistry.CheckAvailability(headlessWindow, backend);
            Assert.Equal(WebViewAvailabilityStatus.Unavailable, wrongWin.Status);
            Assert.Equal(WebViewFailureReason.NativeHostUnsupported, wrongWin.Reason);
        }

        Assert.Equal(0, webBridge.CreateCount);
    }
}
