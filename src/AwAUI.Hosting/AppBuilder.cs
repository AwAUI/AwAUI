using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Platform;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace AwAUI;

/// <summary>
/// 各平台应用构建器的共同基类：桌面 <c>AwAppBuilder</c>，以及浏览器、iOS、Android、HarmonyOS 入口包里的构建器。
/// 这里只放与平台无关的装配：样式表、字体与文本引擎、渲染器覆盖与缓存预算、布局开关、主窗口选项、宿主配置回调，
/// 以及每个宿主创建后的统一流程（默认主题 → DevTools Agent → 应用回调 → <see cref="HostIntegrations"/>）。
/// 平台、渲染器的默认值与启动方式（阻塞消息循环、异步挂载、Activity 回调、原生导出）由派生类决定。
/// <para>所有配置方法返回 <typeparamref name="TSelf"/>，可以与派生类自己的方法任意链式调用。构建器是单次使用的。</para>
/// </summary>
/// <typeparam name="TSelf">派生的构建器类型。</typeparam>
public abstract class AppBuilder<TSelf> : IDisposable where TSelf : AppBuilder<TSelf>
{
    readonly List<StyleSheet> _styleSheets = new();
    WindowOptions _windowOptions = new();
    RenderBackend? _renderer;
    bool _ownsRenderer;
    RenderCacheOptions? _cacheOptions;
    ScrollPhysics? _scrollPhysics;
    TextEngine? _textEngine;
    Action<FontCollection>? _configureFonts;
    List<string>? _defaultSansFamilies;
    // DevTools 用延迟委托保存：未调用 UseDevTools 时，对 EnableDevTools 的引用在裁剪阶段不可达，
    // 整个 Diagnostics / 协议栈不会进入 NativeAOT 产物。
    Action<UIHost>? _devToolsConfigure;
    Action<UIDevToolsOptions>? _configureDevToolsOptions;
    bool _announceRemoteDevTools;
    Action<UIHost>? _configureHost;
    Action<UIHost, AppHostContext>? _configureMountedHost;
    Action<UIHost, AppHostContext>? _configureHostWithContext;
    Action<PlatformBackend>? _configurePlatform;
    Action<Application>? _configureApplication;
    bool _tableLayout;
    bool _inlineFormatting;
    bool _useSynchronizationContext;
    DirectionalFocusNavigationMode? _directionalFocusNavigation;
    bool _disposed;

    /// <summary>派生类型的自身引用，用于链式返回。</summary>
    protected TSelf Self => (TSelf)this;

    /// <summary>构建器是否已经释放（运行结束后自动释放）。</summary>
    protected bool IsDisposed => _disposed;

    // ---- 窗口 ----

    /// <summary>
    /// 在主窗口选项上做增量配置。桌面端用于主窗口；单视图平台（浏览器、移动端）只读取其中的标题等少数字段。
    /// 主窗口由 <see cref="Application.CreateMainView"/> 路径创建时，这些设置写入 <see cref="Application.MainWindowOptions"/>。
    /// </summary>
    public TSelf UseWindow(Action<WindowOptions> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        configure(_windowOptions);
        return Self;
    }

    /// <summary>整体替换主窗口选项（标题、初始大小、是否可缩放、装饰方式等）。</summary>
    public TSelf UseWindowOptions(WindowOptions options)
    {
        ThrowIfDisposed();
        _windowOptions = options ?? throw new ArgumentNullException(nameof(options));
        return Self;
    }

    /// <summary>当前的主窗口选项（派生类读取）。</summary>
    protected WindowOptions WindowOptions => _windowOptions;

    // ---- 样式 ----

    /// <summary>加入一张已解析的样式表，按加入顺序进入级联。</summary>
    public TSelf UseStyleSheet(StyleSheet sheet)
    {
        ThrowIfDisposed();
        _styleSheets.Add(sheet ?? throw new ArgumentNullException(nameof(sheet)));
        return Self;
    }

    /// <summary>解析并加入一段 CSS 文本。</summary>
    public TSelf UseStyleSheet(string css, string sourceName = "app.css")
    {
        ThrowIfDisposed();
        if (css is null) throw new ArgumentNullException(nameof(css));
        _styleSheets.Add(StyleSheet.Parse(css, sourceName));
        return Self;
    }

    /// <summary>从文件读取并加入样式表（源名取文件名）。</summary>
    public TSelf UseStyleSheetFile(string path)
    {
        ThrowIfDisposed();
        if (path is null) throw new ArgumentNullException(nameof(path));
        _styleSheets.Add(StyleSheet.Parse(File.ReadAllText(path), Path.GetFileName(path)));
        return Self;
    }

    /// <summary>已加入的样式表（按加入顺序）。</summary>
    protected IReadOnlyList<StyleSheet> StyleSheets => _styleSheets;

    // ---- 渲染 ----

    /// <summary>使用调用方提供的渲染后端；构建器不负责释放它。</summary>
    public TSelf UseRenderer(RenderBackend renderer)
    {
        ThrowIfDisposed();
        if (renderer is null) throw new ArgumentNullException(nameof(renderer));
        if (_ownsRenderer) _renderer?.Dispose();
        _renderer = renderer;
        _ownsRenderer = false;
        return Self;
    }

    /// <summary>
    /// 设置应用所有窗口的触屏和触控板滚动物理。默认跟随平台，可用
    /// <see cref="ScrollController.Physics"/> 单独覆盖某个滚动容器。
    /// </summary>
    public TSelf UseScrollPhysics(ScrollPhysics physics)
    {
        ThrowIfDisposed();
        _scrollPhysics = physics ?? throw new ArgumentNullException(nameof(physics));
        return Self;
    }

    /// <summary>
    /// 配置方向键（D-pad / 键盘方向键）空间焦点导航模式。默认 <see cref="DirectionalFocusNavigationMode.Auto"/>
    /// （在 Android TV 或无指针设备上自动启用，桌面与触屏手机保持既有滚动行为）。
    /// </summary>
    public TSelf UseDirectionalFocusNavigation(DirectionalFocusNavigationMode mode = DirectionalFocusNavigationMode.Enabled)
    {
        ThrowIfDisposed();
        _directionalFocusNavigation = mode;
        return Self;
    }

    /// <summary>配置渲染后端的 GPU / 光栅资源缓存预算（例如低显存设备上限制离屏图片与保留层显存占用）与字形光栅器的选择。</summary>
    public TSelf UseRenderCacheOptions(RenderCacheOptions options)
    {
        ThrowIfDisposed();
        if (options is null) throw new ArgumentNullException(nameof(options));
        _cacheOptions = options.Clone();
        return Self;
    }

    /// <summary>增量配置渲染后端的 GPU / 光栅资源缓存预算。</summary>
    public TSelf UseRenderCacheOptions(Action<RenderCacheOptions> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        _cacheOptions ??= new RenderCacheOptions();
        configure(_cacheOptions);
        return Self;
    }

    /// <summary>已配置的缓存预算；未配置时为 null。</summary>
    protected RenderCacheOptions? CacheOptions => _cacheOptions;

    /// <summary>当前的渲染后端；还没有创建或指定时为 null。</summary>
    protected RenderBackend? Renderer => _renderer;

    /// <summary>当前渲染后端是否由构建器创建（构建器负责释放）。</summary>
    protected bool OwnsRenderer => _ownsRenderer;

    /// <summary>替换为构建器自己创建的渲染后端（释放旧的自有后端）。</summary>
    protected void ReplaceOwnedRenderer(RenderBackend renderer)
    {
        if (renderer is null) throw new ArgumentNullException(nameof(renderer));
        if (_ownsRenderer) _renderer?.Dispose();
        _renderer = renderer;
        _ownsRenderer = true;
    }

    /// <summary>清除当前已选定的渲染后端（释放自有后端），以便延迟到运行时按新配置重新创建。</summary>
    protected void ClearOwnedRenderer()
    {
        if (_ownsRenderer) _renderer?.Dispose();
        _renderer = null;
        _ownsRenderer = false;
    }

    /// <summary>把缓存预算应用到渲染后端（未配置时什么也不做）。</summary>
    protected void ApplyCacheOptions(RenderBackend renderer)
    {
        if (_cacheOptions is not null) renderer.ConfigureCacheOptions(_cacheOptions);
    }

    /// <summary>
    /// 移交自有渲染后端的所有权：返回它并让构建器不再在 <see cref="Dispose()"/> 时释放（交给运行会话负责）。
    /// </summary>
    protected RenderBackend? DetachOwnedRenderer()
    {
        var renderer = _ownsRenderer ? _renderer : null;
        _ownsRenderer = false;
        return renderer;
    }

    // ---- 文本 ----

    /// <summary>在默认字体集合上追加自定义字体或通用字体族映射（可多次调用，按注册顺序生效）。</summary>
    public TSelf ConfigureFonts(Action<FontCollection> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        _configureFonts += configure;
        _textEngine = null;
        return Self;
    }

    /// <summary>
    /// 在首帧布局前注册自定义字体（<see cref="FontSource"/>）；可多次调用。
    /// <paramref name="setAsDefaultSans"/> 为 true 时把该字体的族名加入默认 <c>sans-serif</c> / <c>system-ui</c> / <c>ui-sans-serif</c> 映射（按注册顺序优先，未覆盖的字符仍自动回退到系统字体）。
    /// </summary>
    public TSelf UseFont(FontSource source, bool setAsDefaultSans = false)
    {
        ThrowIfDisposed();
        if (source is null) throw new ArgumentNullException(nameof(source));
        return ConfigureFonts(fonts => RegisterBuilderFont(fonts, source, setAsDefaultSans));
    }

    /// <summary>在首帧布局前从文件路径注册自定义字体（.ttf / .otf / .ttc）。</summary>
    public TSelf UseFontFile(string path, bool setAsDefaultSans = false)
    {
        ThrowIfDisposed();
        if (string.IsNullOrEmpty(path)) throw new ArgumentException("Font file path cannot be null or empty.", nameof(path));
        return UseFont(FontSource.FromFile(path), setAsDefaultSans);
    }

    /// <summary>在首帧布局前从程序集嵌入资源注册自定义字体（NativeAOT 安全）。</summary>
    public TSelf UseEmbeddedFont(Assembly assembly, string resourceName, bool setAsDefaultSans = false)
    {
        ThrowIfDisposed();
        if (assembly is null) throw new ArgumentNullException(nameof(assembly));
        if (string.IsNullOrEmpty(resourceName)) throw new ArgumentException("Resource name cannot be null or empty.", nameof(resourceName));
        return ConfigureFonts(fonts =>
        {
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new FileNotFoundException($"Embedded font resource '{resourceName}' was not found in assembly '{assembly.GetName().Name}'.", resourceName);
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            RegisterBuilderFont(fonts, FontSource.FromMemory(ms.ToArray()), setAsDefaultSans);
        });
    }

    void RegisterBuilderFont(FontCollection fonts, FontSource source, bool setAsDefaultSans)
    {
        var registration = fonts.Register(source);
        if (!setAsDefaultSans) return;
        _defaultSansFamilies ??= new List<string>();
        bool added = false;
        foreach (var descriptor in registration.Descriptors)
        {
            if (string.IsNullOrEmpty(descriptor.FamilyName)) continue;
            if (!_defaultSansFamilies.Exists(f => string.Equals(f, descriptor.FamilyName, StringComparison.OrdinalIgnoreCase)))
            {
                _defaultSansFamilies.Add(descriptor.FamilyName);
                added = true;
            }
        }
        if (added)
        {
            var families = _defaultSansFamilies.ToArray();
            fonts.SetGenericFamily("sans-serif", families);
            fonts.SetGenericFamily("system-ui", families);
            fonts.SetGenericFamily("ui-sans-serif", families);
        }
    }

    /// <summary>使用调用方提供的文本引擎。</summary>
    public TSelf UseTextEngine(TextEngine textEngine)
    {
        ThrowIfDisposed();
        _textEngine = textEngine ?? throw new ArgumentNullException(nameof(textEngine));
        return Self;
    }

    /// <summary>返回文本引擎，必要时用 <see cref="CreateFontCollection"/> 与 <see cref="ConfigureFonts"/> 创建。</summary>
    /// <param name="platform">已就绪的平台；平台提供自己的系统字体来源时（例如 iOS）用于创建字体集合。</param>
    protected TextEngine EnsureTextEngine(PlatformBackend? platform = null) => _textEngine ??= CreateDefaultTextEngine(platform);

    TextEngine CreateDefaultTextEngine(PlatformBackend? platform)
    {
        var fonts = CreateFontCollection(platform);
        _defaultSansFamilies?.Clear();
        _configureFonts?.Invoke(fonts);
        return new DefaultTextEngine(fonts);
    }

    /// <summary>
    /// 默认字体集合：系统字体，平台经 <c>GetService&lt;SystemFontProvider&gt;</c> 提供原生字体服务时接入
    /// （<see cref="SystemFonts.CreateProvider"/>）。没有系统字体可枚举的平台（浏览器）重写它注册内置字体，
    /// 字体来源完全由平台决定的（iOS）同样重写它。
    /// </summary>
    protected virtual FontCollection CreateFontCollection(PlatformBackend? platform) =>
        new() { SystemFonts = SystemFonts.CreateProvider(platform?.GetService<SystemFontProvider>()) };

    // ---- 宿主 ----

    /// <summary>
    /// 显式启用 CSS 表格布局（默认已开启；即使设置了 <c>AWAUI_NEW_LAYOUT=0</c> 也会开启），在挂载内容之前设置每个窗口的
    /// <see cref="RenderPipeline.TableLayoutEnabled"/>。
    /// </summary>
    public TSelf UseTableLayout()
    {
        ThrowIfDisposed();
        _tableLayout = true;
        return Self;
    }

    /// <summary>显式开启行内格式化上下文（默认已开启，见 <see cref="RenderPipeline.InlineFormattingEnabled"/>）。</summary>
    public TSelf UseInlineFormatting()
    {
        ThrowIfDisposed();
        _inlineFormatting = true;
        return Self;
    }

    /// <summary>
    /// 按需为每个窗口宿主的 UI 线程启用 <see cref="AwAUI.Threading.DispatcherSynchronizationContext"/>（默认关闭，opt-in）。
    /// 启用后，事件处理器与生命周期回调中的 <c>async</c>/<c>await</c> 续延会自动恢复到对应的 UI 线程；宿主销毁时自动恢复原上下文。
    /// </summary>
    public TSelf UseSynchronizationContext(bool enable = true)
    {
        ThrowIfDisposed();
        _useSynchronizationContext = enable;
        return Self;
    }

    /// <summary>
    /// 为主窗口 / 主视图启用 DevTools Agent（F12 拾取元素；可按需在 WebSocket 上监听）。不带面板，面板见 <c>AwAUI.DevTools</c> 包的 <c>UseDevToolsPanel()</c>。
    /// 可多次调用（与 <see cref="UseRemoteDevTools"/> 一起），选项回调按调用顺序作用在同一份 <see cref="UIDevToolsOptions"/> 上。
    /// <c>AwAUI.Diagnostics.Enabled</c> 特性开关关闭时自动跳过以便 NativeAOT 裁剪。
    /// </summary>
    public TSelf UseDevTools(Action<UIDevToolsOptions>? configure = null)
    {
        ThrowIfDisposed();
        if (!UIDevToolsOptions.IsDiagnosticsEnabled) return Self;
        if (configure is not null) _configureDevToolsOptions += configure;
        _devToolsConfigure ??= EnableDevTools;
        return Self;
    }

    /// <summary>移动端远程检查的默认端口（固定端口，端口转发命令才能写成固定的一行）。</summary>
    public const int DefaultRemoteDevToolsPort = 9230;

    /// <summary>
    /// 远程检查：主视图的 DevTools Agent 在本机回环地址的 <paramref name="port"/> 上监听 WebSocket
    /// （<c>ws://127.0.0.1:9230/devtools</c>），电脑上的 DevTools 面板（<c>RemoteDevToolsSession</c>）经端口转发连进来：
    /// Android 用 <c>adb forward tcp:9230 tcp:9230</c>，HarmonyOS 用 <c>hdc fport tcp:9230 tcp:9230</c>，iOS 模拟器与电脑共用回环地址可直接连接，
    /// iOS 真机用 <c>iproxy 9230 9230</c>。启动后把端点与该平台的转发命令写到标准输出（logcat / 设备日志）。
    /// <para>
    /// 只绑定回环地址；需要经局域网直连时在 <paramref name="configure"/> 里改 <see cref="UIDevToolsOptions.Address"/>，并且必须设置
    /// <see cref="UIDevToolsOptions.PairingToken"/>。浏览器（WebAssembly）不能监听套接字，调用无效果（只写一条提示），请用内嵌面板。
    /// 端口被占用时只写错误输出，应用照常运行。可与 <c>UseDevToolsPanel()</c> 同时使用。
    /// <c>AwAUI.Diagnostics.Enabled</c> 特性开关关闭（Release 默认）时什么也不做。
    /// </para>
    /// </summary>
    /// <param name="port">监听端口；0 表示由系统分配。</param>
    /// <param name="configure">额外的 Agent 选项（在端口设置之后执行）。</param>
    public TSelf UseRemoteDevTools(int port = DefaultRemoteDevToolsPort, Action<UIDevToolsOptions>? configure = null)
    {
        ThrowIfDisposed();
        if (port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port), "Port must be between 0 and 65535.");
        if (!UIDevToolsOptions.IsDiagnosticsEnabled) return Self;
        _announceRemoteDevTools = true;
        return UseDevTools(options =>
        {
            options.ListenWebSocket = true;
            options.Port = port;
            options.EnableHotReload = true;
            configure?.Invoke(options);
        });
    }

    void EnableDevTools(UIHost host)
    {
        var options = new UIDevToolsOptions();
        _configureDevToolsOptions?.Invoke(options);
        var devTools = host.EnableDevTools(options);
        if (_announceRemoteDevTools && devTools.WebSocketEndpoint is { } endpoint)
        {
            string? forwarding = DescribeRemoteDevToolsForwarding(endpoint.Port, endpoint.AbsolutePath);
            Console.WriteLine("AwAUI DevTools: remote inspection listening on " + endpoint + (forwarding is null ? "" : " — " + forwarding));
        }
    }

    /// <summary>
    /// 远程检查时写到日志里的一句话：电脑怎样连到设备上的 <paramref name="port"/>（例如 <c>adb forward</c> 命令）。
    /// 默认 null（桌面直接连接本机端口）；移动端构建器返回各自的端口转发说明（见 <see cref="RemoteDevToolsForwarding"/>）。
    /// </summary>
    protected virtual string? DescribeRemoteDevToolsForwarding(int port) => null;

    /// <summary>带自定义路径的远程检查转发说明；默认回落到 <see cref="DescribeRemoteDevToolsForwarding(int)"/>。</summary>
    protected virtual string? DescribeRemoteDevToolsForwarding(int port, string path) =>
        DescribeRemoteDevToolsForwarding(port);

    /// <summary>宿主创建完成后的额外配置（例如挂接主题或帧事件），可多次调用按顺序执行。</summary>
    public TSelf ConfigureHost(Action<UIHost> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        _configureHost += configure;
        return Self;
    }

    /// <summary>宿主创建完成后的额外配置，并暴露组合根装配的平台、渲染后端与文本引擎。</summary>
    public TSelf ConfigureHost(Action<UIHost, AppHostContext> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        _configureHostWithContext += configure;
        return Self;
    }

    /// <summary>
    /// 宿主的内容就位之后的配置：单视图平台（浏览器、移动端）在主视图挂载之后、首帧呈现之前调用；桌面在窗口内容已经设置、
    /// 窗口显示之前调用（紧接在 <see cref="ConfigureHost(Action{UIHost, AppHostContext})"/> 之后）。
    /// 需要包装或读取主视图的配置（例如 <c>AwAUI.DevTools</c> 的停靠面板）用它；只需要在挂载前设置宿主的用 <c>ConfigureHost</c>。可多次调用按顺序执行。
    /// </summary>
    public TSelf ConfigureMountedHost(Action<UIHost, AppHostContext> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        _configureMountedHost += configure;
        return Self;
    }

    /// <summary>
    /// 应用实例创建后、<see cref="Application.Initialize"/> 之前调用（例如附加 DI 容器、启动托管服务）。
    /// 桌面端此时 <see cref="Application.Lifetime"/> 已就绪；单视图平台（浏览器、移动端）的生命周期稍后附加。可多次调用按顺序执行。
    /// </summary>
    public TSelf ConfigureApplication(Action<Application> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        _configureApplication += configure;
        return Self;
    }

    /// <summary>
    /// 平台就绪后、应用初始化之前调用（例如设置状态栏样式、注册平台服务）。可多次调用按顺序执行。
    /// </summary>
    public TSelf ConfigurePlatform(Action<PlatformBackend> configure)
    {
        ThrowIfDisposed();
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        _configurePlatform += configure;
        return Self;
    }

    /// <summary>调用 <see cref="ConfigurePlatform"/> 登记的回调。</summary>
    protected void RunPlatformConfiguration(PlatformBackend platform) => _configurePlatform?.Invoke(platform);

    /// <summary>
    /// 每个窗口宿主创建后的统一流程：布局开关 → 默认主题 → DevTools Agent（<paramref name="primary"/> 为 true 时）→
    /// <see cref="ConfigureHost(Action{UIHost})"/> 回调 → 带上下文的回调 → <see cref="HostIntegrations"/> →
    /// <see cref="ConfigureMountedHost"/> 回调。调用时宿主的内容必须已经就位（桌面窗口已设置内容）；
    /// 单视图平台由 <see cref="AttachSingleView(Func{AppHostContext, Application}, WindowImpl, PlatformBackend, RenderBackend, string[])"/>
    /// 分成挂载前后两段调用。
    /// </summary>
    /// <param name="context">传给带上下文回调的对象；派生类可以传自己的子类。</param>
    protected void ConfigureHostInstance(UIHost host, AppHostContext context, bool primary = true)
    {
        ConfigureHostBeforeMount(host, context, primary);
        _configureMountedHost?.Invoke(host, context);
    }

    void ConfigureHostBeforeMount(UIHost host, AppHostContext context, bool primary)
    {
        if (host is null) throw new ArgumentNullException(nameof(host));
        if (context is null) throw new ArgumentNullException(nameof(context));
        if (_tableLayout) host.Pipeline.TableLayoutEnabled = true;
        if (_inlineFormatting) host.Pipeline.InlineFormattingEnabled = true;
        if (_scrollPhysics is not null) host.Pipeline.DefaultScrollPhysics = _scrollPhysics;
        if (_directionalFocusNavigation is { } dirNav) host.Root.FocusManager.DirectionalNavigationMode = dirNav;
        if (_useSynchronizationContext && host.Dispatcher is { } dispatcher && dispatcher.CheckAccess())
            host.EnableSynchronizationContext();
        ApplyDefaultTheme(host);
        if (primary) _devToolsConfigure?.Invoke(host);
        _configureHost?.Invoke(host);
        _configureHostWithContext?.Invoke(host, context);
        HostIntegrations.Apply(host, context.Platform, context.Renderer, context.TextEngine);
    }

    /// <summary>
    /// 没有主题通过 <see cref="AppTheme"/> 接管外观时套用 Fluent。在应用自己的 <c>ConfigureHost</c> 之前执行，所以应用仍可覆盖；
    /// 应用再调用 <c>UseFluentTheme()</c> 是幂等的。
    /// </summary>
    protected static void ApplyDefaultTheme(UIHost host)
    {
        if (AppTheme.Current is null) host.UseFluentTheme();
    }

    // ---- 应用 ----

    /// <summary>
    /// 把构建器的配置交给应用：应用样式表按加入顺序进入 <see cref="Application.Styles"/>，主窗口选项写入
    /// <see cref="Application.MainWindowOptions"/>（只用于 <see cref="Application.CreateMainView"/> 路径）。
    /// </summary>
    protected void PrepareApplication(Application application)
    {
        if (application is null) throw new ArgumentNullException(nameof(application));
        foreach (var sheet in _styleSheets)
            if (sheet is not null) application.Styles.Add(sheet);
        application.MainWindowOptions = _windowOptions.Clone();
        _configureApplication?.Invoke(application);
    }

    /// <summary>
    /// 为 <c>Run&lt;TRoot&gt;</c> 入口创建应用：<typeparamref name="TRoot"/> 是主视图（在 UI 线程上、平台就绪后构造），
    /// <paramref name="configureWindow"/> 最后调整桌面主窗口选项。
    /// </summary>
    protected static Application CreateRootApplication<TRoot>(Action<WindowOptions>? configureWindow = null) where TRoot : Node, new()
        => new RootApplication(static () => new TRoot(), configureWindow);

    /// <summary>
    /// 与 <see cref="CreateRootApplication{TRoot}"/> 相同，但主视图由 <paramref name="createMainView"/> 创建
    /// （例如需要构造参数的页面）。
    /// </summary>
    protected static Application CreateRootApplication(Func<Node> createMainView, Action<WindowOptions>? configureWindow = null)
    {
        if (createMainView is null) throw new ArgumentNullException(nameof(createMainView));
        return new RootApplication(createMainView, configureWindow);
    }

    /// <summary>
    /// 单视图平台（浏览器、移动端）的挂载：创建 <see cref="SingleViewApplicationLifetime"/>，在挂载主视图之前执行
    /// <see cref="ConfigureHostInstance"/>，然后启动应用。返回的会话负责结束应用；渲染后端的释放由调用方决定。
    /// </summary>
    protected IDisposable AttachSingleView(Application application, WindowImpl window, PlatformBackend platform, RenderBackend renderer, string[]? args)
    {
        if (application is null) throw new ArgumentNullException(nameof(application));
        return AttachSingleView(_ => application, window, platform, renderer, args);
    }

    /// <summary>
    /// 同上，但应用由 <paramref name="createApplication"/> 在平台、渲染后端与文本引擎就绪后创建，
    /// 以便主视图拿到平台服务（移动端页面常用：触觉反馈、系统栏等）。
    /// </summary>
    protected IDisposable AttachSingleView(Func<AppHostContext, Application> createApplication, WindowImpl window, PlatformBackend platform, RenderBackend renderer, string[]? args)
    {
        if (createApplication is null) throw new ArgumentNullException(nameof(createApplication));
        if (window is null) throw new ArgumentNullException(nameof(window));
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        if (renderer is null) throw new ArgumentNullException(nameof(renderer));
        ThrowIfDisposed();

        var textEngine = EnsureTextEngine(platform);
        ApplyCacheOptions(renderer);
        var context = new AppHostContext(platform, renderer, textEngine) { IsSingleView = true, Args = args ?? Array.Empty<string>() };
        var application = createApplication(context)
            ?? throw new InvalidOperationException("The application factory returned null.");
        PrepareApplication(application);
        var lifetime = new SingleViewApplicationLifetime(window, platform, renderer, textEngine)
        {
            HostConfiguring = host => ConfigureHostBeforeMount(host, context, primary: true),
            HostConfigured = host => _configureMountedHost?.Invoke(host, context),
        };
        return lifetime.Attach(application, args ?? Array.Empty<string>());
    }

    /// <summary>已释放时抛出 <see cref="ObjectDisposedException"/>。</summary>
    protected void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(GetType().Name);
    }

    /// <summary>释放构建器创建的资源（它自己创建的渲染后端）；外部通过 <see cref="UseRenderer"/> 传入的后端由调用方释放。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>派生类释放自己的资源时重写，并调用基类实现。</summary>
    protected virtual void Dispose(bool disposing)
    {
        if (!disposing) return;
        if (_ownsRenderer) _renderer?.Dispose();
        _renderer = null;
        _ownsRenderer = false;
    }

    /// <summary><c>Run&lt;TRoot&gt;</c> 的应用：主视图由工厂创建，主窗口选项最后经回调调整。</summary>
    sealed class RootApplication : Application
    {
        readonly Func<Node> _createRoot;
        readonly Action<WindowOptions>? _configureWindow;

        public RootApplication(Func<Node> createRoot, Action<WindowOptions>? configureWindow)
        {
            _createRoot = createRoot;
            _configureWindow = configureWindow;
        }

        protected override Node? CreateMainView() => _createRoot();

        protected override void ConfigureMainWindow(WindowOptions options) => _configureWindow?.Invoke(options);
    }
}

/// <summary>
/// 传给 <see cref="AppBuilder{TSelf}.ConfigureHost(Action{UIHost, AppHostContext})"/> 的组合根上下文：当前窗口所属的平台、
/// 渲染后端与文本引擎（例如附加内嵌 DevTools 面板时需要）。
/// </summary>
public class AppHostContext
{
    /// <summary>创建上下文。</summary>
    public AppHostContext(PlatformBackend platform, RenderBackend renderer, TextEngine textEngine)
    {
        Platform = platform ?? throw new ArgumentNullException(nameof(platform));
        Renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        TextEngine = textEngine ?? throw new ArgumentNullException(nameof(textEngine));
    }

    /// <summary>当前窗口所属的平台后端。</summary>
    public PlatformBackend Platform { get; }

    /// <summary>当前窗口使用的渲染后端。</summary>
    public RenderBackend Renderer { get; }

    /// <summary>应用的文本引擎。</summary>
    public TextEngine TextEngine { get; }

    /// <summary>
    /// 宿主是否运行在单视图生命周期上（浏览器、移动端）：整个应用只有这一个视图，不能打开第二个原生窗口。桌面为 false。
    /// </summary>
    public bool IsSingleView { get; init; }

    /// <summary>单视图平台的启动参数（浏览器把 <c>?devtools</c> 等页面参数也转换成启动参数）；桌面为空，见 <see cref="UI.ApplicationLifetime.Args"/>。</summary>
    public string[] Args { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 能同步运行一个应用实例直到退出的构建器（桌面 <c>AwAppBuilder</c>）。扩展包（如 DI 托管）借此在不依赖具体平台包的前提下包裹运行过程。
/// </summary>
public interface IApplicationRunner
{
    /// <summary>运行应用直到退出，返回退出码。</summary>
    int RunApplication(Application application, params string[] args);
}
