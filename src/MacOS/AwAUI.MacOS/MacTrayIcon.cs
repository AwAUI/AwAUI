using System;
using AwAUI.Graphics;
using AwAUI.MacOS.Interop;
using AwAUI.Platform;
using static AwAUI.MacOS.Interop.ObjC;

namespace AwAUI.MacOS;

/// <summary>macOS 托盘：状态栏图标（NSStatusBar / NSStatusItem）。</summary>
internal sealed class MacTrayIconProvider : TrayIconProvider
{
    readonly MacPlatform _platform;

    public MacTrayIconProvider(MacPlatform platform) => _platform = platform;

    public override TrayIcon Create() => new MacTrayIcon(_platform);
}

/// <summary>
/// NSStatusItem 的实现。图标位图经 <see cref="MacImages.CreateNSImage"/> 转成 NSImage；菜单模型变化时重建菜单；
/// 没有菜单时主点击触发 <see cref="TrayIcon.Clicked"/>（有菜单时 AppKit 用点击弹出菜单，不再触发 Clicked），
/// 右键或 Control + 点击触发 <see cref="TrayIcon.ContextRequested"/>（没有订阅者时 Control + 点击仍是 Clicked）。
/// 所有成员都应在 UI 线程上使用。
/// </summary>
internal sealed class MacTrayIcon : TrayIcon
{
    const string ClickSelector = "awTrayClicked:";
    const string TargetClass = "AwAUITrayTarget";
    const double VariableLength = -1.0; // NSVariableStatusItemLength
    const long NSImageOnly = 1;
    const long NSImageLeft = 2;
    const ulong NSEventMaskLeftMouseUp = 1UL << 2;
    const ulong NSEventMaskRightMouseUp = 1UL << 4;
    const ulong NSEventTypeRightMouseUp = 4UL;
    const ulong NSEventModifierFlagControl = 1UL << 18;

    readonly MacPlatform _platform;
    readonly IntPtr _statusBar;
    readonly IntPtr _statusItem;
    readonly IntPtr _button;
    readonly IntPtr _clickTarget;
    readonly MacMenuBuilder _menuBuilder;

    Bitmap? _icon;
    string? _toolTip;
    string? _title;
    bool _isTemplateIcon;
    NativeMenu? _menu;
    IntPtr _popupMenu;
    TrayIconClickBehavior _clickBehavior = TrayIconClickBehavior.PlatformDefault;
    bool _visible = true;
    bool _disposed;

    public MacTrayIcon(MacPlatform platform)
    {
        _platform = platform;
        var pool = objc_autoreleasePoolPush();
        try
        {
            _statusBar = Send(Class("NSStatusBar"), Sel("systemStatusBar"));
            _statusItem = _statusBar == IntPtr.Zero ? IntPtr.Zero
                : Retain(SendDouble(_statusBar, Sel("statusItemWithLength:"), VariableLength));
            _button = _statusItem == IntPtr.Zero ? IntPtr.Zero : Send(_statusItem, Sel("button"));
            if (_button != IntPtr.Zero)
            {
                SendVoidLong(_button, Sel("setImagePosition:"), 1L); // NSImageOnly
            }
            _clickTarget = Send(Send(Class(TargetClass), Sel("alloc")), Sel("init"));
            if (_clickTarget != IntPtr.Zero) MacNativeTargets.Register(_clickTarget, HandleClick);
            _menuBuilder = new MacMenuBuilder(platform);
            _menuBuilder.SetModel(null, RebuildMenu);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    public override Bitmap? Icon
    {
        get => _icon;
        set
        {
            if (_disposed) return;
            if (ReferenceEquals(_icon, value)) return;
            _icon = value;
            if (_button == IntPtr.Zero) return;
            if (value is null)
            {
                Send(_button, Sel("setImage:"), IntPtr.Zero);
                return;
            }
            var image = MacImages.CreateNSImage(value);
            if (image == IntPtr.Zero) return;
            try
            {
                // 状态栏图标通常高 18 点；按比例缩小
                double height = value.Height, width = value.Width;
                if (height > 18 && height > 0)
                {
                    width = width * 18 / height;
                    height = 18;
                }
                if (height > 0 && width > 0) Send(image, Sel("setSize:"), new NSSize(width, height));
                SendBool(image, Sel("setTemplate:"), _isTemplateIcon ? (byte)1 : (byte)0);
                Send(_button, Sel("setImage:"), image);
                UpdateImagePosition();
            }
            finally { Release(image); }
        }
    }

    public override string? Title
    {
        get => _title;
        set
        {
            if (_disposed) return;
            _title = value;
            if (_button == IntPtr.Zero) return;
            var ns = NewString(value ?? "");
            SendVoid(_button, Sel("setTitle:"), ns);
            Release(ns);
            UpdateImagePosition();
        }
    }

    public override bool IsTemplateIcon
    {
        get => _isTemplateIcon;
        set
        {
            if (_disposed || _isTemplateIcon == value) return;
            _isTemplateIcon = value;
            if (_button == IntPtr.Zero) return;
            var img = Send(_button, Sel("image"));
            if (img != IntPtr.Zero)
                SendBool(img, Sel("setTemplate:"), value ? (byte)1 : (byte)0);
        }
    }

    public override TrayIconClickBehavior ClickBehavior
    {
        get => _clickBehavior;
        set
        {
            if (_disposed || _clickBehavior == value) return;
            _clickBehavior = value;
            RebuildMenu();
        }
    }

    void UpdateImagePosition()
    {
        if (_button == IntPtr.Zero) return;
        SendVoidLong(_button, Sel("setImagePosition:"), string.IsNullOrEmpty(_title) ? NSImageOnly : NSImageLeft);
    }

    public override string? ToolTip
    {
        get => _toolTip;
        set
        {
            if (_disposed) return;
            _toolTip = value;
            if (_button == IntPtr.Zero) return;
            var ns = value is null ? IntPtr.Zero : NewString(value);
            SendVoid(_button, Sel("setToolTip:"), ns);
            if (ns != IntPtr.Zero) Release(ns);
        }
    }

    public override NativeMenu? Menu
    {
        get => _menu;
        set
        {
            if (_disposed) return;
            _menu = value;
            _menuBuilder.SetModel(value, RebuildMenu);
        }
    }

    public override bool IsVisible
    {
        get => _visible;
        set
        {
            if (_disposed) return;
            if (_visible == value) return;
            _visible = value;
            if (_statusItem == IntPtr.Zero) return;
            // setVisible: 在支持的 macOS 上直接切换；旧系统（没有该属性）保持原状
            if (SendByte(_statusItem, Sel("respondsToSelector:"), Sel("setVisible:")) != 0)
                SendBool(_statusItem, Sel("setVisible:"), value ? (byte)1 : (byte)0);
        }
    }

    protected override void OnContextRequestedHandlersChanged() => RebuildMenu();

    void RebuildMenu()
    {
        if (_disposed || _statusItem == IntPtr.Zero) return;
        var pool = objc_autoreleasePoolPush();
        try
        {
            if (_popupMenu != IntPtr.Zero)
            {
                Release(_popupMenu);
                _popupMenu = IntPtr.Zero;
            }

            if (_menu is null)
            {
                _menuBuilder.BeginBuild();
                Send(_statusItem, Sel("setMenu:"), IntPtr.Zero);
                if (_button != IntPtr.Zero && _clickTarget != IntPtr.Zero)
                {
                    SendVoidULong(_button, Sel("sendActionOn:"), HasContextRequestedHandlers
                        ? NSEventMaskLeftMouseUp | NSEventMaskRightMouseUp
                        : NSEventMaskLeftMouseUp);
                    Send(_button, Sel("setTarget:"), _clickTarget);
                    Send(_button, Sel("setAction:"), Sel(ClickSelector));
                }
                return;
            }

            if (_clickBehavior == TrayIconClickBehavior.ClickOpensActionRightClickOpensMenu)
            {
                // 分离左右键：不绑定 statusItem.menu，改由按钮拦截左键（Clicked）与右键（popUpStatusItemMenu:）
                Send(_statusItem, Sel("setMenu:"), IntPtr.Zero);
                _popupMenu = _menuBuilder.BuildPlainMenu();
                if (_button != IntPtr.Zero && _clickTarget != IntPtr.Zero)
                {
                    SendVoidULong(_button, Sel("sendActionOn:"), NSEventMaskLeftMouseUp | NSEventMaskRightMouseUp);
                    Send(_button, Sel("setTarget:"), _clickTarget);
                    Send(_button, Sel("setAction:"), Sel(ClickSelector));
                }
                return;
            }

            // 有菜单且采用默认/点击弹菜单策略时，由状态栏自己处理点击，去掉 click 动作避免重复
            if (_button != IntPtr.Zero)
            {
                Send(_button, Sel("setAction:"), IntPtr.Zero);
                Send(_button, Sel("setTarget:"), IntPtr.Zero);
            }
            var menu = _menuBuilder.BuildPlainMenu();
            Send(_statusItem, Sel("setMenu:"), menu);
            Release(menu);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    bool HandleClick(IntPtr selector, IntPtr sender)
    {
        if (selector != Sel(ClickSelector)) return false;
        if (_popupMenu != IntPtr.Zero && _statusItem != IntPtr.Zero)
        {
            if (IsSecondaryClick())
            {
                SendVoid(_statusItem, Sel("popUpStatusItemMenu:"), _popupMenu);
                return true;
            }
        }
        else if (_menu is null && HasContextRequestedHandlers && IsSecondaryClick())
        {
            OnContextRequested();
            return true;
        }
        OnClicked();
        return true;
    }

    /// <summary>当前事件是右键抬起，或按住 Control 的点击。</summary>
    static bool IsSecondaryClick()
    {
        var app = Send(Class("NSApplication"), Sel("sharedApplication"));
        var ev = app != IntPtr.Zero ? Send(app, Sel("currentEvent")) : IntPtr.Zero;
        if (ev == IntPtr.Zero) return false;
        ulong type = SendULong(ev, Sel("type"));
        ulong modifiers = SendULong(ev, Sel("modifierFlags"));
        return type == NSEventTypeRightMouseUp || (modifiers & NSEventModifierFlagControl) != 0;
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_button != IntPtr.Zero)
        {
            Send(_button, Sel("setAction:"), IntPtr.Zero);
            Send(_button, Sel("setTarget:"), IntPtr.Zero);
        }
        if (_popupMenu != IntPtr.Zero)
        {
            Release(_popupMenu);
            _popupMenu = IntPtr.Zero;
        }
        if (_statusItem != IntPtr.Zero && _statusBar != IntPtr.Zero)
            Send(_statusBar, Sel("removeStatusItem:"), _statusItem);
        if (_clickTarget != IntPtr.Zero) MacNativeTargets.Unregister(_clickTarget);
        _menuBuilder.Dispose();
        if (_clickTarget != IntPtr.Zero) Release(_clickTarget);
        if (_statusItem != IntPtr.Zero) Release(_statusItem);
    }
}
