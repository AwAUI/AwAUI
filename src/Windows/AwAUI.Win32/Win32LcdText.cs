using System;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Win32.Interop;

namespace AwAUI.Win32;

/// <summary>只依赖 Windows 提供的字体平滑和显示配置；不根据缓冲格式猜测面板排列。</summary>
internal sealed unsafe class Win32LcdText
{
    const uint SpiGetFontSmoothing = 0x004A, SpiGetFontSmoothingType = 0x200A;
    const uint ClearType = 2;
    const int SmRemoteSession = 0x1000, PerMonitorAware = 2;
    const uint DmDisplayOrientation = 0x00000080, EnumCurrentSettings = unchecked((uint)-1);
    static readonly Guid s_factoryIid = new("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");

    IntPtr _settingsMonitor;
    LcdPixelGeometry _configuredGeometry;

    public LcdPixelGeometry Query(IntPtr hwnd, bool refreshSettings)
    {
        if (refreshSettings) _settingsMonitor = IntPtr.Zero;
        if (hwnd == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393)
            || User32.GetSystemMetrics(SmRemoteSession) != 0
            || GetAwarenessFromDpiAwarenessContext(GetWindowDpiAwarenessContext(hwnd)) != PerMonitorAware)
            return LcdPixelGeometry.Unknown;

        var monitor = User32.MonitorFromWindow(hwnd, 0 /* MONITOR_DEFAULTTONULL */);
        var info = new MONITORINFOEXW { cbSize = (uint)sizeof(MONITORINFOEXW) };
        if (monitor == IntPtr.Zero || User32.GetMonitorInfoExW(monitor, &info) == 0) return LcdPixelGeometry.Unknown;
        RECT client;
        if (User32.GetClientRect(hwnd, &client) == 0 || client.Width <= 0 || client.Height <= 0) return LcdPixelGeometry.Unknown;
        var topLeft = new POINT { X = client.Left, Y = client.Top };
        var bottomRight = new POINT { X = client.Right, Y = client.Bottom };
        if (User32.ClientToScreen(hwnd, &topLeft) == 0 || User32.ClientToScreen(hwnd, &bottomRight) == 0
            || topLeft.X < info.rcMonitor.Left || topLeft.Y < info.rcMonitor.Top
            || bottomRight.X > info.rcMonitor.Right || bottomRight.Y > info.rcMonitor.Bottom)
            return LcdPixelGeometry.Unknown; // 跨屏或客户区不完全在该显示器上。

        // 拖动或缩放时只更新窗口与显示器的包含关系；设置或显示模式变化时重新查询原生配置。
        if (_settingsMonitor != monitor)
        {
            _configuredGeometry = ReadGeometry(monitor, info.szDevice);
            _settingsMonitor = monitor;
        }
        return _configuredGeometry;
    }

    static LcdPixelGeometry ReadGeometry(IntPtr monitor, char* deviceName)
    {
        uint enabled = 0, type = 0;
        if (User32.SystemParametersInfoW(SpiGetFontSmoothing, 0, &enabled, 0) == 0 || enabled == 0
            || User32.SystemParametersInfoW(SpiGetFontSmoothingType, 0, &type, 0) == 0 || type != ClearType)
            return LcdPixelGeometry.Unknown;
        var mode = new DeviceMode { Size = (ushort)sizeof(DeviceMode) };
        if (EnumDisplaySettingsW(deviceName, EnumCurrentSettings, &mode) == 0
            || (mode.Fields & DmDisplayOrientation) == 0 || mode.Orientation != 0)
            return LcdPixelGeometry.Unknown;

        // DirectWrite 只用于读取这块显示器的 ClearType 配置。排版、字体与掩码仍由 AwAUI 负责。
        IntPtr factory = IntPtr.Zero, parameters = IntPtr.Zero;
        try
        {
            var iid = s_factoryIid;
            if (DWriteCreateFactory(0 /* SHARED */, &iid, &factory) < 0 || factory == IntPtr.Zero)
                return LcdPixelGeometry.Unknown;
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Slot(factory, 11); // CreateMonitorRenderingParams
            if (create(factory, monitor, &parameters) < 0 || parameters == IntPtr.Zero) return LcdPixelGeometry.Unknown;
            var level = (delegate* unmanaged[Stdcall]<IntPtr, float>)Slot(parameters, 5); // GetClearTypeLevel
            if (!(level(parameters) > 0)) return LcdPixelGeometry.Unknown;
            var geometry = (delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(parameters, 6); // GetPixelGeometry
            return geometry(parameters) switch { 1 => LcdPixelGeometry.Rgb, 2 => LcdPixelGeometry.Bgr, _ => LcdPixelGeometry.Unknown };
        }
        catch (DllNotFoundException) { return LcdPixelGeometry.Unknown; }
        catch (EntryPointNotFoundException) { return LcdPixelGeometry.Unknown; }
        finally
        {
            Release(parameters);
            Release(factory);
        }
    }

    static IntPtr Slot(IntPtr instance, int index) => (*(IntPtr**)instance)[index];

    static void Release(IntPtr instance)
    {
        if (instance != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(instance, 2))(instance);
    }

    // DEVMODEW 的固定部分（wingdi.h）。只读取显示方向，保留其余字段的原生空间。
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    struct DeviceMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(84)] public uint Orientation;
    }

    [DllImport("user32.dll", ExactSpelling = true)] static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll", ExactSpelling = true)] static extern int EnumDisplaySettingsW(char* deviceName, uint mode, DeviceMode* settings);
    [DllImport("dwrite.dll", ExactSpelling = true)] static extern int DWriteCreateFactory(uint type, Guid* iid, IntPtr* factory);
}
