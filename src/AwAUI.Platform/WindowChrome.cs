namespace AwAUI.Platform;

/// <summary>
/// 自绘标题栏需要的系统窗口动作（design/04「窗口装饰」）。经 <see cref="WindowImpl.GetFeature{T}()"/> 查询：
/// 桌面后端实现它，移动端与 Web 返回 null。设置了 <see cref="WindowDecorations.None"/> 的应用用这些方法
/// 实现拖动、最小化与最大化；系统边框仍存在时它们也照常可用。
/// <para>
/// 由框架的输入派发同步调用：<see cref="BeginDragMove"/> 只在指针按下的事件处理中有效（平台据此取得
/// 当前的鼠标事件或捕获），拖动期间平台拥有指针，返回后框架收到一次取消事件以清除按下状态。
/// </para>
/// </summary>
public interface IWindowChrome
{
    /// <summary>开始拖动窗口（标题栏按下）。必须在指针按下的事件处理中调用。</summary>
    void BeginDragMove();

    /// <summary>最小化。</summary>
    void Minimize();

    /// <summary>在最大化与还原之间切换。</summary>
    void ToggleMaximize();

    /// <summary>是否已最大化（平台报告；X11 没有可靠同步时按最近一次切换报告）。</summary>
    bool IsMaximized { get; }
}

/// <summary>
/// 窗口非客户区命中测试语义（design/58，D90）。
/// 用于扩展客户区（<see cref="WindowDecorations.ExtendClientArea"/>）或自绘无边框窗口的原生拖动、边缘缩放、
/// 右键系统菜单与 Windows 11 悬停最大化按钮触发原生 Snap Layouts 贴靠浮层。
/// </summary>
public enum WindowHitTestKind
{
    /// <summary>交由平台默认规则处理（例如外缘自动识别为缩放边框，其余回落为普通客户区）。</summary>
    Default = 0,

    /// <summary>普通客户区：所有指针输入照常派发给 UI 元素树（可阻断父级标题栏拖动区）。</summary>
    Client = 1,

    /// <summary>标题栏可拖动区（Win32 <c>HTCAPTION</c>）：支持原生拖动、双击最大化、拖拽吸附与右键系统菜单。</summary>
    Caption = 2,

    /// <summary>最小化按钮热区（Win32 <c>HTMINBUTTON</c>）。</summary>
    MinimizeButton = 3,

    /// <summary>最大化 / 还原按钮热区（Win32 <c>HTMAXBUTTON</c>）：Windows 11 悬停时自动弹出原生 Snap Layouts 浮层。</summary>
    MaximizeButton = 4,

    /// <summary>关闭按钮热区（Win32 <c>HTCLOSE</c>）。</summary>
    CloseButton = 5,

    /// <summary>窗口系统菜单 / 图标热区（Win32 <c>HTSYSMENU</c>）。</summary>
    SystemMenu = 6,

    /// <summary>左边缘缩放（Win32 <c>HTLEFT</c>）。</summary>
    ResizeWest = 10,

    /// <summary>右边缘缩放（Win32 <c>HTRIGHT</c>）。</summary>
    ResizeEast = 11,

    /// <summary>上边缘缩放（Win32 <c>HTTOP</c>）。</summary>
    ResizeNorth = 12,

    /// <summary>左上角缩放（Win32 <c>HTTOPLEFT</c>）。</summary>
    ResizeNorthWest = 13,

    /// <summary>右上角缩放（Win32 <c>HTTOPRIGHT</c>）。</summary>
    ResizeNorthEast = 14,

    /// <summary>下边缘缩放（Win32 <c>HTBOTTOM</c>）。</summary>
    ResizeSouth = 15,

    /// <summary>左下角缩放（Win32 <c>HTBOTTOMLEFT</c>）。</summary>
    ResizeSouthWest = 16,

    /// <summary>右下角缩放（Win32 <c>HTBOTTOMRIGHT</c>）。</summary>
    ResizeSouthEast = 17,
}
