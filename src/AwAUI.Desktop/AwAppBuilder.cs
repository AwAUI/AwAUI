using System;
using System.Collections.Generic;
using System.IO;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;

namespace AwAUI.Desktop;

/// <summary>
/// 桌面应用的托管组合根（design/01 规则 5）：应用只描述界面与配置，平台后端、渲染后端与文本引擎在这里装配。
/// <para>
/// 应用通过 <c>AwAUI.Desktop.Windows / macOS / Linux</c> 元包注入的启动注册钩子注册当前平台后端
/// （仓库内示例与冒烟测试也使用同一条路径，AwAUI.Desktop 本身始终平台中立）。
/// </para>
/// <example>
/// <code>
/// using AwAUI.Desktop;
///
/// AwAppBuilder.Create()
///     .UsePlatformDetect()
///     .UseSoftwareRenderer()
///     .UseDefaultTextEngine()
///     .UseStyleSheetFile("Styles/app.css")
///     .Run&lt;App&gt;();
/// </code>
/// </example>
/// <para>构建器是单次使用的：<see cref="Run{TApp}()"/> 返回后释放它自己创建的渲染后端；外部通过
/// <see cref="UseRenderer"/> 传入的后端仍由调用方负责释放。</para>
/// </summary>
public sealed class AwAppBuilder : IDisposable
{
    readonly List<StyleSheet> _styleSheets = new();
    WindowOptions _options = new();
    ShutdownMode _shutdownMode = ShutdownMode.OnLastWindowClose;
    PlatformBackend? _platform;
    Func<PlatformBackend>? _independentPlatformFactory;
    bool _explicitPlatform;
    bool _ownsPlatform;
    RenderBackend? _renderer;
    RenderCacheOptions? _cacheOptions;
    TextEngine? _textEngine;
    // DevTools 用延迟委托保存：未调用 UseDevTools 时，对 EnableDevTools 的引用在裁剪阶段不可达，
    // 整个 Diagnostics / 协议栈不会进入 NativeAOT 产物。
    Action<UIHost>? _devToolsConfigure;
    Action<UIHost>? _configureHost;
    Action<UIHost, DesktopHostContext>? _configureHostWithContext;
    Action<FontCollection>? _configureFonts;
    bool _inlineFormatting;
    bool _ownsRenderer;
    bool _tableLayout;
    bool _disposed;

    AwAppBuilder()
    {
    }

    /// <summary>创建构建器。所有装配项都有默认值：平台按目标 OS、软件渲染、系统字体文本引擎。</summary>
    public static AwAppBuilder Create() => new();

    /// <summary>按构建期选定的目标平台创建窗口后端。Windows / macOS / Linux 之外的目标会抛
    /// <see cref="PlatformNotSupportedException"/>，此时请改用 <see cref="UsePlatform"/>。</summary>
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
    /// 显式指定独立 UI 线程窗口的平台后端工厂（design/38，D80–D81，供自定义平台或 Headless 测试使用）。
    /// 使用 <see cref="UsePlatformDetect"/> 时自动默认绑定为当前桌面平台工厂，无需手动配置。
    /// </summary>
    public AwAppBuilder UseIndependentPlatformFactory(Func<PlatformBackend> factory)
    {
        ThrowIfDisposed();
        _independentPlatformFactory = factory ?? throw new ArgumentNullException(nameof(factory));
        return this;
    }

    /// <summary>使用软件渲染后端（默认）。</summary>
    public AwAppBuilder UseSoftwareRenderer()
    {
        ThrowIfDisposed();
        ReplaceOwnedRenderer(new SoftwareRenderBackend());
        return this;
    }

    /// <summary>
    /// 使用目标平台的 GPU 渲染后端（可选，默认仍是软件渲染）：Windows → Direct3D 11，macOS → Metal，Linux → OpenGL ES 3（EGL）。
    /// 设备不可用（没有驱动、远程会话、环境变量禁用）时各后端自己退回软件渲染，所以调用总是成功；
    /// 运行中设备丢失同样退回软件渲染。Linux 的 EGL 设备在拿到窗口表面后才创建（EGLDisplay 必须与窗口共享），
    /// 初始化失败经 <see cref="RenderBackend.Degraded"/> 上报并退回软件。裁剪 / NativeAOT 下不调用本方法就不会带上 GPU 后端的代码。
    /// </summary>
    public AwAppBuilder UseGpuRenderer()
    {
        ThrowIfDisposed();
        ReplaceOwnedRenderer(DesktopPlatform.CreateRenderer(preferGpu: true));
        return this;
    }

    /// <summary>按 <paramref name="preferGpu"/> 在 GPU 渲染后端与软件渲染后端之间切换。</summary>
    public AwAppBuilder UseGpuRenderer(bool preferGpu) =>
        preferGpu ? UseGpuRenderer() : UseSoftwareRenderer();

    /// <summary>使用调用方提供的渲染后端（GPU 后端等）；构建器不负责释放它。</summary>
    public AwAppBuilder UseRenderer(RenderBackend renderer)
    {
        ThrowIfDisposed();
        if (renderer is null) throw new ArgumentNullException(nameof(renderer));
        if (_ownsRenderer) _renderer?.Dispose();
        _renderer = renderer;
        _ownsRenderer = false;
        return this;
    }

    /// <summary>配置渲染后端的 GPU / 光栅资源缓存预算（例如工控机或低显存设备上限制离屏图片与保留层显存占用）。</summary>
    public AwAppBuilder UseRenderCacheOptions(RenderCacheOptions options)
    {
        ThrowIfDisposed();
        if (options is null) throw new ArgumentNullException(nameof(options));
        _cacheOptions = options.Clone();
        return this;
    }

    /// <summary>增量配置渲染后端的 GPU / 光栅资源缓存预算。</summary>
    public AwAppBuilder UseRenderCacheOptions(Action<RenderCacheOptions> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        _cacheOptions ??= new RenderCacheOptions();
        configure(_cacheOptions);
        return this;
    }

    /// <summary>使用系统字体与默认整形器创建文本引擎（默认）。</summary>
    public AwAppBuilder UseDefaultTextEngine()
    {
        ThrowIfDisposed();
        _textEngine = CreateDefaultTextEngine();
        return this;
    }

    /// <summary>在默认字体集合（含系统字体）上追加自定义字体或通用字体族映射（可多次调用，按注册顺序生效）。</summary>
    public AwAppBuilder ConfigureFonts(Action<FontCollection> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        _configureFonts += configure;
        _textEngine = null;
        return this;
    }

    /// <summary>使用调用方提供的文本引擎。</summary>
    public AwAppBuilder UseTextEngine(TextEngine textEngine)
    {
        ThrowIfDisposed();
        _textEngine = textEngine ?? throw new ArgumentNullException(nameof(textEngine));
        return this;
    }

    /// <summary>设置兼容 <see cref="Run(Node)"/> 的窗口选项（标题、初始大小、是否可缩放、装饰方式）。</summary>
    public AwAppBuilder UseWindowOptions(WindowOptions options)
    {
        ThrowIfDisposed();
        _options = options ?? throw new ArgumentNullException(nameof(options));
        return this;
    }

    /// <summary>在兼容 <see cref="Run(Node)"/> 的默认窗口选项上做增量配置。</summary>
    public AwAppBuilder UseWindow(Action<WindowOptions> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        configure(_options);
        return this;
    }

    /// <summary>加入一张已解析的样式表，按加入顺序进入级联。</summary>
    public AwAppBuilder UseStyleSheet(StyleSheet sheet)
    {
        ThrowIfDisposed();
        _styleSheets.Add(sheet ?? throw new ArgumentNullException(nameof(sheet)));
        return this;
    }

    /// <summary>解析并加入一段 CSS 文本。</summary>
    public AwAppBuilder UseStyleSheet(string css, string sourceName = "app.css")
    {
        ThrowIfDisposed();
        if (css is null) throw new ArgumentNullException(nameof(css));
        _styleSheets.Add(StyleSheet.Parse(css, sourceName));
        return this;
    }

    /// <summary>从文件读取并加入样式表（源名取文件名）。</summary>
    public AwAppBuilder UseStyleSheetFile(string path)
    {
        ThrowIfDisposed();
        if (path is null) throw new ArgumentNullException(nameof(path));
        _styleSheets.Add(StyleSheet.Parse(File.ReadAllText(path), Path.GetFileName(path)));
        return this;
    }

    /// <summary>为每个窗口启用 DevTools（F12 拾取元素；可按需在 WebSocket 上监听）。当 <c>AwAUI.Diagnostics.Enabled</c> 特性开关关闭时自动跳过以便 NativeAOT 裁剪。</summary>
    public AwAppBuilder UseDevTools(Action<UIDevToolsOptions>? configure = null)
    {
        ThrowIfDisposed();
        if (!UIDevToolsOptions.IsDiagnosticsEnabled) return this;
        var options = new UIDevToolsOptions();
        configure?.Invoke(options);
        _devToolsConfigure = host => host.EnableDevTools(options);
        return this;
    }

    /// <summary>
    /// 显式启用 CSS 表格布局（默认已开启；即使设置了 <c>AWAUI_NEW_LAYOUT=0</c> 也会开启）：<c>table / tr / td</c> 等按表格算法布局
    /// （列宽跨行对齐、colspan / rowspan、border-spacing、单元格纵向对齐、标题），并生成匿名表格对象。
    /// 每个窗口的 <see cref="RenderPipeline.TableLayoutEnabled"/> 在挂载内容之前设置。
    /// </summary>
    public AwAppBuilder UseTableLayout()
    {
        ThrowIfDisposed();
        _tableLayout = true;
        return this;
    }

    /// <summary>
    /// 显式开启行内格式化上下文（默认已开启；即使设置了 <c>AWAUI_NEW_LAYOUT=0</c> 也会开启，见 <see cref="RenderPipeline.InlineFormattingEnabled"/>）：
    /// 块容器中 <c>display: inline</c> 的元素与文字同行排列、可以单独悬停与点击；行内块、图片、按钮等原子行内盒按基线与文字同行、随文字换行。
    /// </summary>
    public AwAppBuilder UseInlineFormatting()
    {
        ThrowIfDisposed();
        _inlineFormatting = true;
        return this;
    }

    /// <summary>宿主创建完成后的额外配置（例如挂接主题或帧事件），可多次调用按顺序执行。</summary>
    public AwAppBuilder ConfigureHost(Action<UIHost> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        _configureHost += configure;
        return this;
    }

    /// <summary>宿主创建完成后的额外配置，并暴露组合根装配的平台、渲染后端与文本引擎（例如附加内嵌 DevTools 面板）。</summary>
    public AwAppBuilder ConfigureHost(Action<UIHost, DesktopHostContext> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        _configureHostWithContext += configure;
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

        var host = AwApp.CreateHost(EnsurePlatform(), _options, EnsureRenderer(), EnsureTextEngine(), root, _styleSheets.ToArray());
        ConfigureHostInstance(host);
        return host;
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

    /// <summary>启动一个已经构造好的应用实例（测试与工厂使用）。</summary>
    public int RunApplication(Application application, params string[] args)
    {
        ThrowIfDisposed();
        if (application is null) throw new ArgumentNullException(nameof(application));

        var platform = EnsurePlatform();
        var renderer = EnsureRenderer();
        var lifetime = new DesktopApplicationLifetime(platform, renderer, EnsureTextEngine())
        {
            Args = args ?? Array.Empty<string>(),
            ShutdownMode = _shutdownMode,
            IndependentPlatformFactory = _independentPlatformFactory ?? (!_explicitPlatform && platform.SupportsMultipleUiThreads ? DesktopPlatform.Create : null),
            IndependentRendererFactory = mode => CreateIndependentRenderer(renderer, mode, _cacheOptions),
        };
        lifetime.HostConfigured = ConfigureHostInstance;
        lifetime.IndependentHostConfigured = ConfigureIndependentHostInstance;

        try
        {
            Application.SetCurrent(application);
            application.Lifetime = lifetime;
            foreach (var sheet in _styleSheets)
                if (sheet is not null) application.Styles.Add(sheet);

            application.Initialize();
            application.OnFrameworkInitializationCompleted();
            var exitCode = lifetime.Start();
            application.OnExit(exitCode);
            return exitCode;
        }
        finally
        {
            Application.ClearCurrent(application);
            Dispose();
        }
    }

    /// <summary>
    /// 单窗口兼容入口：把 <paramref name="root"/> 作为主窗口内容，按 <see cref="UseWindowOptions"/> 的设置显示。
    /// 新代码请用 <see cref="Run{TApp}()"/> 并从 <see cref="Application"/> 创建窗口。
    /// </summary>
    public int Run(Node root)
    {
        ThrowIfDisposed();
        if (root is null) throw new ArgumentNullException(nameof(root));
        return RunApplication(new SingleWindowApplication(root, _options), Array.Empty<string>());
    }

    void ConfigureHostInstance(UIHost host)
    {
        if (_tableLayout) host.Pipeline.TableLayoutEnabled = true;
        if (_inlineFormatting) host.Pipeline.InlineFormattingEnabled = true;
        _devToolsConfigure?.Invoke(host);
        _configureHost?.Invoke(host);
        if (_configureHostWithContext is not null)
            _configureHostWithContext(host, new DesktopHostContext(EnsurePlatform(), EnsureRenderer(), EnsureTextEngine()));
    }

    void ConfigureIndependentHostInstance(UIHost host, PlatformBackend threadPlatform, RenderBackend threadRenderer)
    {
        if (_tableLayout) host.Pipeline.TableLayoutEnabled = true;
        if (_inlineFormatting) host.Pipeline.InlineFormattingEnabled = true;
        _configureHost?.Invoke(host);
        if (_configureHostWithContext is not null)
            _configureHostWithContext(host, new DesktopHostContext(threadPlatform, threadRenderer, EnsureTextEngine()));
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

    RenderBackend EnsureRenderer()
    {
        if (_renderer is null) ReplaceOwnedRenderer(new SoftwareRenderBackend());
        if (_cacheOptions is not null) _renderer!.ConfigureCacheOptions(_cacheOptions);
        return _renderer!;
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

    TextEngine EnsureTextEngine() => _textEngine ??= CreateDefaultTextEngine();

    TextEngine CreateDefaultTextEngine()
    {
        var fonts = SystemFonts.CreateCollection();
        _configureFonts?.Invoke(fonts);
        return new DefaultTextEngine(fonts);
    }

    /// <summary>兼容 <see cref="Run(Node)"/>：初始化完成时把根节点放进主窗口。</summary>
    sealed class SingleWindowApplication : Application
    {
        readonly Node _root;
        readonly WindowOptions _options;

        public SingleWindowApplication(Node root, WindowOptions options)
        {
            _root = root;
            _options = options;
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (Lifetime is not DesktopApplicationLifetime lifetime)
                throw new InvalidOperationException("The single-window entry point requires a desktop application lifetime.");
            var options = new WindowOptions
            {
                Title = _options.Title,
                Size = _options.Size,
                Resizable = _options.Resizable,
                Decorations = _options.Decorations,
            };
            lifetime.MainWindow = new Window(options) { Content = _root };
        }
    }

    void ReplaceOwnedRenderer(RenderBackend renderer)
    {
        if (_ownsRenderer) _renderer?.Dispose();
        _renderer = renderer;
        _ownsRenderer = true;
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(AwAppBuilder));
    }

    /// <summary>释放构建器创建的资源（它自己创建的渲染后端与平台后端）。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsRenderer) _renderer?.Dispose();
        _renderer = null;
        if (_ownsPlatform && _platform is IDisposable disposablePlatform) disposablePlatform.Dispose();
        _platform = null;
        _ownsPlatform = false;
    }
}

/// <summary>传递给 <see cref="AwAppBuilder.ConfigureHost(Action{UIHost, DesktopHostContext})"/> 的组合根上下文。</summary>
public sealed class DesktopHostContext
{
    internal DesktopHostContext(PlatformBackend platform, RenderBackend renderer, TextEngine textEngine)
    {
        Platform = platform;
        Renderer = renderer;
        TextEngine = textEngine;
    }

    /// <summary>当前窗口所属的平台后端。</summary>
    public PlatformBackend Platform { get; }

    /// <summary>当前应用装配的渲染后端。</summary>
    public RenderBackend Renderer { get; }

    /// <summary>当前应用装配的文本引擎。</summary>
    public TextEngine TextEngine { get; }
}
