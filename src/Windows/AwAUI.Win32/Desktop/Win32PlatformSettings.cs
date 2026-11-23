using System;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// 系统级外观与输入设置（design/04「平台偏好」）。强调色优先取 <c>DwmGetColorizationColor</c>，失败时读
/// <c>HKCU\Software\Microsoft\Windows\DWM\AccentColor</c>；高对比读 SPI_GETHIGHCONTRAST；双击间隔/距离来自
/// GetDoubleClickTime 与 SM_CXDOUBLECLK。窗口收到 WM_SETTINGCHANGE / WM_DWMCOLORIZATIONCOLORCHANGED /
/// WM_SYSCOLORCHANGE 时调用 <see cref="Refresh"/>，值有变化才触发 <see cref="PlatformSettings.Changed"/>。
/// </summary>
internal sealed unsafe class Win32PlatformSettings : PlatformSettings
{
    const string DwmKey = @"Software\Microsoft\Windows\DWM";

    Color? _accent;
    bool _highContrast;
    TimeSpan _doubleClickTime = TimeSpan.FromMilliseconds(500);
    double _doubleClickDistance = 4;

    public Win32PlatformSettings()
    {
        // 创建时读取一次，之后随系统消息刷新；无订阅者时 Changed 不会产生影响。
        Refresh();
    }

    public override Color? AccentColor => _accent;
    public override bool HighContrast => _highContrast;
    public override TimeSpan DoubleClickTime => _doubleClickTime;
    public override double DoubleClickDistance => _doubleClickDistance;

    /// <summary>重新读取系统设置；只在值变化时触发 Changed。</summary>
    public void Refresh()
    {
        Color? accent = ReadAccent();
        bool highContrast = ReadHighContrast();
        var doubleClickTime = Win32SettingsLogic.DoubleClickTime(User32.GetDoubleClickTime());
        double doubleClickDistance = Win32SettingsLogic.DoubleClickDistance(User32.GetSystemMetrics(SM_CXDOUBLECLK));

        bool changed = !Nullable.Equals(_accent, accent)
            || _highContrast != highContrast
            || _doubleClickTime != doubleClickTime
            || !_doubleClickDistance.Equals(doubleClickDistance);
        if (!changed) return;

        _accent = accent;
        _highContrast = highContrast;
        _doubleClickTime = doubleClickTime;
        _doubleClickDistance = doubleClickDistance;
        OnChanged();
    }

    static Color? ReadAccent()
    {
        try
        {
            if (Dwmapi.DwmGetColorizationColor(out uint colorization, out _) == 0)
                return Win32SettingsLogic.FromDwmColorizationColor(colorization);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        return ReadRegistryAccent();
    }

    static Color? ReadRegistryAccent()
    {
        try
        {
            fixed (char* subKey = DwmKey)
            {
                if (Advapi32.RegOpenKeyExW(Advapi32.HKEY_CURRENT_USER, subKey, 0, Advapi32.KEY_READ, out var key) != 0)
                    return null;
                try
                {
                    if (ReadDword(key, "AccentColor", out uint accent))
                        return Win32SettingsLogic.FromAccentRegistry(accent);
                    // ColorizationColor 与 DwmGetColorizationColor 同为 0xAARRGGBB
                    if (ReadDword(key, "ColorizationColor", out uint colorization))
                        return Win32SettingsLogic.FromDwmColorizationColor(colorization);
                }
                finally
                {
                    Advapi32.RegCloseKey(key);
                }
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        return null;
    }

    static unsafe bool ReadDword(IntPtr key, string name, out uint value)
    {
        value = 0;
        uint local = 0;
        fixed (char* pName = name)
        {
            uint size = sizeof(uint), type;
            if (Advapi32.RegQueryValueExW(key, pName, IntPtr.Zero, out type, (byte*)&local, ref size) != 0) return false;
            if (type != Advapi32.REG_DWORD || size != sizeof(uint)) return false;
        }
        value = local;
        return true;
    }

    static bool ReadHighContrast()
    {
        var info = default(HIGHCONTRASTW);
        info.cbSize = (uint)sizeof(HIGHCONTRASTW);
        if (User32.SystemParametersInfoW(SPI_GETHIGHCONTRAST, info.cbSize, &info, 0) == 0) return false;
        return Win32SettingsLogic.IsHighContrast(info.dwFlags);
    }
}
