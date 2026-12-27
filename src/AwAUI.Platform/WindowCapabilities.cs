using System;

namespace AwAUI.Platform;

/// <summary>
/// 平台窗口支持的桌面管理能力位（design/35，D73）。
/// 应用层据此显式探测 Wayland / 移动端 / Web 等平台差异，而不依赖调用被静默忽略。
/// </summary>
[Flags]
public enum WindowCapabilities
{
    None = 0,

    /// <summary>支持在同一应用内创建并显示多个独立顶层窗口。</summary>
    MultipleWindows = 1 << 0,

    /// <summary>支持程序读写屏幕坐标系中的窗口位置（SetPosition / Position）。Wayland 上通常为 false。</summary>
    ClientPositioning = 1 << 1,

    /// <summary>支持程序调整窗口客户区尺寸（SetClientSize / Resize）与最小/最大尺寸约束。</summary>
    ClientResizing = 1 << 2,

    /// <summary>支持最小化 / 最大化 / 全屏等窗口状态切换。</summary>
    WindowStates = 1 << 3,

    /// <summary>支持窗口置顶（Topmost）。Wayland 上通常为 false。</summary>
    Topmost = 1 << 4,

    /// <summary>支持无系统边框（<see cref="WindowDecorations.None"/>）及自绘标题栏拖动（<see cref="IWindowChrome"/>）。</summary>
    CustomChrome = 1 << 5,

    /// <summary>支持从客户端发起窗口边缘交互式缩放（<see cref="WindowImpl.BeginDragResize"/>）。</summary>
    InteractiveResize = 1 << 6,

    /// <summary>支持父子窗口从属关系（<see cref="WindowOptions.Owner"/>：置于所有者之上、随其最小化/关闭）。</summary>
    WindowOwnership = 1 << 7,

    /// <summary>支持系统级模态窗口输入阻塞（<see cref="WindowOptions.IsModal"/> / <see cref="WindowImpl.SetModalBlocked"/>）。</summary>
    SystemModal = 1 << 8,

    /// <summary>支持逐像素透明背景（<see cref="WindowOptions.TransparentBackground"/>）。</summary>
    TransparentBackground = 1 << 9,

    /// <summary>支持隐藏窗口而不销毁（<see cref="WindowImpl.Hide"/> / <see cref="WindowImpl.Show"/> 复用）。</summary>
    HideWithoutDestroy = 1 << 10,

    /// <summary>支持向用户请求注意（任务栏闪烁、Dock 弹跳或紧急提示，<see cref="WindowImpl.RequestAttention"/>）。</summary>
    UserAttention = 1 << 11,

    /// <summary>支持不抢占前台激活/焦点的交互窗口（<see cref="WindowOptions.CanActivate"/> = false / <see cref="WindowOptions.ShowActivated"/> = false，如屏幕键盘与悬浮工具窗）。</summary>
    NoActivate = 1 << 12,

    /// <summary>支持操作系统级窗口背景材质（<see cref="WindowOptions.Backdrop"/> / <see cref="WindowImpl.SetBackdrop"/>，如 Win11 Mica / Acrylic、macOS Vibrancy）。</summary>
    SystemBackdrop = 1 << 13,

    /// <summary>支持原生非客户区与标题栏按钮命中测试（<see cref="WindowImpl.NonClientHitTest"/>，如 Win32 <c>WM_NCHITTEST</c> 与 Win11 Snap Layouts）。</summary>
    NativeCaptionHitTest = 1 << 14,

    /// <summary>支持将客户区扩展到标题栏区域同时保留系统窗口帧与原生行为（<see cref="WindowDecorations.ExtendClientArea"/>）。</summary>
    ExtendedClientArea = 1 << 15,

    /// <summary>支持按窗口自定义外框圆角策略（<see cref="WindowOptions.CornerPreference"/> / <see cref="WindowImpl.SetCornerPreference"/>，如 Win11 <c>DWMWA_WINDOW_CORNER_PREFERENCE</c>）。</summary>
    WindowCornerPreference = 1 << 16,

    /// <summary>支持按窗口自定义原生外框边框色、系统标题栏背景色与标题文字色（<see cref="WindowImpl.SetBorderColor"/> / <see cref="WindowImpl.SetTitleBarColor"/> / <see cref="WindowImpl.SetTitleBarTextColor"/>，如 Win11 DWM 帧属性）。</summary>
    WindowFrameCustomization = 1 << 17,

    /// <summary>支持按窗口独立覆写原生外框与系统材质的浅色 / 深色外观（<see cref="WindowOptions.Theme"/> / <see cref="WindowImpl.SetTheme"/>，如 Win10/11 <c>DWMWA_USE_IMMERSIVE_DARK_MODE</c> 与 macOS <c>NSWindow.appearance</c>）。</summary>
    WindowThemeOverride = 1 << 18,

    /// <summary>系统级整窗穿透和局部命中区域。</summary>
    InputRegion = 1 << 19,

    /// <summary>窗口由桌面合成器的独立层承载。</summary>
    DesktopLayer = 1 << 20,

    /// <summary>支持将窗口从系统屏幕录制与截屏中排除（<see cref="WindowOptions.ExcludeFromCapture"/> / <see cref="WindowImpl.SetExcludeFromCapture"/>，如 Win10 2004+ <c>WDA_EXCLUDEFROMCAPTURE</c> 与 macOS <c>NSWindow.sharingType</c>）。</summary>
    ExcludeFromCapture = 1 << 21,

    /// <summary>常规桌面窗口的常见能力集合（不含透明背景、不抢焦点、系统材质等按平台/合成器决定的项）。</summary>
    StandardDesktop = MultipleWindows | ClientPositioning | ClientResizing | WindowStates
        | Topmost | CustomChrome | InteractiveResize | WindowOwnership | SystemModal | HideWithoutDestroy | UserAttention,
}

/// <summary>窗口向用户请求注意的强度级别（design/35）。</summary>
public enum WindowAttentionKind
{
    /// <summary>取消先前的注意请求。</summary>
    None = 0,

    /// <summary>信息级提醒（例如 macOS Dock 弹跳一次、Windows 任务栏闪烁直至聚焦）。</summary>
    Informational = 1,

    /// <summary>紧急级提醒（持续闪烁或反复弹跳直到窗口获得激活）。</summary>
    Critical = 2,
}

/// <summary>自绘无边框窗口的交互式缩放边缘方向（design/35，D77）。</summary>
public enum WindowResizeEdge
{
    North = 1,
    South = 2,
    West = 4,
    East = 8,
    NorthWest = North | West,
    NorthEast = North | East,
    SouthWest = South | West,
    SouthEast = South | East,
}
