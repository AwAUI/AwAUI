using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Graphics;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using AwAUI.X11.Interop;
using static AwAUI.X11.Interop.Xlib;

namespace AwAUI.X11;

/// <summary>
/// XEmbed 系统托盘图标（design/04「托盘」）。创建一个 override-redirect 子窗口，设置 <c>_XEMBED_INFO</c>，
/// 向 <c>_NET_SYSTEM_TRAY_S&lt;n&gt;</c> 选择的所有者发送 <c>SYSTEM_TRAY_REQUEST_DOCK</c>，由面板重设父窗口；
/// Expose / 尺寸变化时把 <see cref="Icon"/> 画进窗口，主要点击触发 <see cref="TrayIcon.Clicked"/>，
/// 右键在没有菜单时触发 <see cref="TrayIcon.ContextRequested"/>。
/// <para>
/// 没有系统托盘（选择没有所有者）时创建仍然成功但什么也不显示；面板之后才启动时当前实现不会自动重新入坞（见注释）。
/// 菜单与工具提示未实现：XEmbed 没有通用的菜单协议，工具提示需要面板协作；<see cref="TrayIcon.Menu"/> 只保存模型。
/// 图标按不透明像素绘制（24 位窗口没有 alpha 合成），alpha 通道被忽略。
/// </para>
/// 只在平台线程上运行。
/// </summary>
internal sealed unsafe class X11TrayIcon : TrayIcon
{
    /// <summary>XEMBED_MAPPED：面板应映射图标窗口。</summary>
    const long XEmbedMapped = 1L << 0;

    const int DefaultIconSize = 24;

    readonly X11Platform _platform;
    readonly X11TrayIconProvider _provider;
    readonly IntPtr _display;
    readonly X11Visual _visual;
    readonly ulong _traySelection;
    readonly ulong _trayOpcode;
    readonly ulong _trayIconSize;
    readonly ulong _xembedInfo;

    ulong _window;
    IntPtr _gc;
    Bitmap? _icon;
    string? _toolTip;
    NativeMenu? _menu;
    bool _visible = true;
    int _width = DefaultIconSize;
    int _height = DefaultIconSize;
    bool _disposed;

    internal X11TrayIcon(X11Platform platform, X11TrayIconProvider provider)
    {
        _platform = platform;
        _provider = provider;
        _display = platform.Display;
        _visual = platform.Visual;
        _traySelection = InternAtom(_display, "_NET_SYSTEM_TRAY_S" + platform.Screen);
        _trayOpcode = InternAtom(_display, "_NET_SYSTEM_TRAY_OPCODE");
        _trayIconSize = InternAtom(_display, "_NET_SYSTEM_TRAY_ICON_SIZE");
        _xembedInfo = InternAtom(_display, "_XEMBED_INFO");

        var attributes = new XSetWindowAttributes
        {
            background_pixmap = 0,
            border_pixel = 0,
            colormap = _visual.Colormap,
            override_redirect = 1,
            event_mask = ButtonPressMask | ButtonReleaseMask | ExposureMask | StructureNotifyMask
                | EnterWindowMask | LeaveWindowMask,
        };
        _window = XCreateWindow(_display, platform.Root, -DefaultIconSize, -DefaultIconSize,
            (uint)_width, (uint)_height, 0, _visual.Depth, InputOutput, _visual.Visual,
            CWBackPixmap | CWBorderPixel | CWColormap | CWEventMask | CWOverrideRedirect, &attributes);
        if (_window != 0) _gc = XCreateGC(_display, _window, 0, null);

        platform.RegisterTrayIcon(this);
        WriteXEmbedInfo();
        if (_visible) TryDock();
        XFlush(_display);
    }

    public override Bitmap? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            Paint();
        }
    }

    public override string? ToolTip
    {
        get => _toolTip;
        set
        {
            _toolTip = value;
            SetWindowName(value);
        }
    }

    /// <summary>右键菜单：模型被保存，但不显示（XEmbed 没有跨面板的菜单协议）。</summary>
    public override NativeMenu? Menu
    {
        get => _menu;
        set => _menu = value;
    }

    public override bool IsVisible
    {
        get => _visible;
        set
        {
            if (_visible == value || _disposed) return;
            _visible = value;
            WriteXEmbedInfo();
            if (_window != 0)
            {
                if (value) { TryDock(); XMapWindow(_display, _window); }
                else XUnmapWindow(_display, _window);
            }
            XFlush(_display);
        }
    }

    internal bool OwnsWindow(ulong window) => _window != 0 && window == _window;

    /// <summary>托盘窗口上的事件；返回 true 表示已消费。</summary>
    internal bool HandleEvent(XEvent* ev)
    {
        switch (ev->type)
        {
            case Expose:
                if (ev->xexpose.count == 0) Paint();
                return true;
            case ConfigureNotify:
                if (ev->xconfigure.width > 0 && ev->xconfigure.height > 0)
                {
                    _width = ev->xconfigure.width;
                    _height = ev->xconfigure.height;
                }
                Paint();
                return true;
            case ButtonPress:
                // 原生右键菜单未实现（见类型注释）；没有设置菜单时把右键交给应用
                if (ev->xbutton.button == 1) OnClicked();
                else if (ev->xbutton.button == 3) OnContextRequested();
                return true;
            case DestroyNotify:
                // 面板退出时可能销毁入坞的窗口；之后 IsVisible 重新设为 true 不会重建（没有自动恢复）
                _window = 0;
                return true;
        }
        return false;
    }

    void TryDock()
    {
        if (_window == 0) return;
        ulong owner = XGetSelectionOwner(_display, _traySelection);
        if (owner == 0) return; // 没有系统托盘

        int size = ReadIconSize(owner);
        if (size > 0 && size != _width)
        {
            _width = size;
            _height = size;
            XResizeWindow(_display, _window, (uint)size, (uint)size);
        }

        var ev = default(XEvent);
        ev.xclient.type = ClientMessage;
        ev.xclient.window = owner;
        ev.xclient.message_type = _trayOpcode;
        ev.xclient.format = 32;
        ev.xclient.l0 = 0; // CurrentTime
        ev.xclient.l1 = 0; // SYSTEM_TRAY_REQUEST_DOCK
        ev.xclient.l2 = (long)_window;
        ev.xclient.l3 = 0;
        ev.xclient.l4 = 0;
        XSendEvent(_display, owner, 0, 0, &ev);
        XMapWindow(_display, _window);
        XFlush(_display);
    }

    /// <summary>面板在它的选择窗口上公布 <c>_NET_SYSTEM_TRAY_ICON_SIZE</c>；没有时用 24。</summary>
    int ReadIconSize(ulong owner)
    {
        ulong actualType = 0, count = 0, after = 0;
        int format = 0;
        byte* data = null;
        XErrors.Trap();
        int status = XGetWindowProperty(_display, owner, _trayIconSize, 0, 1, 0, AnyPropertyType,
            &actualType, &format, &count, &after, &data);
        XSync(_display, 0);
        int error = XErrors.Untrap();
        try
        {
            if (error != 0 || status != 0 || data == null || format != 32 || count == 0) return DefaultIconSize;
            long value = ((long*)data)[0];
            return value >= 8 && value <= 256 ? (int)value : DefaultIconSize;
        }
        finally
        {
            if (data != null) XFree(data);
        }
    }

    void WriteXEmbedInfo()
    {
        if (_window == 0) return;
        long* info = stackalloc long[2];
        info[0] = 0; // XEMBED_VERSION
        info[1] = _visible ? XEmbedMapped : 0;
        XChangeProperty(_display, _window, _xembedInfo, _xembedInfo, 32, PropModeReplace, (byte*)info, 2);
    }

    void SetWindowName(string? text)
    {
        if (_window == 0) return;
        string value = text ?? "";
        var utf8 = Encoding.UTF8.GetBytes(value);
        var latin1 = new byte[value.Length];
        for (int i = 0; i < value.Length; i++) latin1[i] = value[i] <= 0xFF ? (byte)value[i] : (byte)'?';
        fixed (byte* u = utf8)
        fixed (byte* l = latin1)
        {
            XChangeProperty(_display, _window, _platform.NetWmName, _platform.Utf8String, 8, PropModeReplace, u, utf8.Length);
            XChangeProperty(_display, _window, XA_WM_NAME, XA_STRING, 8, PropModeReplace, l, latin1.Length);
        }
        XFlush(_display);
    }

    /// <summary>把图标按最近邻缩放画进托盘窗口。只支持 32 bpp 的视觉；其他情况不画（图标仍可点击）。</summary>
    void Paint()
    {
        if (_disposed || _window == 0 || _icon is null) return;
        if (_visual.BitsPerPixel != 32 || _width <= 0 || _height <= 0) return;

        int width = _width, height = _height;
        byte[] rgba = _icon.ToRgbaUnpremultiplied();
        int srcWidth = _icon.Width, srcHeight = _icon.Height;
        if (srcWidth <= 0 || srcHeight <= 0) return;

        var pixels = new byte[width * height * 4];
        bool bgr = _visual.RedMask == 0xFF0000; // 常见布局；否则按 RGBA 字节序写
        int o = 0;
        for (int y = 0; y < height; y++)
        {
            int sy = (int)((long)y * srcHeight / height);
            if (sy >= srcHeight) sy = srcHeight - 1;
            for (int x = 0; x < width; x++)
            {
                int sx = (int)((long)x * srcWidth / width);
                if (sx >= srcWidth) sx = srcWidth - 1;
                int s = (sy * srcWidth + sx) * 4;
                // 目标视觉是 32 位时保留 alpha（有合成器的面板可透明）；24 位窗口忽略 alpha
                pixels[o++] = bgr ? rgba[s + 2] : rgba[s];         // B / R
                pixels[o++] = rgba[s + 1];                          // G
                pixels[o++] = bgr ? rgba[s] : rgba[s + 2];         // R / B
                pixels[o++] = _visual.Depth == 32 ? rgba[s + 3] : (byte)0;
            }
        }

        fixed (byte* p = pixels)
        {
            var image = (XImage*)Marshal.AllocHGlobal(sizeof(XImage));
            try
            {
                *image = new XImage
                {
                    width = width,
                    height = height,
                    xoffset = 0,
                    format = ZPixmap,
                    data = (IntPtr)p,
                    byte_order = LSBFirst,
                    bitmap_unit = 32,
                    bitmap_bit_order = LSBFirst,
                    bitmap_pad = 32,
                    depth = _visual.Depth,
                    bytes_per_line = width * 4,
                    bits_per_pixel = 32,
                    red_mask = _visual.RedMask,
                    green_mask = _visual.GreenMask,
                    blue_mask = _visual.BlueMask,
                };
                if (XInitImage(image) == 0) return;
                XPutImage(_display, _window, _gc, image, 0, 0, 0, 0, (uint)width, (uint)height);
                XFlush(_display);
            }
            finally
            {
                Marshal.FreeHGlobal((IntPtr)image);
            }
        }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _platform.UnregisterTrayIcon(this);
        _provider.Remove(this);
        _icon = null;
        _menu = null;
        XErrors.Trap();
        if (_window != 0)
        {
            XDestroyWindow(_display, _window);
            _window = 0;
        }
        if (_gc != IntPtr.Zero)
        {
            XFreeGC(_display, _gc);
            _gc = IntPtr.Zero;
        }
        XSync(_display, 0);
        XErrors.Untrap();
    }
}

/// <summary>
/// X11 系统托盘图标工厂：优先探测会话总线上的 <c>org.kde.StatusNotifierWatcher</c> 走现代 SNI + DBusMenu
/// （支持完整右键菜单、ToolTip 与面板重启自动重注册），无 Watcher 时自动回退到 XEmbed 托盘。
/// </summary>
internal sealed class X11TrayIconProvider : TrayIconProvider, IDisposable
{
    readonly X11Platform _platform;
    readonly List<TrayIcon> _icons = new();

    public X11TrayIconProvider(X11Platform platform) => _platform = platform;

    public override TrayIcon Create()
    {
        TrayIcon icon = LinuxSniTrayIcon.IsWatcherAvailable()
            ? new LinuxSniTrayIcon(_platform.Dispatcher, connectToBus: true, onDisposed: i => _icons.Remove(i))
            : new X11TrayIcon(_platform, this);
        _icons.Add(icon);
        return icon;
    }

    internal void Remove(X11TrayIcon icon) => _icons.Remove(icon);

    public void Dispose()
    {
        foreach (var icon in _icons.ToArray()) icon.Dispose();
        _icons.Clear();
    }
}
