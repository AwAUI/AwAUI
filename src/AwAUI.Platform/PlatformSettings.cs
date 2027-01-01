using System;

namespace AwAUI.Platform;

/// <summary>设备的物理形态类别（桌面、手机、平板、电视、手表、车机等）。</summary>
public enum DeviceFormFactor : byte
{
    /// <summary>未知或平台未报告。</summary>
    Unknown,

    /// <summary>桌面设备（Windows / macOS / Linux 常规桌面）。</summary>
    Desktop,

    /// <summary>手机或小屏手持设备。</summary>
    Phone,

    /// <summary>平板或大屏触控设备。</summary>
    Tablet,

    /// <summary>电视 / 机顶盒（10-foot 界面，以遥控器 D-pad 为主输入，如 Android TV）。</summary>
    Tv,

    /// <summary>穿戴式手表设备。</summary>
    Watch,

    /// <summary>车载信息娱乐设备。</summary>
    Automotive,
}

/// <summary>
/// 系统级外观与输入设置（design/04「平台偏好」）：强调色、高对比 / 强制颜色、双击参数、指针能力与设备形态。
/// 经 <c>PlatformBackend.GetService&lt;PlatformSettings&gt;()</c> 查询；后端不提供时框架使用这里的默认值。
/// 用抽象类：之后可以追加带默认实现的成员。
/// </summary>
public abstract class PlatformSettings
{
    /// <summary>设备形态（如桌面、手机、平板、电视）。默认为 <see cref="DeviceFormFactor.Desktop"/>。</summary>
    public virtual DeviceFormFactor FormFactor => DeviceFormFactor.Desktop;

    /// <summary>系统强调色；平台没有该概念或无法读取时为 null。</summary>
    public virtual Color? AccentColor => null;

    /// <summary>系统处于高对比 / 强制颜色模式（CSS <c>forced-colors: active</c>、<c>prefers-contrast: more</c>）。</summary>
    public virtual bool HighContrast => false;

    /// <summary>两次点击被视为双击的最大间隔。</summary>
    public virtual TimeSpan DoubleClickTime => TimeSpan.FromMilliseconds(500);

    /// <summary>两次点击被视为双击的最大距离（逻辑像素，各方向）。</summary>
    public virtual double DoubleClickDistance => 4;

    /// <summary>触摸下的双击距离（逻辑像素）。</summary>
    public virtual double TouchDoubleClickDistance => 16;

    /// <summary>主指针的精确度（触屏通常为 <see cref="PointerCapability.Coarse"/>，鼠标 / 触控板为 <see cref="PointerCapability.Fine"/>）。</summary>
    public virtual PointerCapability PrimaryPointerCapability => PointerCapability.Fine;

    /// <summary>任一可用指针中最不精确的能力（存在触屏时通常为 <see cref="PointerCapability.Coarse"/>）。</summary>
    public virtual PointerCapability AnyPointerCapability => PointerCapability.Fine;

    /// <summary>
    /// 系统文本缩放倍数（Android <c>Configuration.FontScale</c>、iOS Dynamic Type 相对默认字号的缩放比例）。
    /// 默认为 1.0；框架据此调整 CSS <c>rem</c> 与根默认字号基准。
    /// </summary>
    public virtual double FontScale => 1.0;

    /// <summary>任一设置变化（在 UI 线程触发）。</summary>
    public event Action? Changed;

    protected void OnChanged() => Changed?.Invoke();
}
