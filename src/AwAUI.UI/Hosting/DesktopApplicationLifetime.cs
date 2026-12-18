using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text;

namespace AwAUI.UI;

/// <summary>
/// 桌面应用生命周期（design/01 规则 5）：跟踪打开的窗口、显示主窗口、运行平台消息循环，
/// 并按 <see cref="ShutdownMode"/> 退出。窗口由应用创建，<see cref="Window.Show"/> 时登记到这里。
/// <para>
/// 关闭流程：窗口关闭 → 从 <see cref="Windows"/> 移除 → 按 <see cref="ShutdownMode"/> 决定是否退出；
/// 退出时先触发可取消的 <see cref="ShutdownRequested"/>，再关闭其余窗口（每个窗口的关闭仍可取消），
/// 最后调用 <see cref="PlatformBackend.Exit"/> 结束主循环。
/// </para>
/// </summary>
public sealed class DesktopApplicationLifetime : ApplicationLifetime, IWindowHostProvider
{
    readonly PlatformBackend _platform;
    readonly RenderBackend _renderer;
    readonly TextEngine _textEngine;
    readonly List<Window> _windows = new();
    readonly object _independentGate = new();
    readonly List<IndependentWindowHandle> _independentWindows = new();
    int _exitCode;
    bool _started;
    bool _shuttingDown;
    bool _exitRequested;

    public DesktopApplicationLifetime(PlatformBackend platform, RenderBackend renderer, TextEngine textEngine)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _textEngine = textEngine ?? throw new ArgumentNullException(nameof(textEngine));
    }

    ShutdownMode _shutdownMode = ShutdownMode.OnLastWindowClose;

    /// <summary>何时退出。默认 <see cref="ShutdownMode.OnLastWindowClose"/>。</summary>
    public ShutdownMode ShutdownMode
    {
        get => _shutdownMode;
        set
        {
            _shutdownMode = value;
            _platform.ExitOnLastWindowClose = value != ShutdownMode.OnExplicitShutdown;
        }
    }

    /// <summary>主窗口；由 <see cref="Application.OnFrameworkInitializationCompleted"/> 设置。</summary>
    public Window? MainWindow { get; set; }

    /// <summary>当前打开的窗口（按显示顺序）。</summary>
    public IReadOnlyList<Window> Windows => _windows;

    /// <summary>当前处于激活状态的窗口；应用退到后台或无激活窗口时为 null。</summary>
    public Window? ActiveWindow { get; private set; }

    /// <summary>任意受管窗口显示后触发（按窗口打开顺序）。</summary>
    public event Action<Window>? WindowOpened;

    /// <summary>任意受管窗口关闭并注销后触发。</summary>
    public event Action<Window>? WindowClosed;

    /// <summary>活跃窗口变化时触发（参数为新的 <see cref="ActiveWindow"/>，可能为 null）。</summary>
    public event Action<Window?>? ActiveWindowChanged;

    /// <summary>
    /// 退出请求（<see cref="TryShutdown"/> 与关闭最后一个窗口 / 主窗口时触发）；设置
    /// <see cref="ShutdownRequestedEventArgs.Cancel"/> 可以取消。强制 <see cref="Shutdown"/> 不触发它。
    /// 操作系统的注销 / 关机请求以后也经这里上报。
    /// </summary>
    public event Action<ShutdownRequestedEventArgs>? ShutdownRequested;

    /// <summary>尝试退出：先询问 <see cref="ShutdownRequested"/>，再关闭所有窗口；有窗口拒绝关闭时返回 false。</summary>
    public bool TryShutdown(int exitCode = 0) => DoShutdown(exitCode, force: false);

    /// <summary>强制退出：忽略 <see cref="ShutdownRequested"/> 与窗口的关闭取消。</summary>
    public override void Shutdown(int exitCode = 0) => DoShutdown(exitCode, force: true);

    /// <summary>每个窗口的宿主挂载完内容之后调用（组合根用它挂 DevTools 与帧事件）。</summary>
    internal Action<UIHost>? HostConfigured { get; set; }

    /// <summary>
    /// 独立 UI 线程窗口宿主挂载完内容之后调用，传入该独立线程自身的平台与渲染后端（避免把主线程平台/GPU 设备错传到子线程）。
    /// </summary>
    internal Action<UIHost, PlatformBackend, RenderBackend>? IndependentHostConfigured { get; set; }

    /// <summary>
    /// 独立 UI 线程的平台后端工厂（design/38，D80–D81）：由组合根（<c>AwAppBuilder</c>）或测试宿主注入；
    /// 仅在 <see cref="PlatformBackend.SupportsMultipleUiThreads"/> 为 true 时使用。
    /// </summary>
    public Func<PlatformBackend>? IndependentPlatformFactory { get; set; }

    /// <summary>
    /// 独立 UI 线程的渲染后端工厂（design/38，D81）：每个独立 UI 线程拥有独立的 GPU 设备或软件渲染后端。
    /// 未设置且主应用使用软件渲染后端时，可安全共享主应用软件渲染后端；主应用使用 GPU 渲染后端时必须由组合根提供独立 GPU/软件工厂。
    /// </summary>
    public Func<IndependentWindowRendererMode, RenderBackend>? IndependentRendererFactory { get; set; }

    /// <summary>当前桌面宿主与平台是否支持在独立 UI 线程上打开窗口。</summary>
    public bool SupportsIndependentWindowThreads =>
        _platform.SupportsMultipleUiThreads && IndependentPlatformFactory is not null;

    /// <summary>当前存活的独立 UI 线程窗口句柄快照（线程安全）。</summary>
    public IReadOnlyList<IndependentWindowHandle> IndependentWindows
    {
        get
        {
            lock (_independentGate)
                return _independentWindows.ToArray();
        }
    }

    /// <summary>
    /// 在独立 UI 线程上创建并显示一个完全隔离的窗口（design/38，D81）。
    /// <paramref name="contentFactory"/> 会在目标 UI 线程上执行，使其中创建的组件与 <see cref="State{T}"/> 绑定到目标线程。
    /// </summary>
    public Task<IndependentWindowHandle> OpenOnNewThreadAsync(
        Func<Node> contentFactory,
        IndependentWindowOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (contentFactory is null) throw new ArgumentNullException(nameof(contentFactory));
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<IndependentWindowHandle>(cancellationToken);

        var opts = options ?? new IndependentWindowOptions();
        var srcWindow = opts.Window ?? new WindowOptions();
        if (srcWindow.Owner is not null)
            throw new InvalidOperationException("An independent UI thread window cannot have a cross-thread Owner (Win32 attaches input queues across threads and can deadlock). Use Topmost and CanActivate = false instead.");
        if (srcWindow.IsModal)
            throw new InvalidOperationException("An independent UI thread window cannot be modal.");

        if (!SupportsIndependentWindowThreads)
        {
            if (!opts.FallbackToMainThreadIfUnsupported)
            {
                throw new PlatformNotSupportedException(
                    $"Independent UI thread windows are not supported on platform '{_platform.Name}' (or no IndependentPlatformFactory is configured). " +
                    "Check WindowManager.SupportsIndependentWindowThreads or set IndependentWindowOptions.FallbackToMainThreadIfUnsupported = true.");
            }
            return OpenFallbackOnMainThreadAsync(contentFactory, CloneWindowOptions(srcWindow), opts.CloseOnApplicationShutdown, cancellationToken);
        }

        var clonedWindow = CloneWindowOptions(srcWindow);
        StyleSheet[] initialStyles = SnapshotApplicationStyles();
        var readyTcs = new TaskCompletionSource<IndependentWindowHandle>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() => RunIndependentWindowThread(contentFactory, clonedWindow, opts, initialStyles, readyTcs, cancellationToken))
        {
            IsBackground = opts.IsBackgroundThread,
            Name = string.IsNullOrWhiteSpace(opts.ThreadName) ? "AwAUI.IndependentWindow" : opts.ThreadName,
        };
        if (OperatingSystem.IsWindows())
            thread.SetApartmentState(ApartmentState.STA);

        thread.Start();
        return readyTcs.Task;
    }

    Task<IndependentWindowHandle> OpenFallbackOnMainThreadAsync(
        Func<Node> contentFactory,
        WindowOptions windowOptions,
        bool closeOnShutdown,
        CancellationToken cancellationToken)
    {
        var readyTcs = new TaskCompletionSource<IndependentWindowHandle>(TaskCreationOptions.RunContinuationsAsynchronously);

        void CreateOnMainThread()
        {
            if (cancellationToken.IsCancellationRequested)
            {
                readyTcs.TrySetCanceled(cancellationToken);
                return;
            }
            try
            {
                var window = new Window(windowOptions) { Content = contentFactory() };
                var mainThreadId = Environment.CurrentManagedThreadId;
                IndependentWindowHandle? handle = null;
                handle = new IndependentWindowHandle(
                    runsOnIndependentThread: false,
                    closeOnApplicationShutdown: closeOnShutdown,
                    dispatcher: _platform.Dispatcher,
                    managedThreadId: mainThreadId,
                    postHost: action => _platform.Dispatcher.Post(() =>
                    {
                        if (!window.IsClosed && window.Host is { } h) action(h);
                    }),
                    requestClose: force => _platform.Dispatcher.Post(() =>
                    {
                        if (!window.IsClosed)
                            window.CloseCore(programmatic: true, ignoreCancel: force, WindowCloseReason.Programmatic);
                    }));

                window.Closed += _ =>
                {
                    UnregisterIndependentWindow(handle);
                    handle.MarkClosed();
                };
                RegisterIndependentWindow(handle);
                window.Show();
                readyTcs.TrySetResult(handle);
            }
            catch (Exception ex)
            {
                readyTcs.TrySetException(ex);
            }
        }

        if (_platform.Dispatcher.CheckAccess())
            CreateOnMainThread();
        else
            _platform.Dispatcher.Post(CreateOnMainThread);

        return readyTcs.Task;
    }

    void RunIndependentWindowThread(
        Func<Node> contentFactory,
        WindowOptions windowOptions,
        IndependentWindowOptions options,
        StyleSheet[] initialStyles,
        TaskCompletionSource<IndependentWindowHandle> readyTcs,
        CancellationToken cancellationToken)
    {
        PlatformBackend? threadPlatform = null;
        RenderBackend? threadRenderer = null;
        bool ownsRenderer = false;
        UIHost? host = null;
        IndependentWindowHandle? handle = null;
        int threadId = Environment.CurrentManagedThreadId;
        bool hostClosed = false;

        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                readyTcs.TrySetCanceled(cancellationToken);
                return;
            }

            threadPlatform = IndependentPlatformFactory!()
                ?? throw new InvalidOperationException("IndependentPlatformFactory returned null.");
            threadPlatform.ExitOnLastWindowClose = true;

            if (IndependentRendererFactory is { } rendererFactory)
            {
                threadRenderer = rendererFactory(options.Renderer)
                    ?? throw new InvalidOperationException("IndependentRendererFactory returned null.");
                ownsRenderer = true;
            }
            else if ((_renderer.Capabilities & BackendCapabilities.Gpu) == 0 && options.Renderer != IndependentWindowRendererMode.Gpu)
            {
                // 无状态软件渲染后端（SoftwareRenderBackend）可安全跨线程共享，不释放主应用实例
                threadRenderer = _renderer;
                ownsRenderer = false;
            }
            else
            {
                throw new InvalidOperationException(
                    "An independent UI thread window with GPU rendering requires DesktopApplicationLifetime.IndependentRendererFactory to create a per-thread GPU or software RenderBackend.");
            }

            var impl = threadPlatform.CreateWindow(windowOptions);
            host = new UIHost(impl, threadRenderer, _textEngine, threadPlatform.Dispatcher, threadPlatform.GetService<PlatformSettings>(), windowOptions);

            foreach (var sheet in initialStyles)
                if (sheet is not null) host.EnsureStyleSheet(sheet);

            var rootNode = contentFactory()
                ?? throw new InvalidOperationException("Independent window content factory returned null.");
            if (cancellationToken.IsCancellationRequested)
            {
                readyTcs.TrySetCanceled(cancellationToken);
                return;
            }

            host.Mount(rootNode);
            if (IndependentHostConfigured is not null)
                IndependentHostConfigured(host, threadPlatform, threadRenderer);
            else
                HostConfigured?.Invoke(host);

            if (cancellationToken.IsCancellationRequested)
            {
                readyTcs.TrySetCanceled(cancellationToken);
                return;
            }

            var localHost = host;
            var localPlatform = threadPlatform;
            localHost.Closed += _ => hostClosed = true;

            handle = new IndependentWindowHandle(
                runsOnIndependentThread: true,
                closeOnApplicationShutdown: options.CloseOnApplicationShutdown,
                dispatcher: localPlatform.Dispatcher,
                managedThreadId: threadId,
                postHost: action => localPlatform.Dispatcher.Post(() =>
                {
                    if (hostClosed) return;
                    action(localHost);
                }),
                requestClose: force => localPlatform.Dispatcher.Post(() =>
                {
                    if (hostClosed) return;
                    if (force) localHost.CloseApproved = true;
                    localHost.Window.Close();
                }));

            // 先登记再补采一次应用样式快照，消除启动期间 AddStyleSheet 的漏同步时间窗
            RegisterIndependentWindow(handle);
            foreach (var sheet in SnapshotApplicationStyles())
                if (sheet is not null) localHost.EnsureStyleSheet(sheet);

            impl.Show();
            readyTcs.TrySetResult(handle);

            localPlatform.Run();
        }
        catch (Exception ex)
        {
            if (!readyTcs.TrySetException(ex))
            {
                try { Console.Error.WriteLine("[AwAUI.IndependentWindow] Unhandled exception: " + ex); } catch { }
            }
        }
        finally
        {
            hostClosed = true;
            try { host?.Dispose(); } catch { }
            if (ownsRenderer)
            {
                try { threadRenderer?.Dispose(); } catch { }
            }
            if (threadPlatform is IDisposable disposablePlatform)
            {
                try { disposablePlatform.Dispose(); } catch { }
            }
            Reactive.CurrentThreadDispatcher = null;
            if (handle is not null)
            {
                UnregisterIndependentWindow(handle);
                handle.MarkClosed();
            }
        }
    }

    void RegisterIndependentWindow(IndependentWindowHandle handle)
    {
        lock (_independentGate)
            _independentWindows.Add(handle);
    }

    void UnregisterIndependentWindow(IndependentWindowHandle handle)
    {
        lock (_independentGate)
            _independentWindows.Remove(handle);
    }

    StyleSheet[] SnapshotApplicationStyles()
    {
        var app = Application.Current;
        if (app is null || app.Styles.Count == 0) return Array.Empty<StyleSheet>();
        if (_platform.Dispatcher.CheckAccess())
        {
            var arr = new StyleSheet[app.Styles.Count];
            for (int i = 0; i < arr.Length; i++) arr[i] = app.Styles[i];
            return arr;
        }
        // 非主线程调用时尽量安全拷贝快照
        try
        {
            var list = new List<StyleSheet>();
            foreach (var s in app.Styles) list.Add(s);
            return list.ToArray();
        }
        catch
        {
            return Array.Empty<StyleSheet>();
        }
    }

    internal static WindowOptions CloneWindowOptions(WindowOptions src) => new()
    {
        Title = src.Title,
        Size = src.Size,
        Resizable = src.Resizable,
        Position = src.Position,
        StartupLocation = src.StartupLocation,
        State = src.State,
        Topmost = src.Topmost,
        MinWidth = src.MinWidth,
        MinHeight = src.MinHeight,
        MaxWidth = src.MaxWidth,
        MaxHeight = src.MaxHeight,
        Icon = src.Icon,
        ShowInTaskbar = src.ShowInTaskbar,
        ShowActivated = src.ShowActivated,
        CanActivate = src.CanActivate,
        SizeToContent = src.SizeToContent,
        Owner = null,
        IsModal = false,
        TransparentBackground = src.TransparentBackground,
        Backdrop = src.Backdrop,
        CornerPreference = src.CornerPreference,
        Theme = src.Theme,
        BorderColor = src.BorderColor,
        TitleBarColor = src.TitleBarColor,
        TitleBarTextColor = src.TitleBarTextColor,
        TextAntialiasing = src.TextAntialiasing,
        AppId = src.AppId,
        Decorations = src.Decorations,
    };

    internal override IWindowHostProvider? WindowHostProvider => this;

    internal override WindowManager CreateDefaultWindowManager() => new DesktopWindowManager(this);

    // 显式实现保持 i 宿主工厂不进入公共 API；Window.Show 经 ApplicationLifetime.WindowHostProvider 调用。
    UIHost IWindowHostProvider.CreateHost(Window window)
    {
        var impl = _platform.CreateWindow(window.Options);
        return new UIHost(impl, _renderer, _textEngine, _platform.Dispatcher, _platform.GetService<PlatformSettings>(), window.Options) { TopLevel = window };
    }

    internal override void OnHostReady(UIHost host) => HostConfigured?.Invoke(host);

    internal override void Register(Window window)
    {
        if (!_windows.Contains(window)) _windows.Add(window);
    }

    internal override void NotifyOpened(Window window)
    {
        if (window.IsActive)
            SetActiveWindow(window);
        WindowOpened?.Invoke(window);
    }

    internal override void OnWindowActivationChanged(Window window, bool activated)
    {
        if (activated)
        {
            if (!window.IsClosed && _windows.Contains(window))
                SetActiveWindow(window);
        }
        else if (ReferenceEquals(ActiveWindow, window))
        {
            SetActiveWindow(null);
        }
    }

    internal override void Unregister(Window window)
    {
        if (!_windows.Remove(window)) return;

        if (ReferenceEquals(ActiveWindow, window))
        {
            Window? fallback = null;
            for (int i = _windows.Count - 1; i >= 0; i--)
            {
                var candidate = _windows[i];
                if (!candidate.IsClosed && candidate.IsVisible && candidate.IsActive)
                {
                    fallback = candidate;
                    break;
                }
            }
            SetActiveWindow(fallback);
        }

        WindowClosed?.Invoke(window);

        if (_shuttingDown || _exitRequested) return;
        if (ShutdownMode == ShutdownMode.OnLastWindowClose && _windows.Count == 0)
            TryShutdown();
        else if (ShutdownMode == ShutdownMode.OnMainWindowClose && ReferenceEquals(window, MainWindow))
            TryShutdown();
    }

    internal override void NotifyStyleSheetAdded(StyleSheet sheet)
    {
        foreach (var window in _windows.ToArray())
            window.Host?.AddStyleSheet(sheet);
        foreach (var independent in IndependentWindows)
        {
            if (independent.RunsOnIndependentThread)
                independent.Post(host => host.EnsureStyleSheet(sheet));
        }
    }

    internal override void NotifyStyleSheetRemoved(StyleSheet sheet)
    {
        foreach (var window in _windows.ToArray())
            window.Host?.RemoveStyleSheet(sheet);
        foreach (var independent in IndependentWindows)
        {
            if (independent.RunsOnIndependentThread)
                independent.Post(host => host.RemoveStyleSheet(sheet));
        }
    }

    void SetActiveWindow(Window? window)
    {
        if (ReferenceEquals(ActiveWindow, window)) return;
        ActiveWindow = window;
        ActiveWindowChanged?.Invoke(window);
    }

    internal override int Start()
    {
        if (_started) throw new InvalidOperationException("The application lifetime has already started.");
        _started = true;
        _platform.ExitOnLastWindowClose = _shutdownMode != ShutdownMode.OnExplicitShutdown;

        RaiseStartup(new StartupEventArgs(Args));

        if (!_exitRequested)
        {
            if (MainWindow is { } main)
                main.Show();
            else if (_windows.Count == 0 && ShutdownMode != ShutdownMode.OnExplicitShutdown)
                _exitRequested = true; // 没有主窗口也没有已显示的窗口：没有可运行的东西
        }

        if (!_exitRequested) _platform.Run();

        var exit = new ExitEventArgs(_exitCode);
        RaiseExit(exit);
        _exitCode = exit.ExitCode;
        return _exitCode;
    }

    bool DoShutdown(int exitCode, bool force)
    {
        if (_exitRequested) return true;
        if (_shuttingDown) return false;

        _shuttingDown = true;
        try
        {
            if (!force)
            {
                var args = new ShutdownRequestedEventArgs();
                ShutdownRequested?.Invoke(args);
                if (args.Cancel) return false;
            }

            var snapshot = _windows.ToArray();
            for (int i = snapshot.Length - 1; i >= 0; i--)
            {
                var window = snapshot[i];
                if (window.IsClosed) continue;
                if (!window.CloseCore(programmatic: true, ignoreCancel: force, WindowCloseReason.ApplicationShutdown) && !force)
                    return false;
            }

            if (!force && _windows.Count > 0) return false; // 某个窗口取消了关闭

            ShutdownIndependentWindows();

            _exitCode = exitCode;
            _exitRequested = true;
            _platform.Exit();
            return true;
        }
        finally
        {
            _shuttingDown = false;
        }
    }

    void ShutdownIndependentWindows()
    {
        var snapshot = IndependentWindows;
        if (snapshot.Count == 0) return;

        List<Task>? closing = null;
        for (int i = snapshot.Count - 1; i >= 0; i--)
        {
            var handle = snapshot[i];
            if (handle.IsClosed || !handle.CloseOnApplicationShutdown) continue;
            if (!handle.RunsOnIndependentThread) continue; // 主线程降级窗口已随 _windows 关闭
            (closing ??= new List<Task>()).Add(handle.CloseAsync(force: true));
        }

        if (closing is { Count: > 0 })
        {
            try { Task.WhenAll(closing).Wait(TimeSpan.FromSeconds(2)); }
            catch { }
        }
    }
}

/// <summary>退出请求参数。</summary>
public sealed class ShutdownRequestedEventArgs
{
    /// <summary>设为 true 取消退出（例如有未保存的文档）。</summary>
    public bool Cancel { get; set; }
}
