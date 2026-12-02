using System;
using AwAUI.Platform;

namespace AwAUI.Headless;

/// <summary>
/// 可脚本化的系统外观偏好（design/04「平台偏好」）。测试直接设置 <see cref="PrefersDark"/>，
/// 值变化时在调用线程上触发 <see cref="PrefersDarkChanged"/>，用于驱动 <c>UIHost</c> 的 prefers-color-scheme。
/// </summary>
public sealed class HeadlessAppearancePreference : IAppearancePreference
{
    bool _prefersDark;

    /// <summary>当前是否深色外观；赋值时若值真的变化则触发 <see cref="PrefersDarkChanged"/>。</summary>
    public bool PrefersDark
    {
        get => _prefersDark;
        set
        {
            if (_prefersDark == value) return;
            _prefersDark = value;
            PrefersDarkChanged?.Invoke(value);
        }
    }

    public event Action<bool>? PrefersDarkChanged;
}

/// <summary>
/// 可脚本化的减少动态效果偏好（design/04「平台偏好」）。测试直接设置 <see cref="PrefersReducedMotion"/>，
/// 值变化时触发 <see cref="PrefersReducedMotionChanged"/>。
/// </summary>
public sealed class HeadlessReducedMotionPreference : IReducedMotionPreference
{
    bool _prefersReducedMotion;

    /// <summary>当前是否偏好减少动态效果；赋值时若值真的变化则触发 <see cref="PrefersReducedMotionChanged"/>。</summary>
    public bool PrefersReducedMotion
    {
        get => _prefersReducedMotion;
        set
        {
            if (_prefersReducedMotion == value) return;
            _prefersReducedMotion = value;
            PrefersReducedMotionChanged?.Invoke(value);
        }
    }

    public event Action<bool>? PrefersReducedMotionChanged;
}

/// <summary>
/// 可脚本化的平台设置（design/04「平台偏好」）：强调色、高对比 / 强制颜色、双击时间与距离都可设置，
/// 每次修改后触发 <see cref="PlatformSettings.Changed"/>。未设置的项使用 <see cref="PlatformSettings"/> 的默认值。
/// <para>
/// 基类成员是只读虚属性，因此这里重写 getter，并用 <c>Set…</c> 方法修改（netstandard2.0 上没有
/// 给只读虚属性追加 setter 的语法）。同一实例既可作为 <see cref="PlatformSettings"/> 经
/// <c>HeadlessPlatform.GetService</c> 取得，也可以直接使用便捷属性。
/// </para>
/// </summary>
public sealed class HeadlessPlatformSettings : PlatformSettings
{
    Color? _accentColor;
    bool _highContrast;
    TimeSpan _doubleClickTime = TimeSpan.FromMilliseconds(500);
    double _doubleClickDistance = 4;
    double _touchDoubleClickDistance = 16;
    PointerCapability _primaryPointerCapability = PointerCapability.Fine;
    PointerCapability _anyPointerCapability = PointerCapability.Fine;

    public override Color? AccentColor => _accentColor;

    public override bool HighContrast => _highContrast;

    public override TimeSpan DoubleClickTime => _doubleClickTime;

    public override double DoubleClickDistance => _doubleClickDistance;

    public override double TouchDoubleClickDistance => _touchDoubleClickDistance;

    public override PointerCapability PrimaryPointerCapability => _primaryPointerCapability;

    public override PointerCapability AnyPointerCapability => _anyPointerCapability;

    /// <summary>设置系统强调色（null 表示没有该概念）；触发 <see cref="PlatformSettings.Changed"/>。</summary>
    public void SetAccentColor(Color? color)
    {
        if (Nullable.Equals(_accentColor, color)) return;
        _accentColor = color;
        OnChanged();
    }

    /// <summary>设置高对比 / 强制颜色；触发 <see cref="PlatformSettings.Changed"/>。</summary>
    public void SetHighContrast(bool highContrast)
    {
        if (_highContrast == highContrast) return;
        _highContrast = highContrast;
        OnChanged();
    }

    /// <summary>设置双击最大间隔；触发 <see cref="PlatformSettings.Changed"/>。</summary>
    public void SetDoubleClickTime(TimeSpan value)
    {
        if (_doubleClickTime == value) return;
        _doubleClickTime = value;
        OnChanged();
    }

    /// <summary>设置双击最大距离（逻辑像素）；触发 <see cref="PlatformSettings.Changed"/>。</summary>
    public void SetDoubleClickDistance(double value)
    {
        if (_doubleClickDistance == value) return;
        _doubleClickDistance = value;
        OnChanged();
    }

    /// <summary>设置触摸下的双击最大距离（逻辑像素）；触发 <see cref="PlatformSettings.Changed"/>。</summary>
    public void SetTouchDoubleClickDistance(double value)
    {
        if (_touchDoubleClickDistance == value) return;
        _touchDoubleClickDistance = value;
        OnChanged();
    }

    /// <summary>设置主指针与任一指针能力；触发 <see cref="PlatformSettings.Changed"/>。</summary>
    public void SetPointerCapabilities(PointerCapability primary, PointerCapability any)
    {
        if (_primaryPointerCapability == primary && _anyPointerCapability == any) return;
        _primaryPointerCapability = primary;
        _anyPointerCapability = any;
        OnChanged();
    }

    /// <summary>手动触发 <see cref="PlatformSettings.Changed"/>（模拟平台在值未变时也通知的一次刷新）。</summary>
    public void RaiseChanged() => OnChanged();
}
