using System;
using AwAUI.Graphics;
using AwAUI.Threading;

namespace AwAUI.Platform;

/// <summary>
/// 平台后端（design/04）。把操作系统的窗口、输入、系统服务翻译成统一接口；
/// 不知道元素树，也不知道渲染后端，只通过 <see cref="Graphics.NativeSurface"/> 交出可绘制的表面。
/// </summary>
public abstract class PlatformBackend
{
    public abstract string Name { get; }

    /// <summary>主线程调度器。</summary>
    public abstract IDispatcher Dispatcher { get; }

    /// <summary>创建顶层窗口（移动端与 Web 上为唯一的根视图）。</summary>
    public abstract WindowImpl CreateWindow(WindowOptions options);

    /// <summary>运行主消息循环，直到 <see cref="Exit"/> 被调用或最后一个窗口关闭（见 <see cref="ExitOnLastWindowClose"/>）。</summary>
    public abstract void Run();

    public abstract void Exit();

    /// <summary>
    /// 最后一个窗口关闭时是否自动退出消息循环。默认为 true；
    /// 托盘常驻应用（<c>ShutdownMode.OnExplicitShutdown</c>）会由桌面生命周期设为 false。
    /// </summary>
    public virtual bool ExitOnLastWindowClose { get; set; } = true;

    /// <summary>
    /// 当前平台后端是否允许在同一进程的不同线程上创建独立的消息循环与窗口（design/38，D80）。
    /// Windows（Win32）与 Headless 返回 true；macOS（AppKit 强制单主线程）、移动端与 Web 返回 false。
    /// </summary>
    public virtual bool SupportsMultipleUiThreads => false;

    /// <summary>系统剪贴板；平台不支持时为 null。默认取 <see cref="GetService{T}"/>。</summary>
    public virtual Clipboard? Clipboard => GetService<Clipboard>();

    /// <summary>显示器集合；平台不支持时为 null。默认取 <see cref="GetService{T}"/>。</summary>
    public virtual Screens? Screens => GetService<Screens>();

    /// <summary>文件与目录选择器；平台不支持时为 null。默认取 <see cref="GetService{T}"/>。</summary>
    public virtual StorageProvider? StorageProvider => GetService<StorageProvider>();

    /// <summary>打开 URI / 文件；平台不支持时为 null。默认取 <see cref="GetService{T}"/>。</summary>
    public virtual Launcher? Launcher => GetService<Launcher>();

    /// <summary>系统通知服务；平台不支持时为 null。默认取 <see cref="GetService{T}"/>。</summary>
    public virtual NotificationService? Notifications => GetService<NotificationService>();

    /// <summary>地址栏 / 历史记录服务（浏览器 History API）；平台不支持时为 null。默认取 <see cref="GetService{T}"/>。</summary>
    public virtual LocationHistoryService? LocationHistory => GetService<LocationHistoryService>();

    /// <summary>可选服务（剪贴板、文件对话框、系统通知、触觉反馈……）。不支持时返回 null。</summary>
    public virtual T? GetService<T>() where T : class => null;
}

public sealed class WindowOptions
{
    /// <summary>复制窗口配置。图标、所有者和不可变的输入区域等引用保留原对象。</summary>
    public WindowOptions Clone() => (WindowOptions)MemberwiseClone();

    public string Title { get; set; } = "AwAUI";
    public Size Size { get; set; } = new(800, 600);
    public bool Resizable { get; set; } = true;

    /// <summary>初始位置（屏幕逻辑像素）；null 时按 <see cref="StartupLocation"/> 决定。</summary>
    public Point? Position { get; set; }

    /// <summary>初始位置策略；<see cref="WindowStartupLocation.Manual"/> 时使用 <see cref="Position"/>，未给位置则交给平台。</summary>
    public WindowStartupLocation StartupLocation { get; set; } = WindowStartupLocation.Manual;

    /// <summary>初始窗口状态。</summary>
    public WindowState State { get; set; } = WindowState.Normal;

    /// <summary>是否置顶。</summary>
    public bool Topmost { get; set; }

    /// <summary>
    /// 是否将窗口从操作系统级屏幕录制与截屏中排除（如 Win10 2004+ <c>SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)</c>、
    /// macOS <c>NSWindow.sharingType = NSWindowSharingNone</c>）。
    /// 默认为 <c>false</c>；不支持的平台或旧版本系统静默忽略，可通过 <see cref="WindowCapabilities.ExcludeFromCapture"/> 探测能力。
    /// </summary>
    public bool ExcludeFromCapture { get; set; }

    /// <summary>窗口最小宽度（逻辑像素）；null 表示平台默认。</summary>
    public double? MinWidth { get; set; }

    /// <summary>窗口最小高度（逻辑像素）；null 表示平台默认。</summary>
    public double? MinHeight { get; set; }

    /// <summary>窗口最大宽度（逻辑像素）；null 表示平台默认。</summary>
    public double? MaxWidth { get; set; }

    /// <summary>窗口最大高度（逻辑像素）；null 表示平台默认。</summary>
    public double? MaxHeight { get; set; }

    /// <summary>窗口图标；null 表示平台默认图标。后端可读取像素并转换为平台图标。</summary>
    public Bitmap? Icon { get; set; }

    /// <summary>是否在任务栏/程序坞中显示（支持的平台）。</summary>
    public bool ShowInTaskbar { get; set; } = true;

    /// <summary>
    /// 首次显示或从隐藏恢复时是否主动激活窗口（design/38，D79）。默认为 true；
    /// 设为 false 时显示窗口但不抢占当前前台窗口焦点（如通知浮窗、辅助提示窗）。
    /// </summary>
    public bool ShowActivated { get; set; } = true;

    /// <summary>
    /// 窗口是否允许被系统或用户点击激活（design/38，D79）。默认为 true；
    /// 设为 false 时窗口可接收指针/触摸输入但不夺取前台激活状态（Win32 <c>WS_EX_NOACTIVATE</c> + <c>MA_NOACTIVATE</c>，适用于屏幕键盘、安全键盘与悬浮工具窗），
    /// 且自动隐含 <see cref="ShowActivated"/> 为 false。
    /// </summary>
    public bool CanActivate { get; set; } = true;

    /// <summary>按内容调整窗口尺寸的策略。</summary>
    public SizeToContent SizeToContent { get; set; } = SizeToContent.Manual;

    /// <summary>
    /// 所有者窗口（design/04「所有者与模态」）：本窗口总在所有者之上、随其最小化 / 关闭，
    /// <see cref="WindowStartupLocation.CenterOwner"/> 以它为基准。必须由同一个后端创建；null 表示顶层窗口。
    /// </summary>
    public WindowImpl? Owner { get; set; }

    /// <summary>
    /// 系统模态：显示期间所有者窗口不接收输入（Win32 EnableWindow(false)、macOS sheet / 模态会话、
    /// X11 _NET_WM_STATE_MODAL）。没有 <see cref="Owner"/> 时忽略。
    /// </summary>
    public bool IsModal { get; set; }

    /// <summary>
    /// 窗口背景透明（逐像素 alpha）：客户区未绘制的部分透出桌面。后端不支持时忽略（窗口保持不透明）。
    /// </summary>
    public bool TransparentBackground { get; set; }

    /// <summary>初始系统输入区域；null 使用平台默认值。</summary>
    public WindowInputRegion? InputRegion { get; set; }

    /// <summary>桌面组件的可选窗口角色。null 使用常规应用窗口。</summary>
    public DesktopLayerOptions? DesktopLayer { get; set; }

    /// <summary>
    /// 操作系统级窗口背景材质（design/58，D89）：如 Windows 11 Mica / Acrylic、macOS Vibrancy、HarmonyOS Glass。
    /// 默认 <see cref="WindowBackdrop.None"/>；后端或系统版本不支持时优雅降级为不透明窗口。
    /// </summary>
    public WindowBackdrop Backdrop { get; set; } = WindowBackdrop.None;

    /// <summary>背景材质区域的圆角半径（逻辑像素），默认 0 为矩形。不改变窗口输入区域或内容裁剪。</summary>
    public double BackdropCornerRadius
    {
        get;
        set
        {
            if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// 顶层窗口外框圆角策略（design/58，D94）：Windows 11（Build 22000+）映射到 <c>DWMWA_WINDOW_CORNER_PREFERENCE</c>。
    /// 默认 <see cref="WindowCornerPreference.Default"/>。
    /// </summary>
    public WindowCornerPreference CornerPreference { get; set; } = WindowCornerPreference.Default;

    /// <summary>
    /// 窗口级原生外框与系统材质的浅色 / 深色外观覆写（design/58，D94）。
    /// 默认 <see cref="WindowTheme.System"/>（跟随操作系统偏好）；应用内部独立切换明暗主题时可显式指定 <see cref="WindowTheme.Light"/> 或 <see cref="WindowTheme.Dark"/>。
    /// </summary>
    public WindowTheme Theme { get; set; } = WindowTheme.System;

    /// <summary>
    /// 窗口原生外框边框颜色（design/58，D94；Windows 11 <c>DWMWA_BORDER_COLOR</c>）。
    /// <c>null</c> 表示跟随系统默认边框色；<see cref="Color.Transparent"/>（Alpha = 0）表示隐藏 Win11 默认 1px 边框（<c>DWMWA_COLOR_NONE</c>）；
    /// 其他颜色按 RGB 应用自定义边框色。
    /// </summary>
    public Color? BorderColor { get; set; }

    /// <summary>
    /// 原生系统标题栏背景颜色（design/58，D94；Windows 11 <c>DWMWA_CAPTION_COLOR</c>，仅在 <see cref="WindowDecorations.System"/> 模式下可见）。
    /// <c>null</c> 表示跟随系统默认标题栏颜色。
    /// </summary>
    public Color? TitleBarColor { get; set; }

    /// <summary>
    /// 原生系统标题栏文字颜色（design/58，D94；Windows 11 <c>DWMWA_TEXT_COLOR</c>，仅在 <see cref="WindowDecorations.System"/> 模式下可见）。
    /// <c>null</c> 表示跟随系统默认标题文字颜色。
    /// </summary>
    public Color? TitleBarTextColor { get; set; }

    /// <summary>窗口的文字抗锯齿方式。默认灰度；Windows 软件渲染和 D3D11 GPU 窗口均支持选择 LCD 子像素抗锯齿。</summary>
    public TextAntialiasingMode TextAntialiasing { get; set; } = TextAntialiasingMode.Grayscale;

    /// <summary>
    /// 应用标识（反向 DNS，例如 <c>com.example.app</c>）。Wayland 上对应
    /// <c>xdg_toplevel.set_app_id</c>（任务栏 / 应用菜单分组），Android / iOS 上作为包标识的提示；
    /// 其他平台忽略。null 时由后端使用默认值。
    /// </summary>
    public string? AppId { get; set; }

    /// <summary>
    /// 窗口边框与标题栏（design/04「窗口装饰」、design/58）。桌面端需要自绘标题栏且保留系统原生行为
    /// （如 Windows 11 拖顶自动最大化、贴边分屏与 Snap Layouts）时推荐使用 <see cref="WindowDecorations.ExtendClientArea"/>；
    /// 启动页或异形无框浮窗可使用 <see cref="WindowDecorations.None"/> 并经 <see cref="IWindowChrome"/> 控制拖动。
    /// 移动端与 Web 后端忽略此选项。
    /// </summary>
    public WindowDecorations Decorations { get; set; } = WindowDecorations.System;
}

/// <summary>窗口的文字抗锯齿偏好，不影响文字布局。</summary>
public enum TextAntialiasingMode
{
    /// <summary>保持原有灰度抗锯齿。</summary>
    Grayscale,
    /// <summary>按系统偏好与当前呈现条件选择 LCD 子像素抗锯齿；不满足条件时仍使用灰度。</summary>
    Auto,
}

/// <summary>窗口装饰方式。</summary>
public enum WindowDecorations
{
    /// <summary>系统标题栏与边框（默认）。</summary>
    System,

    /// <summary>
    /// 无系统边框（Windows 为纯 <c>WS_POPUP</c>）：客户区覆盖整个窗口，适用于启动页、悬浮工具条或异形透明浮窗（design/04）。
    /// 拖动 / 最小化 / 最大化用 <see cref="IWindowChrome"/>；在 Windows 上不具备系统框架样式，不会触发拖顶自动最大化、
    /// 贴边分屏（Aero Snap）或 Win11 Snap Layouts（常规桌面自绘标题栏请改用 <see cref="ExtendClientArea"/>）。
    /// </summary>
    None,

    /// <summary>
    /// 扩展客户区到标题栏（design/58，D90；常规桌面应用自绘标题栏推荐）：客户区延伸铺满窗口顶部，同时保留系统窗口帧、
    /// 原生阴影/圆角、边缘缩放与贴靠能力（Windows 为 <c>WS_OVERLAPPEDWINDOW + WM_NCCALCSIZE + WM_NCHITTEST</c>，
    /// 原生支持拖顶自动最大化、左右贴边分屏、双击最大化与 Win11 Snap Layouts；
    /// macOS 为 <c>FullSizeContentView</c> + 透明标题栏 + 原生交通灯按钮）。
    /// </summary>
    ExtendClientArea,
}
