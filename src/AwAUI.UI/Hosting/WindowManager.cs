using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.UI;

/// <summary>
/// 应用级多窗口编排服务（design/35，D76）：封装窗口打开、命名单例窗口复用、模态对话框与跨端降级，
/// 便于在组件、ViewModel 与 Headless 单元测试中统一使用或替换为自定义实现。
/// <para>遵循 design/11 扩展点规则，定义为抽象基类而非公共接口。</para>
/// </summary>
public abstract class WindowManager
{
    protected WindowManager()
    {
    }

    /// <summary>当前宿主是否支持创建多个原生顶层窗口。</summary>
    public abstract bool SupportsMultipleWindows { get; }

    /// <summary>
    /// 当前宿主与平台是否支持在独立 UI 线程上运行窗口（design/38，D80–D81）。
    /// Windows（Win32）与 Headless 返回 true；macOS（AppKit 强制单主线程）、移动端与 Web 返回 false。
    /// </summary>
    public virtual bool SupportsIndependentWindowThreads => false;

    /// <summary>主窗口（单视图宿主上为 null）。</summary>
    public abstract Window? MainWindow { get; }

    /// <summary>当前激活的窗口（无激活窗口或单视图宿主上为 null）。</summary>
    public abstract Window? ActiveWindow { get; }

    /// <summary>当前所有已打开的受管窗口。</summary>
    public abstract IReadOnlyList<Window> Windows { get; }

    /// <summary>任意受管窗口打开后触发。</summary>
    public event Action<Window>? WindowOpened;

    /// <summary>任意受管窗口关闭后触发。</summary>
    public event Action<Window>? WindowClosed;

    /// <summary>当前激活窗口变化时触发。</summary>
    public event Action<Window?>? ActiveWindowChanged;

    protected void RaiseWindowOpened(Window window) => WindowOpened?.Invoke(window);
    protected void RaiseWindowClosed(Window window) => WindowClosed?.Invoke(window);
    protected void RaiseActiveWindowChanged(Window? window) => ActiveWindowChanged?.Invoke(window);

    /// <summary>按 <see cref="Window.Key"/> 查找已打开且未关闭的窗口（精确匹配，区分大小写）。</summary>
    public abstract Window? Find(string key);

    /// <summary>按条件筛选当前所有已打开的窗口（返回快照，避免遍历期间关闭窗口引发集合修改异常）。</summary>
    public virtual IReadOnlyList<Window> FindAll(Func<Window, bool> predicate)
    {
        if (predicate is null) throw new ArgumentNullException(nameof(predicate));
        var windows = Windows;
        var matches = new List<Window>();
        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (!w.IsClosed && predicate(w)) matches.Add(w);
        }
        return matches;
    }

    /// <summary>按 <see cref="Window.Key"/> 关闭匹配的窗口；未找到或关闭被取消返回 false。</summary>
    public virtual bool CloseByKey(string key)
    {
        var window = Find(key);
        if (window is null) return false;
        window.Close();
        return window.IsClosed;
    }

    /// <summary>尝试查找并激活指定键的窗口；未找到时返回 false。</summary>
    public virtual bool TryActivate(string key)
    {
        var window = Find(key);
        if (window is null) return false;
        window.BringToFront();
        return true;
    }

    /// <summary>
    /// 命名单例窗口模式：若 <paramref name="key"/> 对应的窗口已打开，直接显示并激活它；
    /// 否则调用 <paramref name="factory"/> 创建新窗口、写入 <see cref="Window.Key"/> 并显示。
    /// </summary>
    public abstract Window OpenOrActivate(string key, Func<Window> factory, Window? owner = null);

    /// <summary>显示一个窗口；<paramref name="owner"/> 非空时作为从属窗口显示。</summary>
    public abstract void Show(Window window, Window? owner = null);

    /// <summary>
    /// 模态显示窗口并异步等待关闭。未指定 <paramref name="owner"/> 时默认取 <see cref="ActiveWindow"/> ?? <see cref="MainWindow"/>。
    /// </summary>
    public abstract Task ShowDialogAsync(Window window, Window? owner = null, CancellationToken cancellationToken = default);

    /// <summary>模态显示窗口并异步等待强类型结果。</summary>
    public abstract Task<TResult?> ShowDialogAsync<TResult>(Window window, Window? owner = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 在独立 UI 线程上创建并显示一个完全隔离的窗口（design/38，D81），适用于屏幕键盘、安全键盘、BCI 辅具与无阻塞启动页。
    /// <paramref name="contentFactory"/> 会在目标 UI 线程上执行，以确保其中创建的组件与 <see cref="State{T}"/> 正确绑定到该线程。
    /// </summary>
    public virtual Task<IndependentWindowHandle> OpenOnNewThreadAsync(
        Func<Node> contentFactory,
        IndependentWindowOptions? options = null,
        CancellationToken cancellationToken = default) =>
        throw new PlatformNotSupportedException(
            "Independent UI thread windows are not supported on the current window manager or platform. Check WindowManager.SupportsIndependentWindowThreads before calling OpenOnNewThreadAsync.");

    /// <summary>尝试关闭除主窗口外的所有次级窗口（受各窗口 <see cref="Window.Closing"/> 约束）；全部关闭返回 true。</summary>
    public virtual bool CloseSecondaryWindows()
    {
        var main = MainWindow;
        var list = Windows;
        var snapshot = new Window[list.Count];
        for (int i = 0; i < list.Count; i++) snapshot[i] = list[i];

        for (int i = snapshot.Length - 1; i >= 0; i--)
        {
            var win = snapshot[i];
            if (ReferenceEquals(win, main) || win.IsClosed) continue;
            win.Close();
            if (!win.IsClosed) return false;
        }
        return true;
    }
}

/// <summary>基于 <see cref="DesktopApplicationLifetime"/> 的默认桌面窗口管理器。</summary>
public sealed class DesktopWindowManager : WindowManager
{
    readonly DesktopApplicationLifetime _lifetime;

    public DesktopWindowManager(DesktopApplicationLifetime lifetime)
    {
        _lifetime = lifetime ?? throw new ArgumentNullException(nameof(lifetime));
        _lifetime.WindowOpened += RaiseWindowOpened;
        _lifetime.WindowClosed += RaiseWindowClosed;
        _lifetime.ActiveWindowChanged += RaiseActiveWindowChanged;
    }

    public override bool SupportsMultipleWindows => true;

    public override bool SupportsIndependentWindowThreads => _lifetime.SupportsIndependentWindowThreads;

    public override Window? MainWindow => _lifetime.MainWindow;

    public override Window? ActiveWindow => _lifetime.ActiveWindow;

    public override IReadOnlyList<Window> Windows => _lifetime.Windows;

    public override Window? Find(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        var windows = _lifetime.Windows;
        for (int i = 0; i < windows.Count; i++)
        {
            var w = windows[i];
            if (!w.IsClosed && string.Equals(w.Key, key, StringComparison.Ordinal))
                return w;
        }
        return null;
    }

    public override Window OpenOrActivate(string key, Func<Window> factory, Window? owner = null)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Window key must be non-empty.", nameof(key));
        if (factory is null) throw new ArgumentNullException(nameof(factory));

        if (Find(key) is { } existing)
        {
            existing.BringToFront();
            return existing;
        }

        var created = factory() ?? throw new InvalidOperationException("Window factory returned null.");
        created.Key = key;
        Show(created, owner);
        return created;
    }

    public override void Show(Window window, Window? owner = null)
    {
        if (window is null) throw new ArgumentNullException(nameof(window));
        if (owner is not null)
            window.Show(owner);
        else
            window.Show();
    }

    public override Task ShowDialogAsync(Window window, Window? owner = null, CancellationToken cancellationToken = default)
    {
        if (window is null) throw new ArgumentNullException(nameof(window));
        var resolvedOwner = ResolveModalOwner(owner);
        return window.ShowDialogAsync(resolvedOwner, cancellationToken);
    }

    public override Task<TResult?> ShowDialogAsync<TResult>(Window window, Window? owner = null, CancellationToken cancellationToken = default) where TResult : default
    {
        if (window is null) throw new ArgumentNullException(nameof(window));
        var resolvedOwner = ResolveModalOwner(owner);
        return window.ShowDialogAsync<TResult>(resolvedOwner, cancellationToken);
    }

    public override Task<IndependentWindowHandle> OpenOnNewThreadAsync(
        Func<Node> contentFactory,
        IndependentWindowOptions? options = null,
        CancellationToken cancellationToken = default) =>
        _lifetime.OpenOnNewThreadAsync(contentFactory, options, cancellationToken);

    Window ResolveModalOwner(Window? owner)
    {
        if (owner is not null) return owner;
        var candidate = _lifetime.ActiveWindow;
        if (candidate is not null && candidate.IsShown && !candidate.IsClosed) return candidate;
        candidate = _lifetime.MainWindow;
        if (candidate is not null && candidate.IsShown && !candidate.IsClosed) return candidate;
        var windows = _lifetime.Windows;
        for (int i = windows.Count - 1; i >= 0; i--)
        {
            if (windows[i].IsShown && !windows[i].IsClosed) return windows[i];
        }
        throw new InvalidOperationException("No open owner window is available for ShowDialogAsync. Pass an explicit shown owner window.");
    }
}

/// <summary>
/// 单视图宿主（浏览器 WebAssembly、移动端等 <see cref="SingleViewApplicationLifetime"/>）上的默认窗口管理器。
/// <see cref="SupportsMultipleWindows"/> 为 false；可通过 <see cref="ModalFallbackHandler"/> 注册应用内弹层降级，
/// 否则调用建窗/模态方法时明确抛出 <see cref="PlatformNotSupportedException"/>。
/// </summary>
public sealed class SingleViewWindowManager : WindowManager
{
    static readonly IReadOnlyList<Window> EmptyWindows = Array.Empty<Window>();

    /// <summary>
    /// 可选的单视图模态降级处理器：当应用在移动端 / Web 上调用 <see cref="ShowDialogAsync"/> 时，
    /// 可借此将 <see cref="Window.Content"/> 挂载到应用内 <c>Portal</c> 弹层并返回结果。
    /// </summary>
    public Func<Window, CancellationToken, Task<object?>>? ModalFallbackHandler { get; set; }

    public override bool SupportsMultipleWindows => false;

    public override Window? MainWindow => null;

    public override Window? ActiveWindow => null;

    public override IReadOnlyList<Window> Windows => EmptyWindows;

    public override Window? Find(string key) => null;

    public override Window OpenOrActivate(string key, Func<Window> factory, Window? owner = null) =>
        throw new PlatformNotSupportedException("Multiple native windows are not supported on a single-view application lifetime. Check WindowManager.SupportsMultipleWindows before opening secondary windows.");

    public override void Show(Window window, Window? owner = null) =>
        throw new PlatformNotSupportedException("Multiple native windows are not supported on a single-view application lifetime. Check WindowManager.SupportsMultipleWindows before opening secondary windows.");

    public override async Task ShowDialogAsync(Window window, Window? owner = null, CancellationToken cancellationToken = default)
    {
        if (window is null) throw new ArgumentNullException(nameof(window));
        if (ModalFallbackHandler is null)
            throw new PlatformNotSupportedException("Modal native windows are not supported on a single-view application lifetime. Configure SingleViewWindowManager.ModalFallbackHandler or use an in-app overlay dialog.");
        _ = await ModalFallbackHandler(window, cancellationToken).ConfigureAwait(false);
    }

    public override async Task<TResult?> ShowDialogAsync<TResult>(Window window, Window? owner = null, CancellationToken cancellationToken = default) where TResult : default
    {
        if (window is null) throw new ArgumentNullException(nameof(window));
        if (ModalFallbackHandler is null)
            throw new PlatformNotSupportedException("Modal native windows are not supported on a single-view application lifetime. Configure SingleViewWindowManager.ModalFallbackHandler or use an in-app overlay dialog.");
        object? result = await ModalFallbackHandler(window, cancellationToken).ConfigureAwait(false);
        if (result is null) return default;
        if (result is TResult typed) return typed;
        throw new InvalidCastException(
            $"Fallback dialog completed with result of type '{result.GetType().FullName}', which cannot be cast to '{typeof(TResult).FullName}'.");
    }
}
