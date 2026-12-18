namespace AwAUI.Platform;

/// <summary>
/// 顶层窗口外框圆角策略（design/58，D94）。
/// 在 Windows 11（Build 22000+）上映射到 <c>DWMWA_WINDOW_CORNER_PREFERENCE</c>；
/// 不支持的平台或旧版本系统静默忽略，应用可通过 <see cref="WindowCapabilities.WindowCornerPreference"/> 探测能力。
/// </summary>
public enum WindowCornerPreference
{
    /// <summary>交由操作系统按窗口类型与状态决定（Windows 11 标准/扩展窗口默认圆角；无边框窗口普通态圆角、最大化/全屏直角）。</summary>
    Default = 0,

    /// <summary>禁用圆角，强制直角边框（Win11 <c>DWMWCP_DONOTROUND</c>）。</summary>
    None = 1,

    /// <summary>标准圆角（Win11 <c>DWMWCP_ROUND</c>；最大化或全屏时仍自动贴合屏幕呈直角）。</summary>
    Round = 2,

    /// <summary>小半径圆角（Win11 <c>DWMWCP_ROUNDSMALL</c>，适合工具窗、悬浮面板与紧凑对话框）。</summary>
    RoundSmall = 3,
}

/// <summary>
/// 窗口级原生外框与系统材质的浅色 / 深色主题覆写（design/58，D94）。
/// 在 Windows 上同步到 <c>DWMWA_USE_IMMERSIVE_DARK_MODE</c>（同时影响系统标题栏、默认边框与 Mica / Acrylic 底色）；
/// 在 macOS 上同步到 <c>NSWindow.appearance</c>（影响标题栏、红绿灯外框与 Vibrancy 材质）。
/// </summary>
public enum WindowTheme
{
    /// <summary>跟随操作系统当前的浅色 / 深色外观偏好（默认）。</summary>
    System = 0,

    /// <summary>强制窗口原生外框与系统背景材质使用浅色外观。</summary>
    Light = 1,

    /// <summary>强制窗口原生外框与系统背景材质使用深色外观。</summary>
    Dark = 2,
}
