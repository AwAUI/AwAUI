using System;
using AwAUI.Browser.Interop;
using AwAUI.Platform;

namespace AwAUI.Browser;

/// <summary>
/// 页面的系统外观偏好（<c>prefers-color-scheme</c>）与减少动态效果偏好（<c>prefers-reduced-motion</c>）。
/// 经 <see cref="BrowserWindow.GetFeature{T}"/> 交给框架；两个 <c>matchMedia</c> 查询是页面级的，所以平台共享一个实例。
/// <para>
/// 首次访问时 JS 端建立媒体查询监听（<c>preferencesInit</c>），变化经 <c>BrowserCallbacks.OnPreference</c> 回到这里。
/// 浏览器不支持 matchMedia 或互操作失败时保持 false，不影响窗口创建。
/// </para>
/// </summary>
internal sealed class BrowserPreferences : IAppearancePreference, IReducedMotionPreference
{
    bool _prefersDark;
    bool _prefersReducedMotion;
    bool _initialized;

    public bool PrefersDark => _prefersDark;

    public bool PrefersReducedMotion => _prefersReducedMotion;

    public event Action<bool>? PrefersDarkChanged;

    public event Action<bool>? PrefersReducedMotionChanged;

    /// <summary>读取初值并登记 JS 端的 change 监听；可重复调用。</summary>
    internal void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            var flags = BrowserPreferenceCodec.ParsePreferenceFlags(BrowserInterop.PreferencesInit());
            _prefersDark = flags[0];
            _prefersReducedMotion = flags[1];
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // 非浏览器宿主（单元测试、服务端）或页面禁用了媒体查询：保持 false。
            _prefersDark = false;
            _prefersReducedMotion = false;
        }
    }

    /// <summary>JS 端报告变化：0 = 深色外观，1 = 减少动态效果。在 UI 线程调用。</summary>
    internal void HandleChange(int kind, bool value)
    {
        if (kind == 0)
        {
            if (_prefersDark == value) return;
            _prefersDark = value;
            PrefersDarkChanged?.Invoke(value);
        }
        else if (kind == 1)
        {
            if (_prefersReducedMotion == value) return;
            _prefersReducedMotion = value;
            PrefersReducedMotionChanged?.Invoke(value);
        }
    }
}

/// <summary>
/// Web 的平台设置（design/04「平台偏好」）：<c>forced-colors: active</c> / <c>prefers-contrast: more</c>
/// 映射为 <see cref="HighContrast"/>，CSS 系统色 <c>AccentColor</c>（<c>CSS.supports('color', 'AccentColor')</c>
/// 支持时）映射为 <see cref="AccentColor"/>。双击参数沿用基类默认值 —— 浏览器不暴露系统设置。
/// <para>
/// 媒体查询变化经 JS 回调触发 <see cref="Refresh"/>，重新读取并只在值真的变化时触发 <see cref="PlatformSettings.Changed"/>。
/// 强调色没有变化事件（CSS 系统色不提供），只在其它设置变化时一起重读；这是 Web 平台的已知限制。
/// </para>
/// </summary>
internal sealed class BrowserPlatformSettings : PlatformSettings
{
    bool _highContrast;
    bool _primaryPointerCoarse;
    bool _anyPointerCoarse;
    Color? _accentColor;
    bool _initialized;

    public override bool HighContrast => _highContrast;

    public override Color? AccentColor => _accentColor;

    public override PointerCapability PrimaryPointerCapability => _primaryPointerCoarse ? PointerCapability.Coarse : PointerCapability.Fine;

    public override PointerCapability AnyPointerCapability => _anyPointerCoarse ? PointerCapability.Coarse : PointerCapability.Fine;

    /// <summary>读取初值并登记 JS 端的媒体查询监听；可重复调用。</summary>
    internal void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            Apply(BrowserPreferenceCodec.ParseSettings(BrowserInterop.PlatformSettingsInit()));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // 非浏览器宿主或页面不支持 matchMedia：保持默认（无高对比、无强调色）。
            Apply(default);
        }
    }

    /// <summary>媒体查询变化后重新读取；读取失败时保留上一次的值。</summary>
    internal void Refresh()
    {
        if (!_initialized) return;
        try
        {
            Apply(BrowserPreferenceCodec.ParseSettings(BrowserInterop.PlatformSettingsRead()));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // 页面正在卸载：保留最后已知值。
        }
    }

    void Apply(BrowserPlatformSettingsSnapshot snapshot)
    {
        bool changed = snapshot.HighContrast != _highContrast || !Nullable.Equals(snapshot.AccentColor, _accentColor)
            || snapshot.PrimaryPointerCoarse != _primaryPointerCoarse || snapshot.AnyPointerCoarse != _anyPointerCoarse;
        _highContrast = snapshot.HighContrast;
        _accentColor = snapshot.AccentColor;
        _primaryPointerCoarse = snapshot.PrimaryPointerCoarse;
        _anyPointerCoarse = snapshot.AnyPointerCoarse;
        if (changed) OnChanged();
    }
}
