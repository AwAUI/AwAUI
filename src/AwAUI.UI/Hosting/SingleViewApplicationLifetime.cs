using System;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text;

namespace AwAUI.UI;

/// <summary>
/// 单视图应用生命周期（design/01 规则 5）：把应用挂载到单个宿主表面上（WebAssembly 的 <c>&lt;canvas&gt;</c>、
/// 无头截图/测试窗口，或未来的移动端主视图），无需多窗口管理。
/// <para>
/// 应用在 <see cref="Application.OnFrameworkInitializationCompleted"/> 里按 <see cref="Application.Lifetime"/> 分派：
/// 桌面端设 <see cref="DesktopApplicationLifetime.MainWindow"/>，单视图端设 <see cref="MainView"/>，
/// 同一份应用代码即可跨桌面、浏览器与无头环境运行。
/// </para>
/// <para>
/// 对于不阻塞 <c>Main</c> 的宿主（浏览器 rAF 循环、测试驱动的无头平台），调用 <see cref="Attach"/>
/// 并在应用结束时释放返回的句柄；释放句柄会触发退出回调、销毁 <see cref="UIHost"/> 并清空
/// <see cref="Application.Current"/>。
/// </para>
/// </summary>
public sealed class SingleViewApplicationLifetime : ApplicationLifetime
{
    readonly WindowImpl _window;
    readonly PlatformBackend _platform;

    /// <inheritdoc />
    public override PlatformBackend? PlatformBackend => _platform;
    readonly RenderBackend _renderer;
    readonly TextEngine _textEngine;
    UIHost? _host;
    int _exitCode;
    bool _attached;
    bool _exitRequested;

    public SingleViewApplicationLifetime(WindowImpl window, PlatformBackend platform, RenderBackend renderer, TextEngine textEngine)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _textEngine = textEngine ?? throw new ArgumentNullException(nameof(textEngine));
    }

    /// <summary>要挂载到视图上的根组件；由 <see cref="Application.OnFrameworkInitializationCompleted"/> 设置。</summary>
    public Node? MainView { get; set; }

    /// <summary>承载视图的平台窗口（例如 <c>BrowserWindow</c> 或 <c>HeadlessWindow</c>）。</summary>
    public WindowImpl Window => _window;

    /// <summary>挂载完成后创建的 <see cref="UIHost"/>；未挂载或已释放时为 null。</summary>
    public UIHost? Host => _host;

    /// <summary>
    /// 在挂载 <see cref="MainView"/> 之前配置宿主（例如安装无头时钟、启用表格/行内格式化、挂载诊断监听或主题样式表）。
    /// </summary>
    public Action<UIHost>? HostConfiguring { get; set; }

    /// <summary>在挂载 <see cref="MainView"/> 之后调用（与桌面生命周期的 <c>HostConfigured</c> 时机一致）。</summary>
    public Action<UIHost>? HostConfigured { get; set; }

    internal override IWindowHostProvider? WindowHostProvider => null;

    internal override WindowManager CreateDefaultWindowManager() => new SingleViewWindowManager();

    internal override void NotifyStyleSheetAdded(StyleSheet sheet) => _host?.AddStyleSheet(sheet);

    internal override void NotifyStyleSheetRemoved(StyleSheet sheet) => _host?.RemoveStyleSheet(sheet);

    /// <summary>
    /// 启动并将 <paramref name="application"/> 挂载到 <see cref="Window"/>，不阻塞当前线程。
    /// 释放返回的句柄时结束生命周期、释放宿主并清空 <see cref="Application.Current"/>。
    /// </summary>
    public IDisposable Attach(Application application, params string[] args)
    {
        if (application is null) throw new ArgumentNullException(nameof(application));
        if (_attached) throw new InvalidOperationException("The single-view application lifetime has already been attached.");
        _attached = true;

        Args = args ?? Array.Empty<string>();
        Application.SetCurrent(application);
        application.Lifetime = this;

        try
        {
            application.Initialize();
            application.OnFrameworkInitializationCompleted();
            RaiseStartup(new StartupEventArgs(Args));

            var host = new UIHost(_window, _renderer, _textEngine, _platform.Dispatcher, _platform.GetService<PlatformSettings>()) { PlatformBackend = _platform };
            _host = host;

            foreach (var sheet in application.Styles)
                if (sheet is not null) host.AddStyleSheet(sheet);

            HostConfiguring?.Invoke(host);

            if (MainView is { } view) host.Mount(view);

            HostConfigured?.Invoke(host);

            if (!_exitRequested)
            {
                _window.Show();
                host.RequestFrame();
            }

            return new Session(this, application);
        }
        catch
        {
            _host?.Dispose();
            _host = null;
            Application.ClearCurrent(application);
            throw;
        }
    }

    /// <summary>结束生命周期：触发 <see cref="ApplicationLifetime.Exit"/>，关闭窗口并通知平台退出。</summary>
    public override void Shutdown(int exitCode = 0)
    {
        if (_exitRequested) return;
        _exitRequested = true;
        var exit = new ExitEventArgs(exitCode);
        RaiseExit(exit);
        _exitCode = exit.ExitCode;
        _platform.Exit();
    }

    internal override int Start()
    {
        if (!_exitRequested) _platform.Run();
        return _exitCode;
    }

    void Detach(Application application)
    {
        try
        {
            if (!_exitRequested) Shutdown(_exitCode);
            application.OnExit(_exitCode);
        }
        finally
        {
            _host?.Dispose();
            _host = null;
            Application.ClearCurrent(application);
        }
    }

    sealed class Session : IDisposable
    {
        SingleViewApplicationLifetime? _lifetime;
        Application? _application;

        public Session(SingleViewApplicationLifetime lifetime, Application application)
        {
            _lifetime = lifetime;
            _application = application;
        }

        public void Dispose()
        {
            var lifetime = _lifetime;
            var application = _application;
            if (lifetime is null || application is null) return;
            _lifetime = null;
            _application = null;
            lifetime.Detach(application);
        }
    }
}
