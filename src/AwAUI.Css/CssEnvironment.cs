using System;
using AwAUI.Css.Media;

namespace AwAUI.Css;

/// <summary>
/// 样式计算所处的环境：媒体查询特性、视口（含 small/large/dynamic 视口）、<c>env()</c> 变量（安全区）与默认字体大小。
/// 由平台层维护；修改后需通知 <see cref="Cascade.StyleEngine.EnvironmentChanged"/>，以便重新求值媒体查询并重算样式。
/// </summary>
public sealed class CssEnvironment
{
    public CssEnvironment() : this(new MediaEnvironment()) { }

    public CssEnvironment(MediaEnvironment media) => Media = media ?? throw new ArgumentNullException(nameof(media));

    /// <summary>媒体查询求值所用的环境。视口宽高即 <see cref="MediaEnvironment.Width"/> / <see cref="MediaEnvironment.Height"/>。</summary>
    public MediaEnvironment Media { get; }

    /// <summary>当前（动态）视口宽度，<c>vw</c>/<c>dvw</c> 的基准。</summary>
    public double ViewportWidth => Media.Width;

    /// <summary>当前（动态）视口高度，<c>vh</c>/<c>dvh</c> 的基准。</summary>
    public double ViewportHeight => Media.Height;

    /// <summary>最小视口宽度（移动端工具栏全部展开时），<c>svw</c> 的基准；未设置时等于当前视口。</summary>
    public double? SmallViewportWidthOverride { get; set; }

    /// <summary>最小视口高度，<c>svh</c> 的基准；未设置时等于当前视口。</summary>
    public double? SmallViewportHeightOverride { get; set; }

    /// <summary>最大视口宽度（工具栏全部收起时），<c>lvw</c> 的基准；未设置时等于当前视口。</summary>
    public double? LargeViewportWidthOverride { get; set; }

    /// <summary>最大视口高度，<c>lvh</c> 的基准；未设置时等于当前视口。</summary>
    public double? LargeViewportHeightOverride { get; set; }

    public double SmallViewportWidth => SmallViewportWidthOverride ?? ViewportWidth;
    public double SmallViewportHeight => SmallViewportHeightOverride ?? ViewportHeight;
    public double LargeViewportWidth => LargeViewportWidthOverride ?? ViewportWidth;
    public double LargeViewportHeight => LargeViewportHeightOverride ?? ViewportHeight;

    /// <summary><c>env(safe-area-inset-top)</c>（px）。</summary>
    public double SafeAreaInsetTop { get; set; }

    /// <summary><c>env(safe-area-inset-right)</c>（px）。</summary>
    public double SafeAreaInsetRight { get; set; }

    /// <summary><c>env(safe-area-inset-bottom)</c>（px）。</summary>
    public double SafeAreaInsetBottom { get; set; }

    /// <summary><c>env(safe-area-inset-left)</c>（px）。</summary>
    public double SafeAreaInsetLeft { get; set; }

    double _fontScale = 1.0;

    /// <summary>
    /// 系统字体缩放倍数（Android <c>fontScale</c>、iOS Dynamic Type），默认 1.0，范围限制在 <c>[0.25, 8.0]</c>。
    /// 修改后调用 <see cref="Cascade.StyleEngine.EnvironmentChanged"/> 以重算根字号与 <c>rem</c>。
    /// </summary>
    public double FontScale
    {
        get => _fontScale;
        set => _fontScale = SanitizeFontScale(value);
    }

    /// <summary><c>medium</c> 字体大小，即 <c>font-size</c> 的初始值与根元素 <c>rem</c> 的基准（px）。CSS 规范与浏览器默认为 16 × <see cref="FontScale"/>。</summary>
    public double DefaultFontSize => 16.0 * _fontScale;

    static double SanitizeFontScale(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return 1.0;
        if (value < 0.25) return 0.25;
        if (value > 8.0) return 8.0;
        return value;
    }

    // ================= 系统颜色（CSS Color 4 §6.2） =================

    /// <summary>
    /// 平台强调色（<c>AccentColor</c>、<c>SelectedItem</c> 的取值，其文字色按对比度取黑或白）；为 null 时用默认调色板。
    /// 修改后调用 <see cref="Cascade.StyleEngine.EnvironmentChanged"/> 并重算用到系统颜色的样式（它们标记为依赖环境）。
    /// </summary>
    public Color? AccentColor { get; set; }

    Color?[]? _systemLight, _systemDark;

    /// <summary>
    /// 平台覆盖单个系统颜色（例如 Windows 的 <c>GetSysColor</c>、macOS 的 <c>NSColor</c> 语义色）：分别给出浅色与深色方案下的值，
    /// null 表示该方案沿用默认（强制颜色模式下覆盖同样优先）。修改后同样需要 <see cref="Cascade.StyleEngine.EnvironmentChanged"/>。
    /// </summary>
    public void SetSystemColor(Values.CssSystemColor color, Color? light, Color? dark)
    {
        int i = (int)color;
        if ((uint)i >= Values.CssSystemColors.Count) throw new ArgumentOutOfRangeException(nameof(color));
        if (light is not null) (_systemLight ??= new Color?[Values.CssSystemColors.Count])[i] = light;
        else if (_systemLight is not null) _systemLight[i] = null;
        if (dark is not null) (_systemDark ??= new Color?[Values.CssSystemColors.Count])[i] = dark;
        else if (_systemDark is not null) _systemDark[i] = null;
    }

    internal bool TryGetSystemColorOverride(Values.CssSystemColor color, bool dark, out Color value)
    {
        var table = dark ? _systemDark : _systemLight;
        if (table?[(int)color] is { } v)
        {
            value = v;
            return true;
        }
        value = default;
        return false;
    }

    // ================= 字体度量（ex / ch / cap / ic 及其根单位） =================

    /// <summary>
    /// 字体度量的来源（通常由 UI 层基于文本引擎提供）。为 null 时字体相对单位按规范的回退值换算：
    /// <c>ex</c> = 0.5em、<c>ch</c> = 0.5em、<c>ic</c> = 1em、<c>cap</c> ≈ 0.7em（规范要求退回字体的 ascent，没有字体时取典型值）。
    /// 字体加载或回退变化后调用 <see cref="Cascade.StyleEngine.FontMetricsChanged"/>。
    /// </summary>
    public Values.CssFontMetricsProvider? FontMetrics { get; set; }

    /// <summary>按名称取 <c>env()</c> 变量（px）；未知名称返回 false。</summary>
    public bool TryGetEnvironmentVariable(string name, out double value)
    {
        switch (name)
        {
            case "safe-area-inset-top": value = SafeAreaInsetTop; return true;
            case "safe-area-inset-right": value = SafeAreaInsetRight; return true;
            case "safe-area-inset-bottom": value = SafeAreaInsetBottom; return true;
            case "safe-area-inset-left": value = SafeAreaInsetLeft; return true;
            case "safe-area-max-inset-top": value = SafeAreaInsetTop; return true;
            case "safe-area-max-inset-right": value = SafeAreaInsetRight; return true;
            case "safe-area-max-inset-bottom": value = SafeAreaInsetBottom; return true;
            case "safe-area-max-inset-left": value = SafeAreaInsetLeft; return true;
            default: value = 0; return false;
        }
    }
}
