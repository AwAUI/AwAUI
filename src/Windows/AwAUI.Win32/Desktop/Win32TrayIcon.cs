using System;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>托盘图标工厂（design/04「托盘」）：经 <c>PlatformBackend.GetService&lt;TrayIconProvider&gt;()</c> 取得。</summary>
internal sealed class Win32TrayIconProvider : TrayIconProvider
{
    readonly Win32Platform _platform;

    internal Win32TrayIconProvider(Win32Platform platform) => _platform = platform;

    public override TrayIcon Create() => new Win32TrayIcon(_platform);
}

/// <summary>
/// 托盘图标：Shell_NotifyIconW + 平台的消息窗口（隐藏、message-only）接收回调。左键抬起触发 <see cref="TrayIcon.Clicked"/>，
/// 右键抬起用 TrackPopupMenu 弹出 <see cref="TrayIcon.Menu"/>，没有菜单时触发 <see cref="TrayIcon.ContextRequested"/>。任何原生调用失败都只让图标不出现，不抛异常。
/// </summary>
internal sealed unsafe class Win32TrayIcon : TrayIcon
{
    readonly Win32Platform _platform;
    readonly int _id;
    readonly IntPtr _hwnd;
    Bitmap? _icon;
    IntPtr _hIcon;
    bool _ownsIcon;
    string? _toolTip;
    NativeMenu? _menu;
    TrayIconClickBehavior _clickBehavior = TrayIconClickBehavior.PlatformDefault;
    bool _visible = true;
    bool _added;
    bool _disposed;

    internal Win32TrayIcon(Win32Platform platform)
    {
        _platform = platform;
        _id = platform.RegisterTrayIcon(this);
        _hwnd = platform.TrayWindow;
        _hIcon = LoadDefaultIcon();
        Add();
    }

    public override Bitmap? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            OnUiThread(() => ApplyIcon(value));
        }
    }

    public override string? ToolTip
    {
        get => _toolTip;
        set
        {
            _toolTip = value;
            OnUiThread(Modify);
        }
    }

    public override NativeMenu? Menu
    {
        get => _menu;
        set => _menu = value;
    }

    public override TrayIconClickBehavior ClickBehavior
    {
        get => _clickBehavior;
        set => _clickBehavior = value;
    }

    public override bool IsVisible
    {
        get => _visible;
        set
        {
            _visible = value;
            OnUiThread(() =>
            {
                if (value) Add();
                else Delete();
            });
        }
    }

    /// <summary>
    /// 收到 <c>TaskbarCreated</c> 后重新登记图标。该消息不只表示 Explorer 重启：Windows 10 起主显示器 DPI 变化时也会广播，
    /// 此时旧图标仍在，直接 NIM_ADD 会失败。先删除（重启后图标本就不存在，失败可忽略）再添加。
    /// </summary>
    internal void ReAddAfterTaskbarRestart()
    {
        if (_disposed || !_visible) return;
        var data = CreateData();
        Shell32.Shell_NotifyIconW(NIM_DELETE, &data);
        _added = false;
        Add();
    }

    internal void HandleCallback(int mouseMessage)
    {
        if (_disposed) return;
        switch ((uint)mouseMessage)
        {
            case WM_LBUTTONUP:
                if (_clickBehavior == TrayIconClickBehavior.ClickOpensMenu && _menu is not null)
                    ShowMenu();
                else
                    OnClicked();
                break;
            case WM_LBUTTONDBLCLK:
                OnDoubleClicked();
                break;
            case WM_RBUTTONUP:
            case WM_CONTEXTMENU:
                // 没有调用 NIM_SETVERSION：鼠标右键与键盘菜单键都只送来一次 WM_RBUTTONUP，不会重复触发。
                // 在回调内同步触发，此时进程可以取得前台，应用自绘的菜单才能在点击别处时关闭
                if (_menu is null) OnContextRequested();
                else ShowMenu();
                break;
        }
    }

    void ApplyIcon(Bitmap? bitmap)
    {
        if (_disposed) return;
        var icon = bitmap is null ? LoadDefaultIcon() : Win32Window.CreateIcon(bitmap);
        if (icon == IntPtr.Zero) return; // 转换 / 加载失败：保留旧图标
        var previous = _hIcon;
        bool previousOwned = _ownsIcon;
        _hIcon = icon;
        _ownsIcon = bitmap is not null;
        if (previousOwned && previous != IntPtr.Zero) User32.DestroyIcon(previous);
        Modify();
    }

    void Add()
    {
        if (_disposed || _added) return;
        var data = CreateData();
        _added = Shell32.Shell_NotifyIconW(NIM_ADD, &data) != 0;
    }

    void Modify()
    {
        if (_disposed || !_added) return;
        var data = CreateData();
        Shell32.Shell_NotifyIconW(NIM_MODIFY, &data);
    }

    void Delete()
    {
        if (_disposed || !_added) return;
        var data = CreateData();
        Shell32.Shell_NotifyIconW(NIM_DELETE, &data);
        _added = false;
    }

    NOTIFYICONDATAW CreateData()
    {
        var data = default(NOTIFYICONDATAW);
        data.cbSize = (uint)sizeof(NOTIFYICONDATAW);
        data.hWnd = _hwnd;
        data.uID = (uint)_id;
        data.uFlags = NIF_MESSAGE | NIF_TIP | (_hIcon != IntPtr.Zero ? NIF_ICON : 0);
        data.uCallbackMessage = WM_AWAUI_TRAY;
        data.hIcon = _hIcon;
        // 定长缓冲区在局部结构体中已经固定，可直接取指针
        CopyText(data.szTip, 128, _toolTip);
        return data;
    }

    void ShowMenu()
    {
        var menu = _menu;
        if (menu is null) return;
        var hwnd = _hwnd;
        if (hwnd == IntPtr.Zero) return;
        POINT point;
        if (User32.GetCursorPos(&point) == 0) return;

        var builder = new Win32MenuBuilder();
        if (!builder.Build(menu, popup: true)) return;
        try
        {
            // 托盘菜单的常规做法：先把隐藏窗口设为前台，菜单才会在点击别处时关闭
            User32.SetForegroundWindow(hwnd);
            uint flags = TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY;
            int id = User32.TrackPopupMenu(builder.Root, flags, point.X, point.Y, 0, hwnd, null);
            User32.PostMessageW(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            if (id > 0 && builder.TryGetItem(id, out var item)) item.RaiseClick();
        }
        finally
        {
            builder.Destroy();
        }
    }

    static IntPtr LoadDefaultIcon()
    {
        try { return User32.LoadIconW(IntPtr.Zero, new IntPtr(IDI_APPLICATION)); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return IntPtr.Zero; }
    }

    static void CopyText(char* destination, int capacity, string? text)
    {
        if (capacity <= 0) return;
        int length = text is null ? 0 : Math.Min(text.Length, capacity - 1);
        for (int i = 0; i < length; i++) destination[i] = text![i];
        destination[length] = '\0';
    }

    void OnUiThread(Action action)
    {
        if (_disposed) return;
        if (_platform.Dispatcher.CheckAccess()) action();
        else _platform.Dispatcher.Post(() => { if (!_disposed) action(); });
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_added)
        {
            var data = default(NOTIFYICONDATAW);
            data.cbSize = (uint)sizeof(NOTIFYICONDATAW);
            data.hWnd = _hwnd;
            data.uID = (uint)_id;
            Shell32.Shell_NotifyIconW(NIM_DELETE, &data);
            _added = false;
        }
        _platform.UnregisterTrayIcon(_id);
        if (_ownsIcon && _hIcon != IntPtr.Zero) User32.DestroyIcon(_hIcon);
        _hIcon = IntPtr.Zero;
        _ownsIcon = false;
        _menu = null;
    }
}
