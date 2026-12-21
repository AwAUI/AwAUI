using System;
using System.Collections.Generic;
using System.Reflection;
using AwAUI.Css;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 应用对象（design/01 规则 5）：全局样式与生命周期的挂载点。平台、渲染后端与文本引擎仍由组合根
/// （<c>AwAppBuilder</c>）装配；这里只保存与具体平台无关的应用级状态。
/// <para>
/// 生命周期：组合根创建实例并设为 <see cref="Current"/>，注入 <see cref="Lifetime"/> 与应用样式表 →
/// <see cref="Initialize"/> → <see cref="OnFrameworkInitializationCompleted"/>（在这里创建并指派主窗口）→
/// 生命周期运行主循环 → <see cref="OnExit"/>。
/// </para>
/// <para>
/// 窗口不归 <see cref="Application"/> 管理：窗口集合、主窗口与退出策略在 <see cref="DesktopApplicationLifetime"/>；
/// 应用只在初始化钩子里创建窗口并赋给 <see cref="DesktopApplicationLifetime.MainWindow"/>。这样同一套应用代码
/// 以后可以挂到单视图生命周期（移动端 / Web）上。
/// </para>
/// </summary>
public class Application
{
    WindowManager? _windowManager;
    internal IServiceProvider? _services;

    internal void SetServices(IServiceProvider? services)
    {
        if (ReferenceEquals(_services, services)) return;
        _services = services;
        ServiceProviderRegistry.BumpGeneration();
    }

    /// <summary>当前应用；组合根启动期间非 null，退出后清空。测试可以据此确认没有遗留实例。</summary>
    public static Application? Current { get; private set; }

    /// <summary>由组合根注入的生命周期；在 <see cref="Initialize"/> 之前就绪。</summary>
    public ApplicationLifetime? Lifetime { get; internal set; }

    PlatformServices? _platformServices;

    /// <summary>
    /// 平台服务统一入口：后端取自 <see cref="Lifetime"/>，对话框 owner 跟随当前活动窗口（没有时为主窗口）。永不为 null。
    /// </summary>
    public PlatformServices Platform => _platformServices ??= new PlatformServices(
        () => Lifetime?.PlatformBackend,
        () => (WindowManager?.ActiveWindow ?? WindowManager?.MainWindow)?.Impl);

    /// <summary>
    /// 应用级窗口编排服务（design/35，D76）：默认由当前 <see cref="Lifetime"/> 提供
    /// （桌面端为 <see cref="DesktopWindowManager"/>，单视图端为 <see cref="SingleViewWindowManager"/>）；
    /// 应用可在 <see cref="Initialize"/> 中替换为自定义子类。
    /// </summary>
    public WindowManager? WindowManager
    {
        get => _windowManager ??= Lifetime?.CreateDefaultWindowManager();
        set => _windowManager = value;
    }

    /// <summary>应用级样式表：每个窗口显示时先加入应用样式，再加入窗口自己的样式，最后是组件样式。</summary>
    public IList<StyleSheet> Styles { get; } = new List<StyleSheet>();

    /// <summary>动态追加应用级样式表，并立即同步到当前所有已打开的窗口。</summary>
    public void AddStyleSheet(StyleSheet sheet)
    {
        if (sheet is null) throw new ArgumentNullException(nameof(sheet));
        if (!Styles.Contains(sheet)) Styles.Add(sheet);
        Lifetime?.NotifyStyleSheetAdded(sheet);
    }

    /// <summary>动态移除应用级样式表，并立即从当前所有已打开的窗口中移除。</summary>
    public bool RemoveStyleSheet(StyleSheet sheet)
    {
        if (sheet is null) throw new ArgumentNullException(nameof(sheet));
        bool removed = Styles.Remove(sheet);
        if (removed) Lifetime?.NotifyStyleSheetRemoved(sheet);
        return removed;
    }

    /// <summary>平台与生命周期就绪之后、主窗口显示之前调用（注册服务、准备主题等）。</summary>
    public virtual void Initialize()
    {
    }

    /// <summary>
    /// 主窗口的初始选项，只用于 <see cref="CreateMainView"/> 路径。组合根把 <c>UseWindow</c> 的设置写到这里；
    /// 之后再经过默认值（标题、居中）与 <see cref="ConfigureMainWindow"/>。
    /// </summary>
    public WindowOptions MainWindowOptions
    {
        get => _mainWindowOptions;
        set => _mainWindowOptions = value ?? throw new ArgumentNullException(nameof(value));
    }

    WindowOptions _mainWindowOptions = new();

    /// <summary>
    /// 返回应用的主视图。重写它就能用同一份代码跑在所有平台上：桌面端放进主窗口，
    /// 浏览器与移动端（<see cref="SingleViewApplicationLifetime"/>）直接作为 <see cref="SingleViewApplicationLifetime.MainView"/>，
    /// 不需要在 <see cref="OnFrameworkInitializationCompleted"/> 里按 <see cref="Lifetime"/> 分支。
    /// 返回 null（默认）表示应用自己在 <see cref="OnFrameworkInitializationCompleted"/> 里创建窗口。
    /// </summary>
    protected virtual Node? CreateMainView() => null;

    /// <summary>
    /// 桌面端创建主窗口之前调整选项（只在 <see cref="CreateMainView"/> 返回主视图时调用）。
    /// 调用时已应用默认值：标题仍是 <see cref="WindowOptions"/> 的默认值时取入口程序集名，没有指定位置时居中。
    /// </summary>
    protected virtual void ConfigureMainWindow(WindowOptions options)
    {
    }

    /// <summary>
    /// 框架初始化完成：默认实现调用 <see cref="CreateMainView"/>，桌面端为它创建主窗口（<see cref="DesktopApplicationLifetime.MainWindow"/>），
    /// 单视图端设为 <see cref="SingleViewApplicationLifetime.MainView"/>。
    /// 也可以重写本方法自己创建窗口；重写时如果还想使用 <see cref="CreateMainView"/>，调用 <c>base.OnFrameworkInitializationCompleted()</c>。
    /// </summary>
    public virtual void OnFrameworkInitializationCompleted()
    {
        if (CreateMainView() is not { } view) return;
        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                var options = ApplyMainWindowDefaults(MainWindowOptions.Clone());
                ConfigureMainWindow(options);
                desktop.MainWindow = new Window(options) { Content = view };
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = view;
                break;
            default:
                throw new InvalidOperationException(
                    "CreateMainView() requires a desktop or single-view lifetime; override OnFrameworkInitializationCompleted for custom lifetimes.");
        }
    }

    static readonly string s_defaultWindowTitle = new WindowOptions().Title;

    /// <summary>
    /// 主窗口默认值：标题仍是 <see cref="WindowOptions"/> 的默认值时改用入口程序集名；没有指定位置时居中。返回同一个对象。
    /// </summary>
    public static WindowOptions ApplyMainWindowDefaults(WindowOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (options.Title == s_defaultWindowTitle && Assembly.GetEntryAssembly()?.GetName().Name is { Length: > 0 } name)
            options.Title = name;
        if (options.Position is null && options.StartupLocation == WindowStartupLocation.Manual)
            options.StartupLocation = WindowStartupLocation.CenterScreen;
        return options;
    }

    /// <summary>主循环结束、进程退出之前调用。</summary>
    /// <param name="exitCode">生命周期最终确定的退出码。</param>
    public virtual void OnExit(int exitCode)
    {
    }

    internal static void SetCurrent(Application application)
    {
        if (Current is not null)
            throw new InvalidOperationException("Another Application is already running; Application.Current must be cleared before starting a new one.");
        Current = application;
        ServiceProviderRegistry.BumpGeneration();
    }

    internal static void ClearCurrent(Application application)
    {
        if (ReferenceEquals(Current, application))
        {
            Current = null;
            ServiceProviderRegistry.BumpGeneration();
        }
    }
}
