using System;
using System.Collections.Generic;
using AwAUI.Graphics;

namespace AwAUI.Platform;

/// <summary>
/// 原生菜单的平台无关模型（design/04「原生菜单」）：macOS 应用菜单栏、Win32 窗口菜单栏、托盘图标菜单共用。
/// 模型是可变的；修改后调用 <see cref="NativeMenu.NotifyChanged"/> 让宿主重建原生菜单。
/// </summary>
public sealed class NativeMenu
{
    /// <summary>菜单项（按显示顺序）。</summary>
    public IList<NativeMenuItem> Items { get; } = new List<NativeMenuItem>();

    /// <summary>模型变化（项增删、文本 / 启用 / 勾选状态改变）。</summary>
    public event Action? Changed;

    /// <summary>通知宿主模型已变化。</summary>
    public void NotifyChanged() => Changed?.Invoke();
}

/// <summary>原生菜单项。</summary>
public sealed class NativeMenuItem
{
    public NativeMenuItem() { }

    public NativeMenuItem(string text, Action? click = null)
    {
        Text = text;
        if (click is not null) Click += click;
    }

    /// <summary>分隔线。</summary>
    public static NativeMenuItem Separator() => new NativeMenuItem { IsSeparator = true };

    /// <summary>显示文本；<c>&amp;</c> 标记助记符（不支持的平台剥离）。</summary>
    public string Text { get; set; } = "";

    /// <summary>快捷键，格式与 <c>aria-keyshortcuts</c> 相同（例如 <c>Control+S</c>、<c>Meta+Shift+Z</c>）；null 表示没有。</summary>
    public string? Gesture { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>勾选状态；null 表示不是可勾选项。</summary>
    public bool? IsChecked { get; set; }

    public bool IsSeparator { get; set; }

    /// <summary>子菜单；null 表示普通项。</summary>
    public NativeMenu? Submenu { get; set; }

    /// <summary>
    /// 平台标准角色（macOS：about / quit / hide / services 等放入应用菜单的项）。其他平台忽略。
    /// </summary>
    public NativeMenuItemRole Role { get; set; }

    /// <summary>用户选择了该项（在 UI 线程触发）。</summary>
    public event Action? Click;

    /// <summary>由平台后端调用。禁用项与分隔线不触发。</summary>
    public void RaiseClick()
    {
        if (IsEnabled && !IsSeparator) Click?.Invoke();
    }
}

/// <summary>菜单项的平台标准角色。</summary>
public enum NativeMenuItemRole
{
    None,
    About,
    Preferences,
    Services,
    Hide,
    HideOthers,
    ShowAll,
    Quit,
}

/// <summary>
/// 原生菜单栏宿主。窗口级菜单栏经 <c>WindowImpl.GetFeature&lt;NativeMenuBar&gt;()</c> 查询（Win32 / X11 无全局菜单时为 null），
/// 应用级菜单栏（macOS）经 <c>PlatformBackend.GetService&lt;NativeMenuBar&gt;()</c> 查询。
/// </summary>
public abstract class NativeMenuBar
{
    /// <summary>平台是否真正提供这项服务；<see cref="PlatformServices"/> 在平台缺失时返回的占位实现为 false。</summary>
    public virtual bool IsSupported => true;

    /// <summary>当前菜单；null 表示恢复平台默认菜单。</summary>
    public abstract NativeMenu? Menu { get; set; }
}

/// <summary>托盘图标同时设置 <see cref="TrayIcon.Menu"/> 时的左键点击行为。</summary>
public enum TrayIconClickBehavior
{
    /// <summary>遵循平台惯例（Windows / Linux 左键触发 Clicked、右键弹菜单；macOS 有菜单时点击弹菜单）。</summary>
    PlatformDefault,

    /// <summary>主点击（左键）触发 <see cref="TrayIcon.Clicked"/>，次要点击（右键）弹出 <see cref="TrayIcon.Menu"/>。</summary>
    ClickOpensActionRightClickOpensMenu,

    /// <summary>左键与右键均弹出 <see cref="TrayIcon.Menu"/>。</summary>
    ClickOpensMenu,
}

/// <summary>
/// 系统托盘 / 状态栏图标（design/04「托盘」）。由 <see cref="TrayIconProvider.Create"/> 创建，Dispose 时移除。
/// </summary>
public abstract class TrayIcon : IDisposable
{
    Action? _contextRequested;

    /// <summary>图标；null 时使用应用默认图标。</summary>
    public abstract Bitmap? Icon { get; set; }

    public abstract string? ToolTip { get; set; }

    /// <summary>状态栏短文本标题（macOS NSStatusBarButton 等支持文字的平台生效，其余平台忽略）。</summary>
    public virtual string? Title { get => null; set { } }

    /// <summary>图标是否为单色模板图（macOS 上随菜单栏深浅色自动反色）；默认 false。</summary>
    public virtual bool IsTemplateIcon { get => false; set { } }

    /// <summary>右键 / 次要点击弹出的菜单；为 null 时右键改为触发 <see cref="ContextRequested"/>。</summary>
    public abstract NativeMenu? Menu { get; set; }

    /// <summary>托盘图标左键点击行为策略。</summary>
    public virtual TrayIconClickBehavior ClickBehavior
    {
        get => TrayIconClickBehavior.PlatformDefault;
        set { }
    }

    public abstract bool IsVisible { get; set; }

    /// <summary>主要点击（左键）。</summary>
    public event Action? Clicked;

    /// <summary>主要双击（Windows 等支持双击的平台触发）。</summary>
    public event Action? DoubleClicked;

    /// <summary>
    /// 用户请求图标的上下文菜单（右键，或图标有键盘焦点时的菜单键），供应用显示自绘的菜单或浮层。
    /// 只在 <see cref="Menu"/> 为 null 时触发，在 UI 线程上同步调用（Windows 上此时进程可以取得前台）。
    /// <para>GNOME 的 AppIndicator 扩展不把右键通知给应用，在那里不会触发；请同时提供 <see cref="Clicked"/> 或窗口内的入口。</para>
    /// </summary>
    public event Action? ContextRequested
    {
        add
        {
            bool had = HasContextRequestedHandlers;
            _contextRequested += value;
            if (had != HasContextRequestedHandlers) OnContextRequestedHandlersChanged();
        }
        remove
        {
            bool had = HasContextRequestedHandlers;
            _contextRequested -= value;
            if (had != HasContextRequestedHandlers) OnContextRequestedHandlersChanged();
        }
    }

    /// <summary>是否有 <see cref="ContextRequested"/> 的订阅者。</summary>
    protected bool HasContextRequestedHandlers => _contextRequested is not null;

    /// <summary><see cref="HasContextRequestedHandlers"/> 变化后调用；需要据此调整原生状态的平台重写它。</summary>
    protected virtual void OnContextRequestedHandlersChanged() { }

    /// <summary>触发 <see cref="ContextRequested"/>；设置了 <see cref="Menu"/> 时不触发。</summary>
    protected void OnContextRequested()
    {
        if (Menu is null) _contextRequested?.Invoke();
    }

    protected void OnClicked() => Clicked?.Invoke();

    protected void OnDoubleClicked() => DoubleClicked?.Invoke();

    public abstract void Dispose();
}

/// <summary>托盘图标工厂，经 <c>PlatformBackend.GetService&lt;TrayIconProvider&gt;()</c> 查询；平台没有托盘时为 null。</summary>
public abstract class TrayIconProvider
{
    /// <summary>平台是否真正提供这项服务；<see cref="PlatformServices"/> 在平台缺失时返回的占位实现为 false。</summary>
    public virtual bool IsSupported => true;

    public abstract TrayIcon Create();
}
