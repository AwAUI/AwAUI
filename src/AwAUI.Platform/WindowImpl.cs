using System;
using AwAUI.Graphics;

namespace AwAUI.Platform;

/// <summary>
/// 平台窗口：桌面上是窗口，移动端是 Activity/UIView，Web 上是 canvas。
/// 只有所有平台都有的能力进入这里；平台特有能力经 <see cref="GetFeature{T}"/> 查询。
/// </summary>
public abstract class WindowImpl : IDisposable
{
    /// <summary>平台 → 框架的回调入口。</summary>
    public IWindowEvents? Events { get; set; }

    public abstract NativeSurface Surface { get; }

    /// <summary>客户区尺寸（逻辑像素）。</summary>
    public abstract Size ClientSize { get; }

    /// <summary>逻辑像素到设备像素的缩放。</summary>
    public abstract double RenderScale { get; }

    /// <summary>窗口当前是否可见（尚未 Show、已 Hide 或已 Close 时为 false）。</summary>
    public virtual bool IsVisible => false;

    public abstract void Show();

    /// <summary>隐藏窗口但不销毁（用于最小化/关闭到托盘）；后续可再次调用 <see cref="Show"/> 恢复。</summary>
    public virtual void Hide() { }

    public abstract void Close();
    public abstract void SetTitle(string title);

    /// <summary>设置窗口 / 任务栏图标；传 <c>null</c> 恢复平台默认图标。不支持的平台忽略。</summary>
    public virtual void SetIcon(Bitmap? icon) { }

    public virtual void SetCursor(CursorShape cursor) { }

    /// <summary>请求在下一次垂直同步时收到 <see cref="IWindowEvents.OnFrame"/>。</summary>
    public abstract void RequestFrame();

    /// <summary>
    /// 输入法桥（design/04「IME」）：焦点进入可编辑元素时框架把文本输入客户端交给它。不支持文本输入的平台返回 null，
    /// 此时文本只经 <see cref="IWindowEvents.OnTextInput"/> 送达。
    /// </summary>
    public virtual TextInputMethod? TextInput => null;

    /// <summary>窗口所属平台的剪贴板（与 <see cref="PlatformBackend.Clipboard"/> 相同；只持有窗口的宿主经它访问）。不支持时为 null。</summary>
    public virtual Clipboard? Clipboard => null;

    /// <summary>窗口所在显示器集合；不支持时为 null。</summary>
    public virtual Screens? Screens => null;

    /// <summary>文件与目录选择器；不支持时为 null。</summary>
    public virtual StorageProvider? StorageProvider => null;

    /// <summary>打开 URI / 文件；不支持时为 null。</summary>
    public virtual Launcher? Launcher => null;

    /// <summary>系统通知服务；不支持时为 null。</summary>
    public virtual NotificationService? Notifications => null;

    /// <summary>
    /// 平台无障碍桥（design/10）：框架把语义树快照交给它，由它向系统暴露辅助技术可用的树。
    /// 平台不支持无障碍时为 null；<see cref="UI.UIHost"/> 在创建时连接、销毁时断开。
    /// </summary>
    public virtual AccessibilityBridge? Accessibility => null;

    /// <summary>窗口左上角在屏幕逻辑坐标中的位置；平台不报告时返回默认值。</summary>
    public virtual Point Position => default;

    /// <summary>移动窗口（屏幕逻辑像素）。平台不支持时忽略。</summary>
    public virtual void SetPosition(Point position) { }

    /// <summary>
    /// 请求把客户区调整为指定逻辑尺寸。桌面后端按平台能力同步或异步应用，并仍可受窗口管理器、
    /// DPI 取整与最小 / 最大尺寸约束影响；实际结果经 <see cref="IWindowEvents.OnResized"/> 回报。
    /// 移动端与 Web 没有可程序调整尺寸的顶层窗口，默认忽略。
    /// </summary>
    public virtual void SetClientSize(Size size) { }

    /// <summary>
    /// 请求同时把客户区逻辑尺寸与渲染缩放倍数调整为指定值（供 Headless 宿主与调试模拟不同 DPI 使用）。
    /// 不支持运行时修改平台渲染缩放的窗口返回 false。
    /// </summary>
    public virtual bool SetClientSizeAndScale(Size size, double scale) => false;

    /// <summary>当前窗口状态；平台不报告时为 <see cref="AwAUI.Platform.WindowState.Normal"/>。</summary>
    public virtual WindowState WindowState => AwAUI.Platform.WindowState.Normal;

    /// <summary>切换窗口状态（普通/最小化/最大化/全屏）。平台不支持时忽略。</summary>
    public virtual void SetWindowState(WindowState state) { }

    /// <summary>是否置顶。设置在不支持的平台上被忽略。</summary>
    public virtual bool Topmost
    {
        get => false;
        set { }
    }

    /// <summary>
    /// 当前窗口是否已从操作系统级屏幕录制与截屏中排除；不支持的平台始终返回 <c>false</c>。
    /// </summary>
    public virtual bool ExcludeFromCapture => false;

    /// <summary>
    /// 运行时切换是否将窗口从操作系统级屏幕录制与截屏中排除（Win10 2004+ <c>WDA_EXCLUDEFROMCAPTURE</c> / <c>WDA_NONE</c>、
    /// macOS <c>NSWindow.sharingType</c>）。平台或系统版本不支持时返回 <c>false</c>。
    /// </summary>
    public virtual bool SetExcludeFromCapture(bool exclude) => false;

    /// <summary>窗口是否处于激活状态。</summary>
    public virtual bool IsActive => true;

    /// <summary>请求平台激活窗口（置于前台并获得焦点）。</summary>
    public virtual void Activate() { }

    /// <summary>安全区（刘海、圆角、软键盘占位），逻辑像素；桌面通常为 <see cref="Thickness.Zero"/>。</summary>
    public virtual Thickness SafeAreaInsets => Thickness.Zero;

    /// <summary>
    /// 当前窗口启用的系统级背景材质（design/58，D89）；不支持的平台始终返回 <see cref="WindowBackdrop.None"/>。
    /// </summary>
    public virtual WindowBackdrop Backdrop => WindowBackdrop.None;

    /// <summary>
    /// 运行时切换操作系统级背景材质（Mica / Acrylic / Vibrancy）。平台不支持时返回 false。
    /// </summary>
    public virtual bool SetBackdrop(WindowBackdrop backdrop) => false;

    /// <summary>
    /// 设置系统指针和触摸输入区域。null 恢复默认区域，<see cref="WindowInputRegion.Empty"/> 允许整窗穿透。
    /// 不支持 <see cref="WindowCapabilities.InputRegion"/> 的窗口返回 false。
    /// </summary>
    public virtual bool SetInputRegion(WindowInputRegion? region) => false;

    /// <summary>更新背景材质圆角半径（逻辑像素）。不支持独立材质区域的平台返回 false。</summary>
    public virtual bool SetBackdropCornerRadius(double radius) => false;

    /// <summary>
    /// 当前窗口的外框圆角策略（design/58，D94）；不支持的平台始终返回 <see cref="WindowCornerPreference.Default"/>。
    /// </summary>
    public virtual WindowCornerPreference CornerPreference => WindowCornerPreference.Default;

    /// <summary>
    /// 运行时切换窗口外框圆角策略（Win11 <c>DWMWA_WINDOW_CORNER_PREFERENCE</c>）。平台不支持时返回 false。
    /// </summary>
    public virtual bool SetCornerPreference(WindowCornerPreference preference) => false;

    /// <summary>
    /// 当前窗口的原生外框与系统材质明暗覆写（design/58，D94）；不支持的平台始终返回 <see cref="WindowTheme.System"/>。
    /// </summary>
    public virtual WindowTheme Theme => WindowTheme.System;

    /// <summary>
    /// 运行时切换窗口级原生外框与系统材质明暗外观（Win10/11 <c>DWMWA_USE_IMMERSIVE_DARK_MODE</c>、macOS <c>NSWindow.appearance</c>）。平台不支持时返回 false。
    /// </summary>
    public virtual bool SetTheme(WindowTheme theme) => false;

    /// <summary>
    /// 当前窗口的原生边框颜色覆盖（design/58，D94）；<c>null</c> 表示系统默认，<see cref="Color.Transparent"/> 表示隐藏边框。
    /// </summary>
    public virtual Color? BorderColor => null;

    /// <summary>
    /// 运行时设置窗口原生边框颜色（Win11 <c>DWMWA_BORDER_COLOR</c>）。传 <c>null</c> 恢复系统默认，传 <see cref="Color.Transparent"/> 隐藏边框；平台不支持时返回 false。
    /// </summary>
    public virtual bool SetBorderColor(Color? color) => false;

    /// <summary>
    /// 当前窗口原生系统标题栏的背景颜色覆盖（design/58，D94）；<c>null</c> 表示系统默认。
    /// </summary>
    public virtual Color? TitleBarColor => null;

    /// <summary>
    /// 运行时设置原生系统标题栏背景颜色（Win11 <c>DWMWA_CAPTION_COLOR</c>）。传 <c>null</c> 恢复系统默认；平台不支持时返回 false。
    /// </summary>
    public virtual bool SetTitleBarColor(Color? color) => false;

    /// <summary>
    /// 当前窗口原生系统标题栏的文字颜色覆盖（design/58，D94）；<c>null</c> 表示系统默认。
    /// </summary>
    public virtual Color? TitleBarTextColor => null;

    /// <summary>
    /// 运行时设置原生系统标题栏文字颜色（Win11 <c>DWMWA_TEXT_COLOR</c>）。传 <c>null</c> 恢复系统默认；平台不支持时返回 false。
    /// </summary>
    public virtual bool SetTitleBarTextColor(Color? color) => false;

    /// <summary>
    /// 扩展客户区模式（<see cref="WindowDecorations.ExtendClientArea"/>）下原生标题栏与系统按钮占用的安全内边距（逻辑像素）。
    /// 例如 macOS 上 <see cref="Thickness.Left"/> 对应交通灯（红绿灯）区域宽度、<see cref="Thickness.Top"/> 对应标题栏高度；
    /// HarmonyOS PC / 平板上 <see cref="Thickness.Right"/> 对应右上角原生三键宽度；PWA 上对应 <c>window-controls-overlay</c> 避让区。
    /// </summary>
    public virtual Thickness TitleBarInsets => Thickness.Zero;

    /// <summary>
    /// 当前窗口是否实际处于客户端自绘装饰（CSD）状态（design/58，D95）。
    /// 当请求 <see cref="WindowDecorations.None"/> / <see cref="WindowDecorations.ExtendClientArea"/>，
    /// 或在 Wayland GNOME（Mutter 不提供服务端装饰）下请求 <see cref="WindowDecorations.System"/> 却被回退为 CSD 时返回 <c>true</c>，
    /// 应用可据此自动展示回退标题栏。
    /// </summary>
    public virtual bool UsesClientSideDecorations => false;

    /// <summary>
    /// 客户端自绘装饰（CSD）窗口外围自绘阴影占用的逻辑内边距（design/58，D95）。
    /// Wayland 映射到 <c>xdg_surface.set_window_geometry</c>，X11 映射到 <c>_GTK_FRAME_EXTENTS</c>，使贴边吸附与最大化忽略外阴影环。
    /// </summary>
    public virtual Thickness FrameShadowInsets => Thickness.Zero;

    /// <summary>
    /// 设置客户端自绘阴影的外围逻辑内边距（Wayland <c>xdg_surface.set_window_geometry</c> / X11 <c>_GTK_FRAME_EXTENTS</c>）。
    /// 平台不支持时返回 false。
    /// </summary>
    public virtual bool SetFrameShadowInsets(Thickness insets) => false;

    /// <summary>
    /// 在指定客户区逻辑坐标处弹出操作系统原生窗口菜单（Win32 系统菜单、Wayland <c>xdg_toplevel.show_window_menu</c> 等，design/58）。
    /// <paramref name="clientPosition"/> 为 null 时使用当前指针或窗口默认位置；平台不支持时返回 false。
    /// </summary>
    public virtual bool ShowSystemMenu(Point? clientPosition = null) => false;

    /// <summary>
    /// 非客户区命中测试回调（design/58，D90）：输入客户区逻辑坐标，返回该点应由系统解释的窗口区域
    /// （如 <see cref="WindowHitTestKind.Caption"/>、<see cref="WindowHitTestKind.MaximizeButton"/>）。
    /// 为 null 或返回 <see cref="WindowHitTestKind.Default"/> 时按平台默认规则处理。
    /// </summary>
    public Func<Point, WindowHitTestKind>? NonClientHitTest { get; set; }

    /// <summary>请求平台重绘指定区域（屏幕逻辑坐标；空矩形表示整窗）。默认忽略，由平台按自身帧机制处理。</summary>
    public virtual void Invalidate(in Rect rect) { }

    /// <summary>
    /// 平台偏好的滚动条样式（macOS 跟随「显示滚动条」系统设置，Windows / Linux 为经典式）。框架在触摸输入时总是用覆盖式指示条。
    /// </summary>
    public virtual ScrollbarStyle PreferredScrollbarStyle => ScrollbarStyle.Overlay;

    /// <summary>
    /// 平台是否启用触控板越界反馈（macOS、Windows、Linux 默认开启）。
    /// 只对有手势相位或已确认来自触控板的精确滚动生效，不影响普通鼠标滚轮。
    /// </summary>
    public virtual bool SupportsTrackpadBounce => false;

    /// <summary>默认的触屏和触控板边缘效果。支持回弹的桌面后端默认使用平移。</summary>
    public virtual ScrollEdgeEffect PreferredScrollEdgeEffect =>
        SupportsTrackpadBounce ? ScrollEdgeEffect.Overpan : ScrollEdgeEffect.None;

    /// <summary>平台能确认触控板滚动中的手指仍未抬起。未知或已进入系统惯性时为 false。</summary>
    public virtual bool HasTrackpadScrollContact => false;

    /// <summary>
    /// 精确触控板事件是否需要在离散样本之间做帧间插值。DirectManipulation 等低频输入源由平台实现开启；
    /// macOS 原生高频相位事件保持直接跟随即可。
    /// </summary>
    public virtual bool InterpolatePreciseWheel => false;

    /// <summary>当前窗口实例实际支持的平台能力位（design/35，D73）。默认返回 <see cref="WindowCapabilities.None"/>。</summary>
    public virtual WindowCapabilities Capabilities => WindowCapabilities.None;

    /// <summary>运行时更新窗口尺寸约束（逻辑像素；null 表示解除该轴约束）。平台不支持时忽略。</summary>
    public virtual void SetSizeConstraints(double? minWidth, double? minHeight, double? maxWidth, double? maxHeight) { }

    /// <summary>运行时切换用户是否可交互调整窗口尺寸。平台不支持时忽略。</summary>
    public virtual void SetResizable(bool resizable) { }

    /// <summary>
    /// 在指针按下事件中开始沿指定边缘交互式缩放无边框窗口（Win32 WM_NCLBUTTONDOWN/HT*、
    /// X11 _NET_WM_MOVERESIZE、Wayland xdg_toplevel.resize）。平台不支持时返回 false。
    /// </summary>
    public virtual bool BeginDragResize(WindowResizeEdge edge) => false;

    /// <summary>
    /// 平台级模态输入阻塞开关（design/35，D74）：由托管层嵌套模态协调器按引用计数驱动
    /// （计数 0→1 传 true，1→0 传 false）。不支持系统级禁用的平台可忽略（托管层 UIHost 仍会兜底拦截输入）。
    /// </summary>
    public virtual void SetModalBlocked(bool blocked) { }

    /// <summary>向用户请求注意（任务栏闪烁 / Dock 弹跳 / _NET_WM_STATE_DEMANDS_ATTENTION）；传 <see cref="WindowAttentionKind.None"/> 取消。</summary>
    public virtual void RequestAttention(WindowAttentionKind kind) { }

    /// <summary>
    /// 尝试获取底层平台原生窗口句柄（Win32 <c>HWND</c>、X11 <c>XID</c>/<c>Display*</c>、macOS <c>NSWindow</c>、Wayland <c>wl_surface</c> 等）。
    /// 无原生窗口句柄或窗口已关闭时返回 <c>null</c>。
    /// </summary>
    public virtual PlatformHandle? TryGetPlatformHandle() => null;

    public virtual T? GetFeature<T>() where T : class => this as T;

    public virtual void Dispose() => Close();
}

/// <summary>由框架实现、平台调用。所有回调都在主线程上发生。</summary>
public interface IWindowEvents
{
    /// <summary>
    /// 首帧是否已有可供提前呈现的应用内容。默认不提前呈现，不影响平台的常规出帧与提交。
    /// 即使返回 true，平台仍须等待该帧成功提交后才可提前显示。
    /// </summary>
    bool CanPresentInitialFrameEarly => false;

    void OnFrame(TimeSpan timestamp);
    void OnResized(Size clientSize, double scale);
    void OnPointer(in RawPointerEvent e);
    void OnKey(in RawKeyEvent e);

    /// <summary>
    /// 派发按键并回报是否已被框架消费（调用了 <c>PreventDefault</c>、被模态或 DevTools 截获等）。
    /// 返回 <c>true</c> 时平台不再把本次按键产生的字符作为文本提交（例如 macOS 上终端消费了 Option+A 后不再注入 "å"）。
    /// 默认转发给 <see cref="OnKey(in RawKeyEvent)"/> 并返回 <c>false</c>，保持既有实现兼容。
    /// </summary>
    bool OnKeyHandled(in RawKeyEvent e)
    {
        OnKey(e);
        return false;
    }

    void OnTextInput(string text);
    void OnFocusChanged(bool focused);

    /// <summary>返回 false 取消关闭。</summary>
    bool OnCloseRequested();
    void OnClosed();
}

/// <summary>需要等待平台许可才能提交首帧的窗口。首次成功提交之前，宿主必须整帧重画。</summary>
public interface IWindowPresentationGate
{
    bool CanPresent { get; }
    bool NeedsInitialPresent { get; }
    void OnInitialPresent();

    /// <summary>宿主即将提交一帧。允许平台把下一次帧回调请求和本帧缓冲区一并提交。</summary>
    void PreparePresent() { }

    /// <summary>仅成功提交时调用。默认沿用原有的首次呈现通知。</summary>
    void OnPresented()
    {
        if (NeedsInitialPresent) OnInitialPresent();
    }
}

/// <summary>平台光标形状。HarmonyOS 宿主按序号映射（EntryAbility.ets），新增值只能追加在末尾。</summary>
public enum CursorShape { Arrow, IBeam, Hand, Crosshair, ResizeHorizontal, ResizeVertical, Wait, NotAllowed, None, ResizeNwse, ResizeNesw, Move }
