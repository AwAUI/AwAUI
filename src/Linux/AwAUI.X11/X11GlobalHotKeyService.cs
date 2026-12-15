using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.X11.Interop;
using static AwAUI.X11.Interop.Xlib;

namespace AwAUI.X11;

/// <summary>
/// X11 全局快捷键服务（design/59，D95）：在根窗口上 <c>XGrabKey</c> 被动抓取，
/// 每个组合同时抓取 <c>0</c> / <c>LockMask</c> / <c>Mod2Mask</c> / <c>LockMask|Mod2Mask</c> 四个变体以忽略 CapsLock / NumLock。
/// 抓取后的 KeyPress 由 X 服务器送到根窗口，平台消息循环交给 <see cref="HandleKeyEvent"/>，回调因此总在 UI 线程上执行。
/// 其他客户端已占用同一组合时服务器回 BadAccess：用 <see cref="XErrors"/> 捕获区段 + XSync 同步探测，<see cref="Register"/> 返回 null。
/// 注册与注销只能在平台线程上调用（Xlib 错误捕获区段是进程级状态）；注销句柄可从任意线程 Dispose（转发到平台线程）。
/// </summary>
internal sealed unsafe class X11GlobalHotKeyService : GlobalHotKeyService
{
    readonly X11Platform _platform;
    readonly X11HotKeyTable<Grab> _table = new();
    readonly List<Grab> _grabs = new();
    bool _disposed;

    internal X11GlobalHotKeyService(X11Platform platform) => _platform = platform;

    public override bool IsSupported => !_disposed && _platform.Display != IntPtr.Zero;

    public override GlobalHotKeyRegistration? Register(GlobalHotKeyGesture gesture, Action callback)
    {
        if (callback is null) throw new ArgumentNullException(nameof(callback));
        if (_disposed || _platform.Display == IntPtr.Zero) return null;
        _platform.Dispatcher.VerifyAccess();

        uint keycode = ResolveKeycode(gesture.Key);
        if (keycode == 0) return null;
        uint modifiers = X11HotKeyLogic.MapModifiers(gesture.Modifiers);
        if (_table.Contains(keycode, modifiers)) return null; // 进程内重复注册：与 Win32 / macOS 一致返回 null

        if (!TryGrab(keycode, modifiers)) return null;

        var grab = new Grab(this, gesture, keycode, modifiers, callback);
        _table.TryAdd(keycode, modifiers, grab);
        _grabs.Add(grab);
        return grab;
    }

    /// <summary>
    /// 根窗口上的 KeyPress / KeyRelease（被动抓取激活后送达）。属于已注册快捷键时触发回调并返回 true（事件已消费）。
    /// </summary>
    internal bool HandleKeyEvent(XEvent* ev)
    {
        if (_disposed || _table.Count == 0) return false;
        uint keycode = ev->xkey.keycode;
        if (ev->type == KeyRelease) return _table.OnKeyRelease(keycode);
        if (ev->type != KeyPress) return false;
        var grab = _table.OnKeyPress(keycode, ev->xkey.state);
        if (grab is null)
            return _table.Contains(keycode, ev->xkey.state); // 自动重复：吞掉，不再触发
        grab.Invoke();
        return true;
    }

    /// <summary>键盘映射变化（MappingNotify）：keysym 对应的 keycode 可能改变，按新映射重新抓取。</summary>
    internal void OnKeyboardMappingChanged()
    {
        if (_disposed || _grabs.Count == 0 || _platform.Display == IntPtr.Zero) return;
        foreach (var grab in _grabs.ToArray())
        {
            uint keycode = ResolveKeycode(grab.Gesture.Key);
            if (keycode == grab.Keycode) continue;
            Ungrab(grab.Keycode, grab.Modifiers);
            _table.Remove(grab.Keycode, grab.Modifiers);
            grab.Keycode = 0;
            if (keycode == 0 || _table.Contains(keycode, grab.Modifiers) || !TryGrab(keycode, grab.Modifiers)) continue; // 新映射下无法抓取：句柄保留但不再触发
            grab.Keycode = keycode;
            _table.TryAdd(keycode, grab.Modifiers, grab);
        }
    }

    uint ResolveKeycode(PhysicalKey key)
    {
        uint keycode = 0;
        if (X11HotKeyLogic.TryMapKeysym(key, out ulong keysym))
        {
            try { keycode = XKeysymToKeycode(_platform.Display, keysym); }
            catch (EntryPointNotFoundException) { keycode = 0; }
        }
        if (keycode == 0 && X11HotKeyLogic.TryGetEvdevKeycode(key, out uint evdev)) keycode = evdev;
        return keycode;
    }

    bool TryGrab(uint keycode, uint modifiers)
    {
        var display = _platform.Display;
        ulong root = _platform.Root;
        XErrors.Trap();
        for (int i = 0; i < X11HotKeyLogic.LockVariants.Length; i++)
            XGrabKey(display, (int)keycode, modifiers | X11HotKeyLogic.LockVariants[i], root, 0, GrabModeAsync, GrabModeAsync);
        XSync(display, 0);
        int error = XErrors.Untrap();
        if (error == 0) return true;
        // 任一变体失败（通常是 BadAccess：其他程序已占用）：撤销本客户端已成功的变体，不留半套抓取
        Ungrab(keycode, modifiers);
        return false;
    }

    void Ungrab(uint keycode, uint modifiers)
    {
        var display = _platform.Display;
        if (display == IntPtr.Zero || keycode == 0) return;
        XErrors.Trap();
        for (int i = 0; i < X11HotKeyLogic.LockVariants.Length; i++)
            XUngrabKey(display, (int)keycode, modifiers | X11HotKeyLogic.LockVariants[i], _platform.Root);
        XSync(display, 0);
        XErrors.Untrap();
    }

    void Unregister(Grab grab)
    {
        if (!_grabs.Remove(grab)) return;
        if (grab.Keycode != 0)
        {
            _table.Remove(grab.Keycode, grab.Modifiers);
            if (!_disposed) Ungrab(grab.Keycode, grab.Modifiers);
        }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        if (_platform.Display != IntPtr.Zero)
        {
            foreach (var grab in _grabs)
                if (grab.Keycode != 0) Ungrab(grab.Keycode, grab.Modifiers);
        }
        _disposed = true;
        foreach (var grab in _grabs) grab.MarkDisposed();
        _grabs.Clear();
        _table.Clear();
    }

    sealed class Grab : GlobalHotKeyRegistration
    {
        readonly X11GlobalHotKeyService _owner;
        readonly Action _callback;
        bool _disposed;

        public Grab(X11GlobalHotKeyService owner, GlobalHotKeyGesture gesture, uint keycode, uint modifiers, Action callback)
            : base(gesture)
        {
            _owner = owner;
            Keycode = keycode;
            Modifiers = modifiers;
            _callback = callback;
        }

        /// <summary>当前抓取的 keycode；键盘映射变化后无法重新抓取时为 0。</summary>
        public uint Keycode { get; set; }

        public uint Modifiers { get; }

        public override bool IsDisposed => _disposed;

        public void Invoke()
        {
            if (!_disposed) _callback();
        }

        public void MarkDisposed() => _disposed = true;

        public override void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            var dispatcher = _owner._platform.Dispatcher;
            if (dispatcher.CheckAccess()) _owner.Unregister(this);
            else dispatcher.Post(() => _owner.Unregister(this));
        }
    }
}
