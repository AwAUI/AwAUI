using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.Threading;
using AwAUI.UI;

namespace AwAUI.Desktop;

/// <summary>
/// 桌面应用的托管组合根（design/01 规则 5）：应用只描述界面与配置，平台后端、渲染后端与文本引擎在这里装配。
/// <para>
/// 应用通过 <c>AwAUI.Desktop.Windows / macOS / Linux</c> 元包注入的启动注册钩子注册当前平台后端
/// （仓库内示例与冒烟测试也使用同一条路径，AwAUI.Desktop 本身始终平台中立）。
/// </para>
/// <para>
/// 不写任何配置时的默认值：平台按当前 OS 自动选择；GPU 渲染（设备不可用时各后端自动回退软件渲染，
/// <c>--software</c> 或 <c>AWAUI_RENDERER=software</c> 强制软件渲染）；系统字体文本引擎；
/// 没有主题通过 <see cref="AppTheme"/> 接管外观时套用 Fluent 主题。只有偏离默认值时才需要调用对应的 <c>Use*</c> 方法。
/// </para>
/// <example>
/// <code>
/// using AwAUI.Desktop;
///
/// AwAppBuilder.Create().Run&lt;App&gt;(args);
/// </code>
/// </example>
/// <para>构建器是单次使用的：<see cref="Run{TApp}(string[])"/> 返回后释放它自己创建的渲染后端；外部通过
/// <see cref="UseRenderer"/> 传入的后端仍由调用方负责释放。</para>
/// </summary>
public sealed class AwAppBuilder : AppBuilder<AwAppBuilder>, IApplicationRunner
{
    ShutdownMode _shutdownMode = ShutdownMode.OnLastWindowClose;
    PlatformBackend? _platform;
    Func<PlatformBackend>? _independentPlatformFactory;
    bool _explicitPlatform;
    bool _ownsPlatform;
    bool? _preferGpu;
    // 实现只在 UseSingleInstance() 里构造，其余代码只经接口调用：没有启用单实例的应用里不存在任何实现，
    // NativeAOT 才能裁掉 SingleInstanceGuard 以及它依赖的套接字与命名管道
    ISingleInstanceSession? _singleInstance;

    AwAppBuilder()
    {
    }

    /// <summary>创建构建器。所有装配项都有默认值：平台按目标 OS、GPU 渲染（自动回退软件）、系统字体文本引擎、Fluent 主题。</summary>
    public static AwAppBuilder Create() => new();

    /// <summary>按构建期选定的目标平台创建窗口后端（默认行为，通常不需要调用）。Windows / macOS / Linux 之外的目标会抛
    /// <see cref="PlatformNotSupportedException"/>，此时请改用 <see cref="UsePlatform"/>。</summary>
    [Obsolete("Platform detection is the default; remove the call. To undo an earlier UsePlatform(...), create a new builder.")]
    public AwAppBuilder UsePlatformDetect()
    {
        ThrowIfDisposed();
        ReplaceOwnedPlatform(DesktopPlatform.Create());
        _explicitPlatform = false;
        return this;
    }

    /// <summary>显式指定平台后端（自定义平台、测试与无窗口宿主使用）。</summary>
    public AwAppBuilder UsePlatform(PlatformBackend platform)
    {
        ThrowIfDisposed();
        if (_ownsPlatform && _platform is IDisposable disposable) disposable.Dispose();
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _ownsPlatform = false;
        _explicitPlatform = true;
        return this;
    }

    /// <summary>
    /// 声明应用自行负责窗口装饰（如 <see cref="WindowDecorations.ExtendClientArea"/> / <see cref="WindowDecorations.None"/>）：
    /// 在 Linux 上即使 Wayland 合成器不提供服务端装饰协议（如 GNOME / Mutter），也优先保留原生 Wayland，
    /// 不再为获取系统标题栏而回退到 XWayland / X11。Wayland 不可连接时仍按默认规则回退 X11，
    /// 显式环境变量 <c>AWAUI_LINUX_BACKEND=framebuffer|fbdev|x11|wayland</c> 仍始终优先；Windows 与 macOS 上为空操作。
    /// </summary>
    public AwAppBuilder UseClientSideWindowDecorations(bool enable = true)
    {
        ThrowIfDisposed();
        DesktopPlatform.PreferWaylandWithoutServerDecorations = enable;
        return this;
    }

    /// <summary>
    /// 显式指定独立 UI 线程窗口的平台后端工厂（design/38，D80–D81，供自定义平台或 Headless 测试使用）。
    /// 使用 <see cref="UsePlatformDetect"/> 时自动默认绑定为当前桌面平台工厂，无需手动配置。
    /// </summary>
    public AwAppBuilder UseIndependentPlatformFactory(Func<PlatformBackend> factory)
    {
        ThrowIfDisposed();
        _independentPlatformFactory = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <summary>
    /// 强制使用软件渲染后端。默认是 GPU 渲染；只想临时切换时不需要改代码，
    /// 用 <c>--software</c> 参数或 <c>AWAUI_RENDERER=software</c> 环境变量即可。
    /// </summary>
    public AwAppBuilder UseSoftwareRenderer()
    {
        ThrowIfDisposed();
        _preferGpu = false;
        ClearOwnedRenderer();
        return this;
    }

    /// <summary>
    /// 使用目标平台的 GPU 渲染后端（默认行为，通常不需要调用）：Windows → Direct3D 11，macOS → Metal，
    /// Linux → OpenGL ES 3（EGL），使用 Linux 桌面包时也可设置 <c>AWAUI_RENDERER=vulkan</c> 选择 Vulkan。
    /// 设备不可用（没有驱动、远程会话、环境变量禁用）时各后端自己退回软件渲染，所以调用总是成功；
    /// 运行中设备丢失同样退回软件渲染。Linux 的 EGL 和 Vulkan 设备在拿到首个窗口表面后才创建，
    /// 初始化失败经 <see cref="RenderBackend.Degraded"/> 上报并退回软件。<c>--software</c> 参数与
    /// <c>AWAUI_RENDERER=software</c> 同样生效。只需要软件渲染的 NativeAOT 发布可设置 MSBuild 属性
    /// <c>AwAUIGpuRenderer=false</c>，由裁剪去掉 GPU 后端的代码。
    /// </summary>
    public AwAppBuilder UseGpuRenderer()
    {
        ThrowIfDisposed();
        _preferGpu = true;
        ClearOwnedRenderer();
        return this;
    }

    /// <summary>按 <paramref name="preferGpu"/> 在 GPU 渲染后端与软件渲染后端之间切换。</summary>
    public AwAppBuilder UseGpuRenderer(bool preferGpu) =>
        preferGpu ? UseGpuRenderer() : UseSoftwareRenderer();

    /// <summary>宿主创建完成后的额外配置，并暴露组合根装配的平台、渲染后端与文本引擎（例如附加内嵌 DevTools 面板）。</summary>
    public AwAppBuilder ConfigureHost(Action<UIHost, DesktopHostContext> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        // 桌面宿主总是以 DesktopHostContext 配置，包装成基类的上下文回调以保持与其他回调的登记顺序
        return ConfigureHost((UIHost host, AppHostContext context) => configure(host, (DesktopHostContext)context));
    }

    /// <summary>
    /// 设置应用标识（推荐反向 DNS，例如 <c>com.example.app</c>，design/59）：决定首选项目录、钥匙串服务名、
    /// 凭据管理器前缀、单实例通道与 Windows 未打包应用的通知 AUMID；同时作为主窗口的
    /// <see cref="WindowOptions.AppId"/>（未显式设置时）。
    /// </summary>
    public AwAppBuilder UseAppId(string appId)
    {
        ThrowIfDisposed();
        DesktopServices.AppId = appId;
        WindowOptions.AppId ??= appId;
        return this;
    }

    /// <summary>
    /// 设置应用标识以及可选的应用显示名称与图标路径 / URI（用于 Windows 未打包应用系统通知注册
    /// <c>DisplayName</c> / <c>IconUri</c>）。
    /// </summary>
    public AwAppBuilder UseAppId(string appId, string? displayName, string? iconUri = null)
    {
        UseAppId(appId);
        if (displayName is not null) DesktopServices.AppDisplayName = displayName;
        if (iconUri is not null) DesktopServices.AppIconUri = iconUri;
        return this;
    }

    /// <summary>
    /// 启用单实例（design/59，D94）：已有主实例运行时，本进程把启动参数转发给主实例后直接返回退出码 0，不创建窗口。
    /// 主实例在 UI 线程上把转发的参数解析为 Deep Link / 文件激活（<see cref="IAppActivationService.Activated"/>），
    /// 调用 <paramref name="onSecondaryInstance"/>，并按 <paramref name="activateMainWindow"/> 把主窗口带到前台。
    /// </summary>
    /// <param name="appId">单实例通道标识；为 null 时使用 <see cref="DesktopServices.AppId"/>（见 <see cref="UseAppId"/>）。</param>
    /// <param name="onSecondaryInstance">主实例收到副实例转发时在 UI 线程上的回调。</param>
    /// <param name="activateMainWindow">收到转发时是否还原并激活主窗口。</param>
    public AwAppBuilder UseSingleInstance(string? appId = null, Action<SingleInstanceActivation>? onSecondaryInstance = null, bool activateMainWindow = true)
    {
        ThrowIfDisposed();
        _singleInstance = new SingleInstanceSession(appId, onSecondaryInstance, activateMainWindow);
        return this;
    }

    /// <summary>设置桌面生命周期的退出策略（默认最后一个窗口关闭时退出）。</summary>
    public AwAppBuilder UseShutdownMode(ShutdownMode mode)
    {
        ThrowIfDisposed();
        _shutdownMode = mode;
        return this;
    }

    /// <summary>创建窗口与宿主、加入样式表并挂载根组件；不进入消息循环（测试与自定义宿主使用）。</summary>
    public UIHost CreateHost(Node root)
    {
        ThrowIfDisposed();
        if (root is null) throw new ArgumentNullException(nameof(root));

        var platform = EnsurePlatform();
        return AwApp.CreateHost(platform, WindowOptions, EnsureRenderer(), EnsureTextEngine(platform), root, ConfigurePrimaryHost, new List<StyleSheet>(StyleSheets).ToArray());
    }

    /// <summary>
    /// 启动应用：创建 <typeparamref name="TApp"/>、注入生命周期与应用样式表，依次调用
    /// <see cref="Application.Initialize"/>、<see cref="Application.OnFrameworkInitializationCompleted"/>，
    /// 显示主窗口并运行消息循环，最后调用 <see cref="Application.OnExit"/>；返回退出码。
    /// </summary>
    /// <remarks>
    /// 应用类必须是 <see cref="Application"/> 的可构造子类；窗口 / 主窗口由应用在
    /// <see cref="Application.OnFrameworkInitializationCompleted"/> 里创建，构建器不猜窗口结构。
    /// </remarks>
    public int Run<TApp>(params string[] args) where TApp : Application, new()
    {
        ThrowIfDisposed();
        return RunApplication(new TApp(), args);
    }

    /// <summary>
    /// 最简入口：不需要 <see cref="Application"/> 子类，直接把 <typeparamref name="TRoot"/> 作为主窗口内容运行，返回退出码。
    /// 例如 <c>AwAppBuilder.Create().Run&lt;MainPage&gt;(args)</c>。
    /// </summary>
    /// <remarks>
    /// 根节点在 UI 线程上、平台初始化完成后才构造。主窗口从 <see cref="UseWindow"/> / <see cref="UseWindowOptions"/> 的设置出发，
    /// 未改过的标题取入口程序集名，未指定位置时居中显示；<paramref name="configureWindow"/> 最后执行，可以覆盖这些默认值。
    /// 需要多窗口、托盘或自定义生命周期时改用 <see cref="Run{TApp}(string[])"/>。
    /// </remarks>
    /// <param name="args">启动参数；为 null 或空时取进程命令行。</param>
    /// <param name="configureWindow">主窗口选项的最终调整。</param>
    public int Run<TRoot>(string[]? args = null, Action<WindowOptions>? configureWindow = null) where TRoot : Node, new()
    {
        ThrowIfDisposed();
        return RunApplication(CreateRootApplication<TRoot>(configureWindow), args ?? Array.Empty<string>());
    }

    /// <summary>
    /// 与 <see cref="Run{TRoot}(string[], Action{WindowOptions})"/> 相同，但主视图由 <paramref name="createMainView"/> 创建：
    /// 页面需要构造参数，或需要平台服务（托盘、全局热键、剪贴板等）时使用。工厂在 UI 线程上、平台与渲染后端就绪后调用，
    /// <see cref="AppHostContext.Platform"/> 就是本应用的平台对象。
    /// </summary>
    public int Run(string[]? args, Func<AppHostContext, Node> createMainView, Action<WindowOptions>? configureWindow = null)
    {
        ThrowIfDisposed();
        if (createMainView is null) throw new ArgumentNullException(nameof(createMainView));
        return RunApplication(
            CreateRootApplication(() => createMainView(PrimaryContext()), configureWindow),
            args ?? Array.Empty<string>());
    }

    /// <summary>启动一个已经构造好的应用实例（测试与工厂使用）。</summary>
    public int RunApplication(Application application, params string[] args)
    {
        ThrowIfDisposed();
        if (application is null) throw new ArgumentNullException(nameof(application));

        var arguments = ResolveArguments(args);
        var singleInstance = _singleInstance;
        // 先于窗口与渲染器创建判定：副实例只转发参数，不初始化任何 UI
        if (singleInstance is not null && !singleInstance.TryEnter(arguments))
        {
            Console.Error.WriteLine($"[AwAUI] Single-instance lock held for '{singleInstance.EffectiveAppId}': forwarded startup arguments to the running instance and exiting.");
            singleInstance.Dispose();
            Dispose();
            return 0;
        }

        // 启动期并行预热：macOS Metal 设备与核心 2D PSO 初始化、默认样式表解析、Fluent 样式表解析均不依赖 AppKit 主线程，
        // 拆成独立后台任务并行执行，与 MacPlatform / CreateWindow 重叠，最大限度缩短冷启动到首帧耗时。
        bool isMac = RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
        Task<RenderBackend>? parallelRenderer = null;
        if (Renderer is null && !_explicitPlatform && (_preferGpu ?? true) && isMac)
            parallelRenderer = Task.Run(static () => DesktopPlatform.CreateRenderer(preferGpu: true));
        bool warmFluent = AppTheme.Current is null;
        _ = Task.Run(static () => { _ = DefaultStyleSheet.Sheet; });
        if (warmFluent)
            _ = Task.Run(static () => { _ = FluentTheme.StyleSheet; });

        var platform = EnsurePlatform();
        var textEngine = EnsureTextEngine(platform);
        // 后台预热系统 UI 字体（CoreText + OpenType 表解析），此时 MacPlatform 已在主线程完成 AppKit/UIFoundation 初始化。
        if (isMac && !_explicitPlatform)
        {
            var fonts = textEngine.Fonts;
            _ = Task.Run(() => { _ = fonts.Match(new FontQuery("system-ui")); });
        }
        if (parallelRenderer is not null)
            ReplaceOwnedRenderer(parallelRenderer.GetAwaiter().GetResult());
        var renderer = EnsureRenderer();
        var activation = platform.GetService<DesktopAppActivationService>();
        activation?.SetInitialArguments(arguments);
        var lifetime = new DesktopApplicationLifetime(platform, renderer, textEngine)
        {
            Args = args ?? Array.Empty<string>(),
            ShutdownMode = _shutdownMode,
            IndependentPlatformFactory = _independentPlatformFactory ?? (!_explicitPlatform && platform.SupportsMultipleUiThreads ? DesktopPlatform.Create : null),
            IndependentRendererFactory = mode => CreateIndependentRenderer(renderer, mode, CacheOptions),
        };
        lifetime.HostConfigured = ConfigurePrimaryHost;
        lifetime.IndependentHostConfigured = ConfigureIndependentHost;

        try
        {
            Application.SetCurrent(application);
            application.Lifetime = lifetime;
            PrepareApplication(application);

            application.Initialize();
            application.OnFrameworkInitializationCompleted();
            singleInstance?.Attach(platform.Dispatcher, activation, () => lifetime.MainWindow);
            var exitCode = lifetime.Start();
            application.OnExit(exitCode);
            return exitCode;
        }
        finally
        {
            singleInstance?.Dispose();
            Application.ClearCurrent(application);
            Dispose();
        }
    }

    /// <summary>
    /// 冷启动参数：显式传入的 <c>args</c> 优先；未传入且使用自动检测的桌面平台时取进程命令行
    /// （<c>Run&lt;App&gt;()</c> 常被无参调用）。显式 <see cref="UsePlatform"/> 的测试 / 自定义宿主不读取进程命令行。
    /// </summary>
    string[] ResolveArguments(string[]? args)
    {
        if (args is { Length: > 0 }) return args;
        if (_explicitPlatform) return Array.Empty<string>();
        var all = Environment.GetCommandLineArgs();
        return all.Length > 1 ? all[1..] : Array.Empty<string>();
    }

    /// <summary>单实例会话的裁剪接缝（见 <see cref="_singleInstance"/>）。</summary>
    interface ISingleInstanceSession : IDisposable
    {
        /// <summary>实际使用的单实例通道标识。</summary>
        string EffectiveAppId { get; }

        /// <summary>成为主实例时返回 true；已有主实例时把参数转发给它并返回 false。</summary>
        bool TryEnter(string[] arguments);

        /// <summary>UI 已就绪：此后在 UI 线程上投递转发，并补投此前排队的。</summary>
        void Attach(IDispatcher dispatcher, DesktopAppActivationService? activation, Func<Window?> mainWindow);
    }

    /// <summary>
    /// 把 IPC 线程上收到的副实例转发切回 UI 线程；UI 就绪前收到的转发先排队，避免在启动窗口期丢失。
    /// </summary>
    sealed class SingleInstanceSession(string? appId, Action<SingleInstanceActivation>? callback, bool activateMainWindow) : ISingleInstanceSession
    {
        readonly object _gate = new();
        readonly List<SingleInstanceActivation> _pending = new();
        SingleInstanceGuard? _guard;
        IDispatcher? _dispatcher;
        DesktopAppActivationService? _activation;
        Func<Window?>? _mainWindow;

        public string EffectiveAppId => appId ?? DesktopServices.AppId;

        public bool TryEnter(string[] arguments)
        {
            _guard = SingleInstanceGuard.TryAcquire(EffectiveAppId, arguments, Receive);
            return _guard.IsPrimaryInstance;
        }

        public void Dispose() => _guard?.Dispose();

        void Receive(SingleInstanceActivation activation)
        {
            IDispatcher? dispatcher;
            lock (_gate)
            {
                dispatcher = _dispatcher;
                if (dispatcher is null)
                {
                    _pending.Add(activation);
                    return;
                }
            }
            dispatcher.Post(() => Deliver(activation));
        }

        public void Attach(IDispatcher dispatcher, DesktopAppActivationService? activation, Func<Window?> mainWindow)
        {
            SingleInstanceActivation[] pending;
            lock (_gate)
            {
                _activation = activation;
                _mainWindow = mainWindow;
                _dispatcher = dispatcher;
                pending = _pending.ToArray();
                _pending.Clear();
            }
            foreach (var item in pending)
                dispatcher.Post(() => Deliver(item));
        }

        void Deliver(SingleInstanceActivation activation)
        {
            _activation?.NotifyCommandLine(activation.Arguments);
            callback?.Invoke(activation);
            if (activateMainWindow) _mainWindow?.Invoke()?.BringToFront();
        }
    }

    /// <summary>
    /// 单窗口兼容入口：把 <paramref name="root"/> 作为主窗口内容，按 <see cref="UseWindowOptions"/> 的设置显示。
    /// 新代码请用 <see cref="Run{TRoot}(string[], Action{WindowOptions})"/>（单窗口）或 <see cref="Run{TApp}(string[])"/>（自定义应用）。
    /// </summary>
    [Obsolete("Use Run<TRoot>(args) for a parameterless root, or Run(args, context => root) to pass a constructed view.")]
    public int Run(Node root)
    {
        ThrowIfDisposed();
        if (root is null) throw new ArgumentNullException(nameof(root));
        return RunApplication(new SingleWindowApplication(() => root, WindowOptions), Array.Empty<string>());
    }

    DesktopHostContext PrimaryContext()
    {
        var platform = EnsurePlatform();
        return new DesktopHostContext(platform, EnsureRenderer(), EnsureTextEngine(platform));
    }

    void ConfigurePrimaryHost(UIHost host) =>
        ConfigureHostInstance(host, PrimaryContext());

    void ConfigureIndependentHost(UIHost host, PlatformBackend threadPlatform, RenderBackend threadRenderer) =>
        ConfigureHostInstance(host, new DesktopHostContext(threadPlatform, threadRenderer, EnsureTextEngine(threadPlatform)), primary: false);

    /// <summary>
    /// 默认渲染后端：自动检测的桌面平台用 GPU（不可用时各后端自动回退软件渲染，<c>--software</c> 强制软件）；
    /// 显式 <see cref="UsePlatform"/> 的自定义平台 / 无窗口宿主没有对应的 GPU 表面，用软件渲染。
    /// </summary>
    RenderBackend EnsureRenderer()
    {
        if (Renderer is null)
        {
            bool wantGpu = !_explicitPlatform && (_preferGpu ?? true);
            ReplaceOwnedRenderer(wantGpu
                ? DesktopPlatform.CreateRenderer(preferGpu: true)
                : new SoftwareRenderBackend());
        }
        ApplyCacheOptions(Renderer!);
        return Renderer!;
    }

    PlatformBackend EnsurePlatform()
    {
        if (_platform is null) ReplaceOwnedPlatform(DesktopPlatform.Create());
        return _platform!;
    }

    void ReplaceOwnedPlatform(PlatformBackend platform)
    {
        if (_ownsPlatform && _platform is IDisposable disposable) disposable.Dispose();
        _platform = platform;
        _ownsPlatform = true;
    }

    static RenderBackend CreateIndependentRenderer(RenderBackend primaryRenderer, IndependentWindowRendererMode mode, RenderCacheOptions? cacheOptions)
    {
        var renderer = mode switch
        {
            IndependentWindowRendererMode.Software => new SoftwareRenderBackend(),
            IndependentWindowRendererMode.Gpu => DesktopPlatform.CreateRenderer(preferGpu: true),
            _ => (primaryRenderer.Capabilities & BackendCapabilities.Gpu) != 0
                ? DesktopPlatform.CreateRenderer(preferGpu: true)
                : new SoftwareRenderBackend(),
        };
        if (cacheOptions is not null) renderer.ConfigureCacheOptions(cacheOptions);
        return renderer;
    }

    /// <summary>兼容 <see cref="Run(Node)"/>：初始化完成时把根节点按原样的窗口选项放进主窗口。</summary>
    sealed class SingleWindowApplication : Application
    {
        readonly Func<Node> _root;
        readonly WindowOptions _options;

        public SingleWindowApplication(Func<Node> root, WindowOptions options)
        {
            _root = root;
            _options = options;
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (Lifetime is not DesktopApplicationLifetime lifetime)
                throw new InvalidOperationException("The single-window entry point requires a desktop application lifetime.");
            var options = _options.Clone();
            lifetime.MainWindow = new Window(options) { Content = _root() };
        }
    }

    /// <summary>释放构建器创建的资源：它自己创建的渲染后端（基类）与平台后端。</summary>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        if (_ownsPlatform && _platform is IDisposable disposablePlatform) disposablePlatform.Dispose();
        _platform = null;
        _ownsPlatform = false;
    }
}

/// <summary>传递给 <see cref="AwAppBuilder.ConfigureHost(Action{UIHost, DesktopHostContext})"/> 的组合根上下文。</summary>
public sealed class DesktopHostContext : AppHostContext
{
    internal DesktopHostContext(PlatformBackend platform, RenderBackend renderer, TextEngine textEngine)
        : base(platform, renderer, textEngine)
    {
    }
}
