using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.Win32.Interop;

namespace AwAUI.Win32;

/// <summary>
/// Windows 全局快捷键服务（<c>RegisterHotKey</c> / <c>WM_HOTKEY</c>，design/59，D95）。
/// </summary>
internal sealed class Win32GlobalHotKeyService : GlobalHotKeyService
{
    readonly Win32Platform _platform;
    readonly Dictionary<int, Action> _callbacks = new();
    int _nextId = 1;
    bool _disposed;

    internal Win32GlobalHotKeyService(Win32Platform platform) => _platform = platform;

    public override bool IsSupported => !_disposed && _platform.MessageWindow != IntPtr.Zero;

    public override GlobalHotKeyRegistration? Register(GlobalHotKeyGesture gesture, Action callback)
    {
        if (callback is null) throw new ArgumentNullException(nameof(callback));
        if (_disposed || _platform.MessageWindow == IntPtr.Zero) return null;

        uint vk = Win32HotKeyLogic.MapVirtualKey(gesture.Key);
        if (vk == 0) return null;
        uint mods = Win32HotKeyLogic.MapModifiers(gesture.Modifiers);

        int id = _nextId++;
        if (User32.RegisterHotKey(_platform.MessageWindow, id, mods, vk) == 0)
            return null;

        _callbacks[id] = callback;
        return new Registration(this, id, gesture);
    }

    internal void HandleHotKey(int id)
    {
        if (_disposed) return;
        if (_callbacks.TryGetValue(id, out var cb))
            cb();
    }

    void Unregister(int id)
    {
        if (!_callbacks.Remove(id)) return;
        if (_platform.MessageWindow != IntPtr.Zero)
            _ = User32.UnregisterHotKey(_platform.MessageWindow, id);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_platform.MessageWindow != IntPtr.Zero)
        {
            foreach (int id in _callbacks.Keys)
                _ = User32.UnregisterHotKey(_platform.MessageWindow, id);
        }
        _callbacks.Clear();
    }

    sealed class Registration : GlobalHotKeyRegistration
    {
        readonly Win32GlobalHotKeyService _owner;
        readonly int _id;
        bool _disposed;

        public Registration(Win32GlobalHotKeyService owner, int id, GlobalHotKeyGesture gesture) : base(gesture)
        {
            _owner = owner;
            _id = id;
        }

        public override bool IsDisposed => _disposed;

        public override void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _owner.Unregister(_id);
        }
    }
}
