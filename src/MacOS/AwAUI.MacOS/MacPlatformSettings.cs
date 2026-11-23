using System;
using AwAUI.Platform;
using static AwAUI.MacOS.Interop.ObjC;

namespace AwAUI.MacOS;

/// <summary>
/// macOS 的系统外观与输入设置（design/04「平台偏好」）：
/// 强调色来自 <c>NSColor.controlAccentColor</c>（转成 sRGB）、高对比来自
/// <c>NSWorkspace.accessibilityDisplayShouldIncreaseContrast</c>、双击间隔来自 <c>NSEvent.doubleClickInterval</c>。
/// 系统通知到达时刷新缓存并在 UI 线程触发 <see cref="PlatformSettings.Changed"/>（<see cref="PlatformSettings"/> 是基类）。
/// <para>
/// AppKit 只能在主线程访问：第一次读取发生在主线程时才真正查询系统；其他线程读到缓存（可能尚未初始化）。
/// 双击距离在 macOS 上没有公开 API，沿用基类的默认值 4。
/// </para>
/// </summary>
internal sealed class MacPlatformSettings : PlatformSettings
{
    static readonly TimeSpan DefaultDoubleClick = TimeSpan.FromMilliseconds(500);

    readonly MacPlatform _platform;

    Color? _accent;
    bool _highContrast;
    TimeSpan _doubleClickTime = DefaultDoubleClick;
    bool _read;

    public MacPlatformSettings(MacPlatform platform)
    {
        _platform = platform;
        EnsureRead();
    }

    public override Color? AccentColor
    {
        get { EnsureRead(); return _accent; }
    }

    public override bool HighContrast
    {
        get { EnsureRead(); return _highContrast; }
    }

    public override TimeSpan DoubleClickTime
    {
        get { EnsureRead(); return _doubleClickTime; }
    }

    /// <summary>系统通知（系统颜色 / 辅助功能显示选项变化）到达：刷新并通知监听者。</summary>
    internal void OnSystemNotification()
    {
        if (!_platform.Dispatcher.CheckAccess()) return;
        Read(notify: true);
    }

    /// <summary>只在主线程上做第一次读取；其他线程不触碰 AppKit。</summary>
    void EnsureRead()
    {
        if (!_read && _platform.Dispatcher.CheckAccess()) Read(notify: false);
    }

    void Read(bool notify)
    {
        if (!_platform.Dispatcher.CheckAccess()) return;
        var accent = ReadAccentColor();
        bool highContrast = ReadHighContrast();
        var doubleClick = ReadDoubleClickInterval();
        bool changed = !_read || accent != _accent || highContrast != _highContrast || doubleClick != _doubleClickTime;
        _accent = accent;
        _highContrast = highContrast;
        _doubleClickTime = doubleClick;
        _read = true;
        if (notify && changed) OnChanged();
    }

    static unsafe Color? ReadAccentColor()
    {
        var colorClass = TryClass("NSColor");
        if (colorClass == IntPtr.Zero) return null;
        if (SendByte(colorClass, Sel("respondsToSelector:"), Sel("controlAccentColor")) == 0) return null;

        var color = Send(colorClass, Sel("controlAccentColor"));
        if (color == IntPtr.Zero) return null;

        // controlAccentColor 可能在 P3 等空间里；统一转成 sRGB 再读分量
        var spaceClass = TryClass("NSColorSpace");
        if (spaceClass != IntPtr.Zero)
        {
            var srgb = Send(spaceClass, Sel("sRGBColorSpace"));
            if (srgb != IntPtr.Zero)
            {
                var converted = Send(color, Sel("colorUsingColorSpace:"), srgb);
                if (converted != IntPtr.Zero) color = converted;
            }
        }

        if (SendByte(color, Sel("respondsToSelector:"), Sel("getRed:green:blue:alpha:")) == 0) return null;

        double red = 0, green = 0, blue = 0, alpha = 1;
        SendVoid(color, Sel("getRed:green:blue:alpha:"),
            (IntPtr)(&red), (IntPtr)(&green), (IntPtr)(&blue), (IntPtr)(&alpha));
        if (double.IsNaN(red) || double.IsNaN(green) || double.IsNaN(blue) || double.IsNaN(alpha)) return null;
        return new Color((float)Clamp01(red), (float)Clamp01(green), (float)Clamp01(blue), (float)Clamp01(alpha));
    }

    static bool ReadHighContrast()
    {
        var workspaceClass = TryClass("NSWorkspace");
        if (workspaceClass == IntPtr.Zero) return false;
        var workspace = Send(workspaceClass, Sel("sharedWorkspace"));
        if (workspace == IntPtr.Zero) return false;
        if (SendByte(workspace, Sel("respondsToSelector:"), Sel("accessibilityDisplayShouldIncreaseContrast")) == 0)
            return false;
        return SendByte(workspace, Sel("accessibilityDisplayShouldIncreaseContrast")) != 0;
    }

    static TimeSpan ReadDoubleClickInterval()
    {
        var eventClass = TryClass("NSEvent");
        if (eventClass == IntPtr.Zero) return DefaultDoubleClick;
        double seconds = SendDouble(eventClass, Sel("doubleClickInterval"));
        if (double.IsNaN(seconds) || seconds <= 0 || seconds > 10) return DefaultDoubleClick;
        return TimeSpan.FromSeconds(seconds);
    }

    static double Clamp01(double value) => value < 0 ? 0 : value > 1 ? 1 : value;
}
