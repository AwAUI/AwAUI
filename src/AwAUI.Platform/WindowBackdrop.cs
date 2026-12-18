namespace AwAUI.Platform;

/// <summary>
/// 操作系统级窗口背景材质（design/58，D89）。
/// 启用非 <see cref="None"/> 材质时，窗口表面透出底层系统合成材质（如 Windows 11 Mica / Acrylic、macOS Vibrancy、HarmonyOS Glass）；
/// 不支持的平台或渲染回退路径静默降级为不透明背景，应用可通过 <see cref="WindowCapabilities.SystemBackdrop"/> 探测真实能力。
/// </summary>
public enum WindowBackdrop
{
    /// <summary>默认不透明系统窗口背景（无系统模糊材质）。</summary>
    None = 0,

    /// <summary>由平台按当前操作系统偏好选择默认主窗口材质（Win11 Mica / macOS WindowBackground / HarmonyOS RegularGlass）。</summary>
    Auto = 1,

    /// <summary>Windows 11 主窗口 Mica（<c>DWMSBT_MAINWINDOW</c>）；macOS 映射为 WindowBackground Vibrancy；HarmonyOS 映射为 RegularGlass。</summary>
    Mica = 2,

    /// <summary>Windows 11 选项卡式 Mica Alt（<c>DWMSBT_TABBEDWINDOW</c>）；macOS 映射为 UnderWindowBackground Vibrancy；HarmonyOS 映射为 ThickGlass。</summary>
    MicaAlt = 3,

    /// <summary>Windows 11 桌面亚克力（<c>DWMSBT_TRANSIENTWINDOW</c>）；macOS 映射为 HudWindow Vibrancy；HarmonyOS 映射为 ThinGlass。</summary>
    Acrylic = 4,

    /// <summary>通用半透明毛玻璃材质（Win11 Acrylic / macOS Sidebar Vibrancy / HarmonyOS WindowEffect / Linux 合成器模糊）。</summary>
    Vibrancy = 5,

    /// <summary>现代液态玻璃材质（macOS 26 Tahoe <c>NSGlassEffectView</c> / iOS 26 <c>UIGlassEffect</c> / HarmonyOS RegularGlass；旧版 macOS 自动回退 <c>NSVisualEffectView</c>，Win11 映射为 Acrylic，Linux 映射为合成器背景模糊）。</summary>
    Glass = 6,
}
