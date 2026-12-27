using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 顶层窗口（design/01 规则 5、design/35）：把一棵 <see cref="Node"/> 树挂到一个平台窗口上，并加入
/// <see cref="Application.Current"/> 的生命周期。
/// <para>
/// 窗口由应用创建（通常在 <see cref="Application.OnFrameworkInitializationCompleted"/> 或交互事件里），
/// <see cref="Show()"/> 时登记到 <see cref="DesktopApplicationLifetime.Windows"/>；关闭按钮与
/// <see cref="Close()"/> 汇聚到 <see cref="Closing"/>，可取消。支持类型安全的父子窗口关系
/// （<see cref="Owner"/> / <see cref="Show(Window)"/>）与异步模态对话框（<see cref="ShowDialogAsync(Window, CancellationToken)"/> /
/// <see cref="ShowDialogAsync{TResult}(Window, CancellationToken)"/> / <see cref="Close(object?)"/>）。
/// </para>
/// <para>
/// 自绘标题栏：常规桌面主窗口推荐把 <see cref="WindowOptions.Decorations"/> 设为 <see cref="WindowDecorations.ExtendClientArea"/>，
/// 在标题栏元素上声明 <c>data-window-region="caption"</c>（按钮声明 <c>minimize</c> / <c>maximize</c> / <c>close</c>）即可原生获得
/// 拖动、拖顶自动最大化、贴边分屏、双击最大化与 Windows 11 Snap Layouts；启动页或异形无框浮窗可设为
/// <see cref="WindowDecorations.None"/>，并在按下事件调用 <see cref="BeginDragMove"/> 与 <see cref="BeginDragResize"/>。
/// 组件内用 <c>HostWindow</c> 拿到所在窗口，按钮调用 <see cref="Minimize"/>、<see cref="ToggleMaximize"/> 与 <see cref="Close()"/>。
/// 平台不支持这些动作时方法返回 false。
/// </para>
/// </summary>
public sealed class Window
{
    readonly List<Window> _ownedWindows = new();
    readonly List<Window> _modalChildren = new();
    Node? _content;
    UIHost? _host;
    Window? _owner;
    Point _restorePosition;
    Size _restoreSize;
    bool _hasRestoreBounds;
    bool _shown;
    bool _closed;
    bool _isModal;
    bool _modalLockHeld;
    bool _hasPendingDialogResult;
    object? _pendingDialogResult;
    TaskCompletionSource<object?>? _dialogTcs;
    CancellationTokenRegistration _dialogCtRegistration;
    Func<Point, WindowHitTestKind>? _nonClientHitTest;
    Thickness _frameShadowInsets;

    public Window() : this(new WindowOptions())
    {
    }

    public Window(WindowOptions options)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>平台窗口选项（标题、初始大小、是否可缩放、装饰方式等）。</summary>
    public WindowOptions Options { get; }

    /// <summary>可选窗口键（供 <see cref="WindowManager"/> 按键查找或复用单例窗口）。</summary>
    public string? Key { get; set; }

    /// <summary>可选关联业务数据（便于窗口编排或诊断识别）。</summary>
    public object? Tag { get; set; }

    /// <summary>当前窗口实际具备的平台能力位（design/35，D73）；未显示前返回 <see cref="WindowCapabilities.None"/>。</summary>
    public WindowCapabilities Capabilities => _host?.Window.Capabilities ?? WindowCapabilities.None;

    /// <summary>
    /// 尝试获取底层平台原生窗口句柄（Win32 <c>HWND</c>、X11 <c>XID</c>/<c>Display*</c>、macOS <c>NSWindow</c>、Wayland <c>wl_surface</c> 等）。
    /// 窗口尚未显示、已关闭或当前平台后端无原生句柄时返回 <c>null</c>。
    /// </summary>
    public PlatformHandle? TryGetPlatformHandle() => _closed ? null : _host?.Window.TryGetPlatformHandle();

    /// <summary>窗口内容；可在显示前或显示/隐藏后动态替换或置空（关闭后不可修改）。</summary>
    public Node? Content
    {
        get => _content;
        set
        {
            if (_closed) throw new InvalidOperationException("Content cannot be changed after the window is closed.");
            if (ReferenceEquals(_content, value)) return;
            _content = value;
            if (_host is { } host && (_shown || host.Root.RootNode is not null || host.Root.PendingRoot is not null))
            {
                if (value is not null) host.Mount(value);
                else host.Unmount();
            }
        }
    }

    /// <summary>窗口级样式表：显示时在应用样式之后、组件样式之前加入级联。</summary>
    public IList<StyleSheet> Styles { get; } = new List<StyleSheet>();

    /// <summary>
    /// 所有者窗口（design/35，D74）；只能在 <see cref="Show()"/> 之前设置（或通过 <see cref="Show(Window)"/> /
    /// <see cref="ShowDialogAsync(Window, CancellationToken)"/> 传入）。显示时自动桥接到 <see cref="WindowOptions.Owner"/>。
    /// </summary>
    public Window? Owner
    {
        get => _owner;
        set
        {
            if (_shown) throw new InvalidOperationException("Owner cannot be changed after the window is shown.");
            if (ReferenceEquals(value, this))
                throw new InvalidOperationException("A window cannot be its own owner.");
            _owner = value;
        }
    }

    /// <summary>当前以本窗口为所有者的存活子窗口集合（按显示顺序）。</summary>
    public IReadOnlyList<Window> OwnedWindows => _ownedWindows;

    /// <summary>当前窗口是否以模态对话框方式打开。</summary>
    public bool IsModal => _isModal;

    /// <summary>当前窗口是否正被一个或多个模态子窗口阻塞输入。</summary>
    public bool IsModalBlocked => _modalChildren.Count > 0;

    /// <summary>模态对话框的返回结果；仅在调用 <see cref="Close(object?)"/> 且关闭未被取消后赋值。</summary>
    public object? DialogResult { get; private set; }

    internal List<Window> ModalChildrenInternal => _modalChildren;

    /// <summary>标题（显示后可改，立即转发给平台窗口）。</summary>
    public string Title
    {
        get => Options.Title;
        set
        {
            Options.Title = value ?? "";
            _host?.Window.SetTitle(Options.Title);
        }
    }

    /// <summary>窗口 / 任务栏图标（显示前写入 <see cref="WindowOptions.Icon"/>，显示后动态转发给平台窗口；传 <c>null</c> 恢复平台默认图标）。</summary>
    public Bitmap? Icon
    {
        get => Options.Icon;
        set
        {
            Options.Icon = value;
            _host?.Window.SetIcon(value);
        }
    }

    /// <summary>窗口装饰方式。只能在 <see cref="Show()"/> 之前修改。</summary>
    public WindowDecorations Decorations
    {
        get => Options.Decorations;
        set
        {
            if (_shown) throw new InvalidOperationException("Decorations cannot be changed after the window is shown.");
            Options.Decorations = value;
        }
    }

    /// <summary>
    /// 操作系统级窗口背景材质（design/58，D89）：如 Windows 11 Mica / Acrylic、macOS Vibrancy。
    /// 显示前写入 <see cref="WindowOptions.Backdrop"/>，显示后动态转发给平台窗口并在未显式覆盖清屏色时同步透明清屏。
    /// </summary>
    public WindowBackdrop Backdrop
    {
        get => _host?.Window.Backdrop ?? Options.Backdrop;
        set
        {
            Options.Backdrop = value;
            if (_host is { } host)
            {
                if (host.Window.SetBackdrop(value))
                {
                    host.SyncBackdropClearColor(host.Window.Backdrop);
                    host.RequestFrame();
                }
            }
        }
    }

    /// <summary>
    /// 顶层窗口外框圆角策略（design/58，D94；Win11 <c>DWMWA_WINDOW_CORNER_PREFERENCE</c>）。
    /// 显示前写入 <see cref="WindowOptions.CornerPreference"/>，显示后动态转发给平台窗口。
    /// </summary>
    public WindowCornerPreference CornerPreference
    {
        get => _host?.Window.CornerPreference ?? Options.CornerPreference;
        set
        {
            Options.CornerPreference = value;
            _host?.Window.SetCornerPreference(value);
        }
    }

    /// <summary>
    /// 窗口级原生外框与系统材质的浅色 / 深色外观覆写（design/58，D94）。
    /// 显示前写入 <see cref="WindowOptions.Theme"/>，显示后动态转发给平台窗口（同步 Win11 Mica/标题栏与 macOS Vibrancy）。
    /// </summary>
    public WindowTheme Theme
    {
        get => _host?.Window.Theme ?? Options.Theme;
        set
        {
            Options.Theme = value;
            if (_host is { } host && host.Window.SetTheme(value))
                host.RequestFrame();
        }
    }

    /// <summary>
    /// 窗口原生外框边框颜色（design/58，D94；Win11 <c>DWMWA_BORDER_COLOR</c>）。
    /// 传 <c>null</c> 恢复系统默认，传 <see cref="Color.Transparent"/> 隐藏 Win11 默认 1px 边框。
    /// </summary>
    public Color? BorderColor
    {
        get => _host?.Window.BorderColor ?? Options.BorderColor;
        set
        {
            Options.BorderColor = value;
            _host?.Window.SetBorderColor(value);
        }
    }

    /// <summary>
    /// 原生系统标题栏背景颜色（design/58，D94；Win11 <c>DWMWA_CAPTION_COLOR</c>）。传 <c>null</c> 恢复系统默认。
    /// </summary>
    public Color? TitleBarColor
    {
        get => _host?.Window.TitleBarColor ?? Options.TitleBarColor;
        set
        {
            Options.TitleBarColor = value;
            _host?.Window.SetTitleBarColor(value);
        }
    }

    /// <summary>
    /// 原生系统标题栏文字颜色（design/58，D94；Win11 <c>DWMWA_TEXT_COLOR</c>）。传 <c>null</c> 恢复系统默认。
    /// </summary>
    public Color? TitleBarTextColor
    {
        get => _host?.Window.TitleBarTextColor ?? Options.TitleBarTextColor;
        set
        {
            Options.TitleBarTextColor = value;
            _host?.Window.SetTitleBarTextColor(value);
        }
    }

    /// <summary>
    /// 扩展客户区模式（<see cref="WindowDecorations.ExtendClientArea"/>）下原生标题栏与系统按钮占用的安全内边距（逻辑像素）。
    /// 未显示或非扩展模式时返回 <see cref="Thickness.Zero"/>。
    /// </summary>
    public Thickness TitleBarInsets => _host?.Window.TitleBarInsets ?? Thickness.Zero;

    /// <summary>
    /// 当前窗口是否实际处于客户端自绘装饰（CSD）状态（design/58，D95）。
    /// 在 Wayland GNOME 等不提供服务端标题栏的合成器下，即便请求 <see cref="WindowDecorations.System"/> 也会返回 <c>true</c>。
    /// </summary>
    public bool UsesClientSideDecorations =>
        _host?.Window.UsesClientSideDecorations ?? (Options.Decorations != WindowDecorations.System);

    /// <summary>合成器背景材质区域圆角半径，单位为逻辑像素。</summary>
    public double BackdropCornerRadius
    {
        get => Options.BackdropCornerRadius;
        set
        {
            Options.BackdropCornerRadius = value;
            _host?.Window.SetBackdropCornerRadius(value);
        }
    }

    /// <summary>系统级输入区域，null 恢复默认。支持情况见 <see cref="WindowCapabilities.InputRegion"/>。</summary>
    public WindowInputRegion? InputRegion
    {
        get => Options.InputRegion;
        set
        {
            Options.InputRegion = value;
            _host?.Window.SetInputRegion(value);
        }
    }

    /// <summary>
    /// 客户端自绘阴影的外围逻辑内边距（Wayland <c>xdg_surface.set_window_geometry</c> / X11 <c>_GTK_FRAME_EXTENTS</c>）。
    /// </summary>
    public Thickness FrameShadowInsets
    {
        get => _host?.Window.FrameShadowInsets ?? _frameShadowInsets;
        set
        {
            _frameShadowInsets = value;
            _host?.Window.SetFrameShadowInsets(value);
        }
    }

    /// <summary>扩展客户区模式下原生标题栏/系统按钮避让区变化时触发（例如 macOS 进入或退出全屏）。</summary>
    public event Action<Window>? TitleBarInsetsChanged;

    /// <summary>
    /// 非客户区命中测试回调（design/58，D90–D91）：输入客户区逻辑坐标，返回标题栏拖动区、缩放边缘或最小化/最大化/关闭按钮热区。
    /// 返回 <see cref="WindowHitTestKind.Default"/> 时自动回落至元素树的 <c>data-window-region</c> 声明式命中测试。
    /// </summary>
    public Func<Point, WindowHitTestKind>? NonClientHitTest
    {
        get => _nonClientHitTest;
        set
        {
            _nonClientHitTest = value;
            if (_host is not null) _host.NonClientHitTest = value;
        }
    }

    /// <summary>客户区尺寸（逻辑像素）；未显示时为初始尺寸。程序调整请调用 <see cref="Resize"/>。</summary>
    public Size ClientSize => _host?.Window.ClientSize ?? Options.Size;

    /// <summary>程序调整客户区逻辑尺寸（未显示时更新初始尺寸，显示后转发给平台窗口）。</summary>
    public void Resize(Size clientSize)
    {
        Options.Size = clientSize;
        if (WindowState == WindowState.Normal)
        {
            _restoreSize = clientSize;
            _hasRestoreBounds = true;
        }
        _host?.Window.SetClientSize(clientSize);
    }

    /// <summary>最小宽度（逻辑像素）；运行时修改会同步到平台窗口。</summary>
    public double? MinWidth
    {
        get => Options.MinWidth;
        set
        {
            Options.MinWidth = value;
            SyncSizeConstraints();
        }
    }

    /// <summary>最小高度（逻辑像素）；运行时修改会同步到平台窗口。</summary>
    public double? MinHeight
    {
        get => Options.MinHeight;
        set
        {
            Options.MinHeight = value;
            SyncSizeConstraints();
        }
    }

    /// <summary>最大宽度（逻辑像素）；运行时修改会同步到平台窗口。</summary>
    public double? MaxWidth
    {
        get => Options.MaxWidth;
        set
        {
            Options.MaxWidth = value;
            SyncSizeConstraints();
        }
    }

    /// <summary>最大高度（逻辑像素）；运行时修改会同步到平台窗口。</summary>
    public double? MaxHeight
    {
        get => Options.MaxHeight;
        set
        {
            Options.MaxHeight = value;
            SyncSizeConstraints();
        }
    }

    /// <summary>是否允许用户交互调整窗口尺寸。</summary>
    public bool Resizable
    {
        get => Options.Resizable;
        set
        {
            Options.Resizable = value;
            _host?.Window.SetResizable(value);
        }
    }

    /// <summary>首次显示时的位置策略。只能在 <see cref="Show()"/> 之前修改。</summary>
    public WindowStartupLocation StartupLocation
    {
        get => Options.StartupLocation;
        set
        {
            if (_shown) throw new InvalidOperationException("StartupLocation cannot be changed after the window is shown.");
            Options.StartupLocation = value;
        }
    }

    /// <summary>按内容调整窗口尺寸策略。只能在 <see cref="Show()"/> 之前修改。</summary>
    public SizeToContent SizeToContent
    {
        get => Options.SizeToContent;
        set
        {
            if (_shown) throw new InvalidOperationException("SizeToContent cannot be changed after the window is shown.");
            Options.SizeToContent = value;
        }
    }

    /// <summary>是否在任务栏 / 窗口菜单中显示。只能在 <see cref="Show()"/> 之前修改。</summary>
    public bool ShowInTaskbar
    {
        get => Options.ShowInTaskbar;
        set
        {
            if (_shown) throw new InvalidOperationException("ShowInTaskbar cannot be changed after the window is shown.");
            Options.ShowInTaskbar = value;
        }
    }

    /// <summary>首次显示或从隐藏恢复时是否主动激活窗口（design/38，D79）。只能在 <see cref="Show()"/> 之前修改。</summary>
    public bool ShowActivated
    {
        get => Options.ShowActivated;
        set
        {
            if (_shown) throw new InvalidOperationException("ShowActivated cannot be changed after the window is shown.");
            Options.ShowActivated = value;
        }
    }

    /// <summary>窗口是否允许被系统或用户点击激活（design/38，D79）。只能在 <see cref="Show()"/> 之前修改。</summary>
    public bool CanActivate
    {
        get => Options.CanActivate;
        set
        {
            if (_shown) throw new InvalidOperationException("CanActivate cannot be changed after the window is shown.");
            Options.CanActivate = value;
        }
    }

    /// <summary>窗口左上角在屏幕逻辑坐标中的位置；未显示时为 <see cref="WindowOptions.Position"/>。</summary>
    public Point Position
    {
        get => _host?.Window.Position ?? Options.Position ?? default;
        set
        {
            Options.Position = value;
            _host?.Window.SetPosition(value);
        }
    }

    /// <summary>窗口状态；设置后转发给平台，平台可能异步回报实际状态。</summary>
    public WindowState WindowState
    {
        get => _host?.Window.WindowState ?? Options.State;
        set
        {
            Options.State = value;
            _host?.Window.SetWindowState(value);
        }
    }

    /// <summary>是否置顶。</summary>
    public bool Topmost
    {
        get => _host?.Window.Topmost ?? Options.Topmost;
        set
        {
            Options.Topmost = value;
            if (_host is not null) _host.Window.Topmost = value;
        }
    }

    /// <summary>
    /// 是否将窗口从操作系统级屏幕录制与截屏中排除（如 Win10 2004+ <c>WDA_EXCLUDEFROMCAPTURE</c>、
    /// macOS <c>NSWindow.sharingType = NSWindowSharingNone</c>）。
    /// 显示前写入 <see cref="WindowOptions.ExcludeFromCapture"/>，显示后动态转发给平台窗口；
    /// 平台支持情况见 <see cref="WindowCapabilities.ExcludeFromCapture"/>。
    /// </summary>
    public bool ExcludeFromCapture
    {
        get => _host?.Window.ExcludeFromCapture ?? Options.ExcludeFromCapture;
        set
        {
            if (_closed) return;
            if (_host is { } host)
            {
                if (host.Window.SetExcludeFromCapture(value))
                    Options.ExcludeFromCapture = value;
                return;
            }
            Options.ExcludeFromCapture = value;
        }
    }

    /// <summary>安全区（刘海、圆角、软键盘占位），逻辑像素。</summary>
    public Thickness SafeAreaInsets => _host?.Window.SafeAreaInsets ?? Thickness.Zero;

    /// <summary>窗口是否处于激活状态。</summary>
    public bool IsActive => _host?.Window.IsActive ?? false;

    /// <summary>请求平台激活窗口。</summary>
    public void Activate() => _host?.Window.Activate();

    /// <summary>将窗口带至前台：若先前被隐藏则重新显示，若已最小化则还原，随后激活。</summary>
    public void BringToFront()
    {
        if (_closed) return;
        if (!_shown)
        {
            Show();
            return;
        }
        if (!IsVisible) _host?.Window.Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>向用户请求注意（任务栏闪烁、Dock 弹跳或紧急提示）；传 <see cref="WindowAttentionKind.None"/> 取消。</summary>
    public void RequestAttention(WindowAttentionKind kind = WindowAttentionKind.Informational) =>
        _host?.Window.RequestAttention(kind);

    /// <summary>窗口所在显示器集合；平台不支持时为 null。</summary>
    public Screens? Screens => _host?.Window.Screens;

    /// <summary>
    /// 窗口中心点所在的显示器；若中心落在显示器空隙则退回面积相交最大的显示器，最后退回主显示器。
    /// 平台不提供显示器集合时返回 null。
    /// </summary>
    public Screen? CurrentScreen
    {
        get
        {
            var screens = Screens;
            if (screens is null) return null;
            var pos = Position;
            var size = ClientSize;
            var center = new Point(pos.X + size.Width / 2f, pos.Y + size.Height / 2f);
            if (screens.FromPoint(center) is { } hit) return hit;

            var winRect = new Rect(pos.X, pos.Y, Math.Max(1f, size.Width), Math.Max(1f, size.Height));
            Screen? best = null;
            float bestArea = 0;
            foreach (var screen in screens.All)
            {
                var inter = winRect.Intersect(screen.Bounds);
                float area = inter.Width * inter.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = screen;
                }
            }
            return best ?? screens.Primary;
        }
    }

    /// <summary>将窗口居中至指定显示器工作区（<paramref name="screen"/> 为 null 时取 <see cref="CurrentScreen"/> ?? 主显示器）。</summary>
    public void CenterOnScreen(Screen? screen = null)
    {
        if (_closed) return;
        var target = screen ?? CurrentScreen ?? Screens?.Primary;
        if (target is null) return;
        var area = target.WorkingArea;
        var size = ClientSize;
        float x = area.X + Math.Max(0f, (area.Width - size.Width) / 2f);
        float y = area.Y + Math.Max(0f, (area.Height - size.Height) / 2f);
        Position = new Point(x, y);
    }

    /// <summary>将窗口居中至所有者窗口之上（无所有者时退回 <see cref="CenterOnScreen"/>），并钳制到屏幕可见工作区内。</summary>
    public void CenterOnOwner()
    {
        if (_closed) return;
        if (_owner is null || _owner.IsClosed)
        {
            CenterOnScreen();
            return;
        }
        var ownerPos = _owner.Position;
        var ownerSize = _owner.ClientSize;
        var size = ClientSize;
        Position = new Point(
            ownerPos.X + (ownerSize.Width - size.Width) / 2f,
            ownerPos.Y + (ownerSize.Height - size.Height) / 2f);
        EnsureOnScreen(_owner.CurrentScreen);
    }

    /// <summary>
    /// 将窗口位置钳制到可见显示器工作区内，避免外接显示器拔出后恢复历史坐标导致窗口完全不可见。
    /// 平台不支持客户端定位或没有显示器信息时安全忽略。
    /// </summary>
    public void EnsureOnScreen(Screen? preferredScreen = null)
    {
        if (_closed) return;
        if (_shown && (Capabilities & WindowCapabilities.ClientPositioning) == 0) return;
        var screen = preferredScreen ?? CurrentScreen ?? Screens?.Primary;
        if (screen is null) return;

        var area = screen.WorkingArea;
        var size = ClientSize;
        var pos = Position;
        float maxX = Math.Max(area.X, area.Right - size.Width);
        float maxY = Math.Max(area.Y, area.Bottom - size.Height);
        float clampedX = Math.Clamp(pos.X, area.X, maxX);
        float clampedY = Math.Clamp(pos.Y, area.Y, maxY);
        var next = new Point(clampedX, clampedY);
        if (next != pos) Position = next;
    }

    /// <summary>
    /// 读取适合持久化保存的窗口布局快照：即使窗口当前处于最大化或最小化状态，
    /// 返回的 <see cref="WindowPlacement.Position"/> 与 <see cref="WindowPlacement.Size"/> 仍是最近一次普通态的还原几何。
    /// </summary>
    public WindowPlacement GetPlacement()
    {
        var state = WindowState;
        if (state == WindowState.Normal || !_hasRestoreBounds)
            return new WindowPlacement(Position, ClientSize, state);
        return new WindowPlacement(_restorePosition, _restoreSize, state);
    }

    /// <summary>应用先前保存的窗口布局快照（可在 <see cref="Show()"/> 之前或之后调用），可选自动钳制到可见显示器工作区。</summary>
    public void ApplyPlacement(WindowPlacement placement, bool ensureOnScreen = true)
    {
        if (_closed) return;
        _restorePosition = placement.Position;
        _restoreSize = placement.Size;
        _hasRestoreBounds = true;

        if (!_shown)
        {
            Options.StartupLocation = WindowStartupLocation.Manual;
            Options.Position = placement.Position;
            Options.Size = placement.Size;
            Options.State = placement.State;
            return;
        }

        if (WindowState != WindowState.Normal)
            WindowState = WindowState.Normal;
        Resize(placement.Size);
        Position = placement.Position;
        if (ensureOnScreen) EnsureOnScreen();
        if (placement.State != WindowState.Normal)
            WindowState = placement.State;
    }

    PlatformServices? _platformServices;

    /// <summary>
    /// 平台服务统一入口（剪贴板、文件选择器、Launcher、通知、消息框、托盘、热键、首选项……），owner 绑定为本窗口。
    /// 窗口显示前也可访问：此时服务来自应用的平台后端，对话框不挂父窗口。属性永不为 null，不支持的服务 <c>IsSupported</c> 为 false。
    /// </summary>
    public PlatformServices Platform => _platformServices ??= new PlatformServices(
        () => _host?.PlatformBackend ?? Application.Current?.Lifetime?.PlatformBackend,
        () => _host?.Window);

    /// <summary>本窗口的平台窗口；尚未显示或已关闭时为 null。</summary>
    internal WindowImpl? Impl => _host?.Window;

    /// <summary>文件与目录选择器；平台不支持时为 null。</summary>
    [Obsolete("Use Platform.Files; it is never null and binds this window as the dialog owner.")]
    public StorageProvider? StorageProvider => Supported(Platform.Files);

    /// <summary>打开 URI / 文件；平台不支持时为 null。</summary>
    [Obsolete("Use Platform.Launcher.")]
    public Launcher? Launcher => Supported(Platform.Launcher);

    /// <summary>系统通知服务；平台不支持时为 null。</summary>
    [Obsolete("Use Platform.Notifications.")]
    public NotificationService? Notifications => Supported(Platform.Notifications);

    /// <summary>原生菜单栏（Win32 / X11 为窗口级，macOS 为应用级）；平台不支持时为 null。</summary>
    [Obsolete("Use Platform.MenuBar.")]
    public NativeMenuBar? MenuBar => Supported(Platform.MenuBar);

    static T? Supported<T>(T service) where T : class => service switch
    {
        StorageProvider { IsSupported: false } or Launcher { IsSupported: false } or NotificationService { IsSupported: false } or NativeMenuBar { IsSupported: false } => null,
        _ => service,
    };

    /// <summary>系统外观与输入设置；平台不提供（或窗口尚未显示）时为 null。</summary>
    public PlatformSettings? PlatformSettings => _host?.PlatformSettings;

    /// <summary>窗口状态变化（包括用户通过系统标题栏改变最大化/最小化）。</summary>
    public event Action<Window>? StateChanged;

    /// <summary>窗口位置变化。</summary>
    public event Action<Window>? PositionChanged;

    /// <summary>窗口获得激活时触发。</summary>
    public event Action<Window>? Activated;

    /// <summary>窗口失去激活时触发。</summary>
    public event Action<Window>? Deactivated;

    /// <summary>窗口激活状态变化（带新激活态布尔值）。</summary>
    public event Action<Window, bool>? IsActiveChanged;

    /// <summary>承载窗口内容的宿主；未显示或已关闭时为 null。</summary>
    public UIHost? Host => _host;

    /// <summary>是否已显示过（关闭后回到 false；<see cref="Hide"/> 后仍保持 true，见 <see cref="IsVisible"/>）。</summary>
    public bool IsShown => _shown;

    /// <summary>窗口当前是否可见（未显示、已 <see cref="Hide"/> 或已关闭时为 false）。</summary>
    public bool IsVisible => _host?.Window.IsVisible ?? false;

    /// <summary>是否已关闭（关闭后不能再显示）。</summary>
    public bool IsClosed => _closed;

    /// <summary>窗口显示之后触发。</summary>
    public event Action<Window>? Opened;

    /// <summary>窗口关闭、宿主销毁之后触发。</summary>
    public event Action<Window>? Closed;

    /// <summary>
    /// 窗口即将关闭（<see cref="Close()"/> 或平台关闭按钮）：任一处理器返回 false 取消。
    /// 强制退出（<see cref="DesktopApplicationLifetime.Shutdown"/>）只通知，不能取消。
    /// 若需区分用户点关闭、所有者关闭与应用退出，请订阅 <see cref="ClosingRequested"/>。
    /// </summary>
    public event Func<bool>? Closing;

    /// <summary>
    /// 窗口即将关闭（带 <see cref="WindowCloseReason"/>，design/35）：
    /// 可区分用户关闭（如最小化到托盘）与应用退出；将 <see cref="WindowClosingEventArgs.Cancel"/> 设为 true 取消关闭。
    /// 强制退出时不触发取消拦截。
    /// </summary>
    public event Action<WindowClosingEventArgs>? ClosingRequested;

    /// <summary>创建平台窗口与宿主、加入样式、挂载内容并显示；若先前通过 <see cref="Hide"/> 隐藏，则重新显示并激活。</summary>
    /// <exception cref="InvalidOperationException">没有正在运行的应用、所有者无效或窗口已关闭。</exception>
    public void Show()
    {
        if (_closed) throw new InvalidOperationException("A closed window cannot be shown again.");
        if (_shown)
        {
            _host?.Window.Show();
            if (Options.ShowActivated && Options.CanActivate)
                _host?.Window.Activate();
            return;
        }

        ShowCore(owner: _owner, isModal: Options.IsModal && (_owner is not null || Options.Owner is not null));
    }

    /// <summary>作为从属窗口显示在 <paramref name="owner"/> 之上（非模态）。</summary>
    public void Show(Window owner)
    {
        if (_closed) throw new InvalidOperationException("A closed window cannot be shown again.");
        if (_shown) throw new InvalidOperationException("An already shown window cannot change its owner.");
        ModalStackCoordinator.ValidateOwnership(this, owner);
        _owner = owner;
        ShowCore(owner: owner, isModal: false);
    }

    /// <summary>
    /// 以模态对话框方式显示在 <paramref name="owner"/> 之上并异步等待关闭（design/35，D74）。
    /// 期间 <paramref name="owner"/> 输入被阻塞，关闭后自动恢复所有者输入与前台激活。
    /// </summary>
    public async Task ShowDialogAsync(Window owner, CancellationToken cancellationToken = default)
    {
        _ = await ShowDialogCoreAsync(owner, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 以模态对话框方式显示在 <paramref name="owner"/> 之上并异步返回强类型结果；
    /// 直接关闭窗口（未传结果）返回 <c>default</c>，结果类型不兼容时抛出 <see cref="InvalidCastException"/>。
    /// </summary>
    public async Task<TResult?> ShowDialogAsync<TResult>(Window owner, CancellationToken cancellationToken = default)
    {
        object? result = await ShowDialogCoreAsync(owner, cancellationToken).ConfigureAwait(false);
        if (result is null) return default;
        if (result is TResult typed) return typed;
        throw new InvalidCastException(
            $"Dialog closed with result of type '{result.GetType().FullName}', which cannot be cast to '{typeof(TResult).FullName}'.");
    }

    Task<object?> ShowDialogCoreAsync(Window owner, CancellationToken cancellationToken)
    {
        if (_closed) throw new InvalidOperationException("A closed window cannot be shown again.");
        if (_shown) throw new InvalidOperationException("ShowDialogAsync cannot be called on a window that is already shown.");
        ModalStackCoordinator.ValidateOwnership(this, owner);
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<object?>(cancellationToken);

        _owner = owner;
        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dialogTcs = tcs;

        try
        {
            ShowCore(owner: owner, isModal: true);
        }
        catch
        {
            _dialogTcs = null;
            throw;
        }

        if (!_closed && cancellationToken.CanBeCanceled)
        {
            _dialogCtRegistration = cancellationToken.Register(static state =>
            {
                var win = (Window)state!;
                var dispatcher = win._host?.Dispatcher;
                if (dispatcher is not null && !dispatcher.CheckAccess())
                    dispatcher.Post(win.Close);
                else
                    win.Close();
            }, this);
        }

        return tcs.Task;
    }

    void ShowCore(Window? owner, bool isModal)
    {
        if (owner is not null)
        {
            ModalStackCoordinator.ValidateOwnership(this, owner);
            Options.Owner = owner.Host!.Window;
        }
        Options.IsModal = isModal;
        _isModal = isModal;

        var application = Application.Current
            ?? throw new InvalidOperationException("Window.Show requires a running Application; start the app through AwAppBuilder.Run<TApp>().");
        var lifetime = application.Lifetime
            ?? throw new InvalidOperationException("The running Application has no lifetime.");
        var provider = lifetime.WindowHostProvider
            ?? throw new InvalidOperationException("The current application does not have a desktop application lifetime.");

        var host = provider.CreateHost(this);
        _host = host;
        host.RootNodeChanged = node => _content = node;
        if (_nonClientHitTest is not null) host.NonClientHitTest = _nonClientHitTest;
        host.CloseRequested = RequestCloseFromPlatform;
        host.ModalInteractionAttempted = () => ModalStackCoordinator.ActivateTopmostModal(this);
        host.Closed += _ => OnHostClosed();
        host.WindowStateChanged += state =>
        {
            Options.State = state;
            if (state == WindowState.Normal) CaptureRestoreBounds();
            StateChanged?.Invoke(this);
        };
        host.WindowPositionChanged += position =>
        {
            Options.Position = position;
            if (WindowState == WindowState.Normal) CaptureRestoreBounds();
            PositionChanged?.Invoke(this);
        };
        host.WindowActivated += activated =>
        {
            Application.Current?.Lifetime?.OnWindowActivationChanged(this, activated);
            if (activated) Activated?.Invoke(this);
            else Deactivated?.Invoke(this);
            IsActiveChanged?.Invoke(this, activated);
        };
        host.TitleBarInsetsChanged += _ => TitleBarInsetsChanged?.Invoke(this);
        if (_frameShadowInsets != Thickness.Zero)
            host.Window.SetFrameShadowInsets(_frameShadowInsets);

        foreach (var sheet in application.Styles)
            if (sheet is not null) host.AddStyleSheet(sheet);
        foreach (var sheet in Styles)
            if (sheet is not null) host.AddStyleSheet(sheet);

        lifetime.OnHostReady(host);
        if (_content is not null && host.Root.RootNode is null) host.Mount(_content);

        if (owner is not null)
        {
            owner._ownedWindows.Add(this);
            if (isModal)
            {
                ModalStackCoordinator.PushModal(owner, this);
                _modalLockHeld = true;
            }
        }

        lifetime.Register(this);
        _shown = true;
        host.Window.Show();
        if (WindowState == WindowState.Normal) CaptureRestoreBounds();
        if (isModal) host.Window.Activate();
        lifetime.NotifyOpened(this);
        Opened?.Invoke(this);
    }

    /// <summary>隐藏窗口但不销毁（常用于关闭/最小化到系统托盘）；后续可再次调用 <see cref="Show()"/> 恢复显示。</summary>
    /// <exception cref="InvalidOperationException">模态窗口不支持隐藏（隐藏但仍阻塞所有者会导致交互死锁）。</exception>
    public void Hide()
    {
        if (_closed || !_shown) return;
        if (_isModal) throw new InvalidOperationException("A modal window cannot be hidden; call Close() instead.");
        _host?.Window.Hide();
    }

    /// <summary>关闭窗口；<see cref="Closing"/> 可以取消。</summary>
    public void Close() => CloseCore(programmatic: true, ignoreCancel: false);

    /// <summary>设置对话框返回结果并请求关闭窗口；若 <see cref="Closing"/> 取消关闭，则忽略本次结果。</summary>
    public void Close(object? dialogResult)
    {
        if (_closed) return;
        _pendingDialogResult = dialogResult;
        _hasPendingDialogResult = true;
        CloseCore(programmatic: true, ignoreCancel: false);
    }

    /// <summary>开始拖动窗口（自绘标题栏的指针按下处理）。平台不支持时返回 false。</summary>
    public bool BeginDragMove()
    {
        var chrome = Chrome();
        if (chrome is null) return false;
        chrome.BeginDragMove();
        return true;
    }

    /// <summary>开始沿指定边缘交互式缩放无边框窗口（应在指针按下处理中调用）。平台不支持时返回 false。</summary>
    public bool BeginDragResize(WindowResizeEdge edge) => _host?.Window.BeginDragResize(edge) ?? false;

    /// <summary>在指定客户区逻辑坐标处弹出系统原生窗口菜单（Win32 系统菜单、Wayland 窗口菜单等）。平台不支持时返回 false。</summary>
    public bool ShowSystemMenu(Point? clientPosition = null) => _host?.Window.ShowSystemMenu(clientPosition) ?? false;

    /// <summary>最小化。平台不支持时返回 false。</summary>
    public bool Minimize()
    {
        var chrome = Chrome();
        if (chrome is null) return false;
        chrome.Minimize();
        return true;
    }

    /// <summary>在最大化与还原之间切换。平台不支持时返回 false。</summary>
    public bool ToggleMaximize()
    {
        var chrome = Chrome();
        if (chrome is null) return false;
        chrome.ToggleMaximize();
        return true;
    }

    /// <summary>是否已最大化。</summary>
    public bool IsMaximized => Chrome()?.IsMaximized ?? false;

    IWindowChrome? Chrome() => _host?.Window.GetFeature<IWindowChrome>();

    void SyncSizeConstraints()
    {
        _host?.Window.SetSizeConstraints(Options.MinWidth, Options.MinHeight, Options.MaxWidth, Options.MaxHeight);
    }

    void CaptureRestoreBounds()
    {
        if (_host is null || _closed) return;
        _restorePosition = _host.Window.Position;
        _restoreSize = _host.Window.ClientSize;
        _hasRestoreBounds = true;
    }

    void ClearPendingDialogResult()
    {
        _hasPendingDialogResult = false;
        _pendingDialogResult = null;
    }

    void CommitPendingDialogResult()
    {
        if (_hasPendingDialogResult)
        {
            DialogResult = _pendingDialogResult;
            ClearPendingDialogResult();
        }
    }

    void ReleaseModalLock(bool reactivateOwner)
    {
        if (!_modalLockHeld) return;
        _modalLockHeld = false;
        if (_owner is not null)
            ModalStackCoordinator.PopModal(_owner, this, reactivateOwner);
    }

    bool CloseOwnedWindows(bool ignoreCancel, WindowCloseReason childReason)
    {
        if (_ownedWindows.Count == 0) return true;
        var snapshot = _ownedWindows.ToArray();
        for (int i = snapshot.Length - 1; i >= 0; i--)
        {
            var child = snapshot[i];
            if (child.IsClosed) continue;
            if (!child.CloseCore(programmatic: true, ignoreCancel, childReason) && !ignoreCancel)
                return false;
        }
        return ignoreCancel || _ownedWindows.Count == 0;
    }

    /// <summary>平台关闭请求：先级联关闭子窗口，再询问 <see cref="ClosingRequested"/> / <see cref="Closing"/>，同意后先释放模态锁再交还平台销毁。</summary>
    bool RequestCloseFromPlatform()
    {
        if (_closed) return true;
        if (!CloseOwnedWindows(ignoreCancel: false, WindowCloseReason.OwnerWindowClosing))
        {
            ClearPendingDialogResult();
            return false;
        }
        if (!InvokeClosing(WindowCloseReason.UserClosing))
        {
            ClearPendingDialogResult();
            return false;
        }
        CommitPendingDialogResult();
        // 在平台 DestroyWindow 之前恢复所有者，避免 Win32 销毁前台模态窗时焦点落到其他应用
        ReleaseModalLock(reactivateOwner: true);
        return true;
    }

    internal bool CloseCore(bool programmatic, bool ignoreCancel, WindowCloseReason reason = WindowCloseReason.Programmatic)
    {
        if (_closed) return true;
        var childReason = reason == WindowCloseReason.ApplicationShutdown
            ? WindowCloseReason.ApplicationShutdown
            : WindowCloseReason.OwnerWindowClosing;
        if (!CloseOwnedWindows(ignoreCancel, childReason))
        {
            ClearPendingDialogResult();
            return false;
        }
        if (!ignoreCancel && !InvokeClosing(reason))
        {
            ClearPendingDialogResult();
            return false;
        }

        CommitPendingDialogResult();

        var host = _host;
        if (host is null)
        {
            // 还没显示过：只标记关闭，Windows 中也没有登记
            OnHostClosed();
            return true;
        }

        // 先释放模态锁再通知平台销毁窗口，保证所有者在销毁前恢复可用并回到前台
        ReleaseModalLock(reactivateOwner: !ignoreCancel);

        host.CloseApproved = true;
        host.Window.Close();
        // 平台同步回调 OnClosed → OnHostClosed；不同步的后端在这里补一次，至少释放渲染目标与输入桥
        if (!_closed)
        {
            host.Dispose();
            OnHostClosed();
        }
        return true;
    }

    bool InvokeClosing(WindowCloseReason reason)
    {
        if (ClosingRequested is { } requested)
        {
            var args = new WindowClosingEventArgs(reason);
            foreach (Action<WindowClosingEventArgs> handler in requested.GetInvocationList())
            {
                handler(args);
                if (args.Cancel) return false;
            }
        }
        var handlers = Closing;
        if (handlers is null) return true;
        foreach (Func<bool> handler in handlers.GetInvocationList())
            if (!handler()) return false;
        return true;
    }

    void OnHostClosed()
    {
        if (_closed) return;
        _closed = true;
        _shown = false;

        // 兜底释放模态锁（例如 OS 未经 OnCloseRequested 直接销毁窗口）
        ReleaseModalLock(reactivateOwner: true);

        _dialogCtRegistration.Dispose();
        _dialogCtRegistration = default;

        if (_owner is not null)
            _owner._ownedWindows.Remove(this);

        var host = _host;
        if (host is not null)
            Options.ExcludeFromCapture = host.Window.ExcludeFromCapture;
        _host = null;
        if (host is not null)
        {
            host.TopLevel = null;
            host.CloseRequested = null;
            host.ModalInteractionAttempted = null;
        }

        Application.Current?.Lifetime?.Unregister(this);
        Closed?.Invoke(this);

        var tcs = _dialogTcs;
        _dialogTcs = null;
        tcs?.TrySetResult(DialogResult);
    }
}

/// <summary>窗口即将关闭的触发原因（design/35）。</summary>
public enum WindowCloseReason
{
    /// <summary>用户经系统关闭按钮、Alt+F4 或任务栏关闭请求关闭窗口。</summary>
    UserClosing,

    /// <summary>应用代码显式调用 <see cref="Window.Close()"/> / <see cref="Window.Close(object?)"/>。</summary>
    Programmatic,

    /// <summary>所有者窗口正在关闭，触发从属子窗口级联关闭。</summary>
    OwnerWindowClosing,

    /// <summary>应用生命周期正在退出（<see cref="DesktopApplicationLifetime.TryShutdown"/> / <see cref="DesktopApplicationLifetime.Shutdown"/>）。</summary>
    ApplicationShutdown,
}

/// <summary><see cref="Window.ClosingRequested"/> 的事件参数。</summary>
public sealed class WindowClosingEventArgs
{
    public WindowClosingEventArgs(WindowCloseReason reason) => Reason = reason;

    /// <summary>关闭原因。</summary>
    public WindowCloseReason Reason { get; }

    /// <summary>是否非用户直接点关闭按钮触发。</summary>
    public bool IsProgrammatic => Reason != WindowCloseReason.UserClosing;

    /// <summary>设为 true 取消关闭（例如最小化到托盘或弹出未保存确认）。</summary>
    public bool Cancel { get; set; }
}

/// <summary>窗口位置、尺寸与状态的可持久化布局快照（design/35）。</summary>
public readonly struct WindowPlacement : IEquatable<WindowPlacement>
{
    public WindowPlacement(Point position, Size size, WindowState state)
    {
        Position = position;
        Size = size;
        State = state;
    }

    /// <summary>普通态左上角位置（屏幕逻辑坐标）。</summary>
    public Point Position { get; }

    /// <summary>普通态客户区尺寸（逻辑像素）。</summary>
    public Size Size { get; }

    /// <summary>窗口状态（普通 / 最小化 / 最大化 / 全屏）。</summary>
    public WindowState State { get; }

    public bool Equals(WindowPlacement other) =>
        Position.Equals(other.Position) && Size.Equals(other.Size) && State == other.State;

    public override bool Equals(object? obj) => obj is WindowPlacement other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Position, Size, State);

    public static bool operator ==(WindowPlacement left, WindowPlacement right) => left.Equals(right);
    public static bool operator !=(WindowPlacement left, WindowPlacement right) => !left.Equals(right);
    public override string ToString() => $"{State} @ {Position} ({Size.Width}x{Size.Height})";
}
