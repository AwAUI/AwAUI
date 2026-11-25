using AwAUI.Css.Media;

namespace AwAUI.UI;

public sealed partial class RenderPipeline
{
    /// <summary>同步宿主的系统偏好；仅当媒体查询的匹配结果变化时重算样式。</summary>
    internal bool SetPrefersReducedMotion(bool value)
    {
        var media = _engine.Environment.Media;
        if (media.PrefersReducedMotion == value) return false;
        media.PrefersReducedMotion = value;
        if (!_engine.EnvironmentChanged()) return false;
        StyleSheetsChanged();
        return true;
    }

    /// <summary>
    /// 同步宿主的系统外观（<c>prefers-color-scheme</c>）。即使没有媒体查询的匹配结果变化也重算样式：
    /// <c>light-dark()</c> 在 <c>color-scheme</c> 为 normal 或同时支持两者时按此偏好选分支（样式标记为 DependsOnEnvironment）。
    /// </summary>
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
}
