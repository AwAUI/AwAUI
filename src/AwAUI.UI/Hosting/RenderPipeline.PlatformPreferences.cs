using AwAUI.Css.Media;
using AwAUI.Platform;

namespace AwAUI.UI;

public sealed partial class RenderPipeline
{
    /// <summary>同步宿主的系统偏好；仅当媒体查询的匹配结果变化时重算样式。</summary>
    public bool SetPrefersReducedMotion(bool value)
    {
        var media = _engine.Environment.Media;
        if (media.PrefersReducedMotion == value) return false;
        media.PrefersReducedMotion = value;
        if (value) _scrollManager?.CancelEdgeFeedback();
        if (!_engine.EnvironmentChanged()) return false;
        StyleSheetsChanged();
        return true;
    }

    /// <summary>
    /// 同步宿主的系统外观（<c>prefers-color-scheme</c>）。即使没有媒体查询的匹配结果变化也重算样式：
    /// <c>light-dark()</c> 在 <c>color-scheme</c> 为 normal 或同时支持两者时按此偏好选分支（样式标记为 DependsOnEnvironment）。
    /// </summary>
    internal bool IsPrefersDark => _engine.Environment.Media.ColorScheme == MediaColorScheme.Dark;

    internal bool SetPrefersDark(bool value)
    {
        var media = _engine.Environment.Media;
        var scheme = value ? MediaColorScheme.Dark : MediaColorScheme.Light;
        if (media.ColorScheme == scheme) return false;
        media.ColorScheme = scheme;
        _engine.EnvironmentChanged();
        StyleSheetsChanged();
        return true;
    }

    /// <summary>
    /// 同步平台的指针精确度能力：<c>pointer</c> 与 <c>any-pointer</c> 媒体查询。返回值表示媒体查询环境发生变化；
    /// 变化时重算样式，组件也可以在事件处理中读取当前能力（例如粗指针下的底部抽屉拖动）。
    /// </summary>
    public bool SetPointerCapabilities(PointerCapability primary, PointerCapability any)
    {
        var media = _engine.Environment.Media;
        var primaryMedia = ToMediaCapability(primary);
        var anyMedia = ToMediaCapability(any);
        if (media.Pointer == primaryMedia && media.AnyPointer == anyMedia) return false;
        media.Pointer = primaryMedia;
        media.AnyPointer = anyMedia;
        if (!_engine.EnvironmentChanged()) return false;
        StyleSheetsChanged();
        return true;
    }

    /// <summary>当前媒体查询环境中的主指针能力。</summary>
    public PointerCapability PrimaryPointerCapability => FromMediaCapability(_engine.Environment.Media.Pointer);

    /// <summary>当前媒体查询环境中的任一指针能力。</summary>
    public PointerCapability AnyPointerCapability => FromMediaCapability(_engine.Environment.Media.AnyPointer);

    static MediaPointerCapability ToMediaCapability(PointerCapability value) => value switch
    {
        PointerCapability.Coarse => MediaPointerCapability.Coarse,
        PointerCapability.None => MediaPointerCapability.None,
        _ => MediaPointerCapability.Fine,
    };

    static PointerCapability FromMediaCapability(MediaPointerCapability value) => value switch
    {
        MediaPointerCapability.Coarse => PointerCapability.Coarse,
        MediaPointerCapability.None => PointerCapability.None,
        _ => PointerCapability.Fine,
    };

    /// <summary>
    /// 同步系统的高对比 / 强制颜色模式：<c>forced-colors: active</c> 与 <c>prefers-contrast: more</c>（design/04「平台偏好」）。
    /// 媒体查询的匹配结果变化，或样式用到了系统颜色（强制颜色模式下取高对比调色板）时重算样式。
    /// </summary>
    internal bool SetForcedColors(bool highContrast)
    {
        var media = _engine.Environment.Media;
        var contrast = highContrast ? MediaContrastPreference.More : MediaContrastPreference.NoPreference;
        if (media.ForcedColors == highContrast && media.PrefersContrast == contrast) return false;
        media.ForcedColors = highContrast;
        media.PrefersContrast = contrast;
        if (!_engine.EnvironmentChanged() && !_engine.UsesSystemColors) return false;
        StyleSheetsChanged();
        return true;
    }

    /// <summary>
    /// 同步平台强调色：系统颜色 <c>AccentColor</c> / <c>AccentColorText</c> / <c>SelectedItem</c> / <c>SelectedItemText</c> 随之变化
    /// （CSS Color 4 §6.2）。只有样式用到过系统颜色时才重算。
    /// </summary>
    internal bool SetAccentColor(Color? accent)
    {
        var env = _engine.Environment;
        if (System.Nullable.Equals(env.AccentColor, accent)) return false;
        env.AccentColor = accent;
        if (!_engine.UsesSystemColors) return false;
        _engine.EnvironmentChanged();
        StyleSheetsChanged();
        return true;
    }

    /// <summary>当前根字体缩放倍数（用于 Android <c>fontScale</c> 与 iOS Dynamic Type，驱动 <c>rem</c> 与默认字号基准）。</summary>
    public double RootFontScale => _engine.Environment.FontScale;

    /// <summary>
    /// 同步系统根字体缩放倍数（design/24 §1）。变化时重新计算样式与布局。
    /// </summary>
    public bool SetRootFontScale(double scale)
    {
        var env = _engine.Environment;
        double prev = env.FontScale;
        env.FontScale = scale;
        if (env.FontScale.Equals(prev)) return false;
        _engine.EnvironmentChanged();
        StyleSheetsChanged();
        return true;
    }
}
