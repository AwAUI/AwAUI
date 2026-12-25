using AwAUI.Platform;

namespace AwAUI.Headless;

/// <summary>
/// 无头窗口的扩展配置：在 <see cref="WindowOptions"/> 之外控制滚动条样式、缩放与输入行为模拟，
/// 便于无头测试复现不同桌面平台（例如 Windows Classic 滚动条槽）的布局与交互。
/// </summary>
public sealed class HeadlessWindowOptions
{
    /// <summary>底层窗口选项（尺寸、标题、装饰等）。</summary>
    public WindowOptions Window { get; set; } = new();

    /// <summary>窗口报告的滚动条样式偏好；为 null 时继承 <see cref="HeadlessPlatform.DefaultScrollbarStyle"/>。</summary>
    public ScrollbarStyle? ScrollbarStyle { get; set; }

    /// <summary>渲染缩放因子；为 null 时继承 <see cref="HeadlessPlatform.DefaultScale"/>。</summary>
    public double? Scale { get; set; }

    /// <summary>是否模拟触控板越界橡皮筋回弹；为 null 时继承 <see cref="HeadlessPlatform.DefaultTrackpadBounce"/>。</summary>
    public bool? TrackpadBounce { get; set; }

    /// <summary>是否模拟精确滚轮帧间插值（如 Win32 DirectManipulation）；为 null 时继承 <see cref="HeadlessPlatform.DefaultInterpolatePreciseWheel"/>。</summary>
    public bool? InterpolatePreciseWheel { get; set; }

    /// <summary>键盘布局；为 null 时继承 <see cref="HeadlessPlatform.DefaultKeyboardLayout"/>。</summary>
    public HeadlessKeyboardLayout? KeyboardLayout { get; set; }

    /// <summary>复制当前选项快照。</summary>
    public HeadlessWindowOptions Clone() => new()
    {
        Window = (Window ?? new WindowOptions()).Clone(),
        ScrollbarStyle = ScrollbarStyle,
        Scale = Scale,
        TrackpadBounce = TrackpadBounce,
        InterpolatePreciseWheel = InterpolatePreciseWheel,
        KeyboardLayout = KeyboardLayout,
    };

    /// <summary>
    /// Windows 桌面 Classic 滚动条预设：使用 <see cref="Platform.ScrollbarStyle.Classic"/> 与 Win32 滚轮/回弹偏好，
    /// 用于在无头测试中复现 Windows 经典滚动条槽布局（<c>scrollbar-width: auto</c> 12px / <c>thin</c> 8px）。
    /// </summary>
    public static HeadlessWindowOptions Classic(WindowOptions? window = null) => new()
    {
        Window = window?.Clone() ?? new WindowOptions(),
        ScrollbarStyle = Platform.ScrollbarStyle.Classic,
        TrackpadBounce = true,
        InterpolatePreciseWheel = true,
    };
}
