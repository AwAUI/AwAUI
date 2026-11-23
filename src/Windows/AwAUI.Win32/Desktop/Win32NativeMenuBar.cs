using System;
using AwAUI.Platform;
using AwAUI.Win32.Interop;

namespace AwAUI.Win32;

/// <summary>
/// 窗口级原生菜单栏（design/04「原生菜单」）：把 <see cref="NativeMenu"/> 构造成窗口菜单（SetMenu），
/// 模型变化（<see cref="NativeMenu.Changed"/>）时重建；WM_COMMAND 由窗口过程转给 <see cref="HandleCommand"/>。
/// 所有菜单操作都在 UI 线程执行。
/// </summary>
internal sealed class Win32NativeMenuBar : NativeMenuBar, IDisposable
{
    readonly Win32Window _window;
    Win32MenuBuilder _builder = new();
    NativeMenu? _menu;
    bool _disposed;

    internal Win32NativeMenuBar(Win32Window window) => _window = window;

    public override NativeMenu? Menu
    {
        get => _menu;
        set
        {
            if (_disposed) return;
            if (_window.Platform.Dispatcher.CheckAccess()) SetMenu(value);
            else _window.Platform.Dispatcher.Post(() => SetMenu(value));
        }
    }

    /// <summary>当前是否真的挂了一个菜单栏（供 WM_SYSCHAR 决定是否交给系统处理助记符）。</summary>
    internal bool HasMenu => !_disposed && _menu is not null && _builder.Root != IntPtr.Zero;

    void SetMenu(NativeMenu? menu)
    {
        if (_disposed) return;
        if (!ReferenceEquals(_menu, menu))
        {
            if (_menu is not null) _menu.Changed -= OnMenuChanged;
            _menu = menu;
            if (_menu is not null) _menu.Changed += OnMenuChanged;
        }
        Rebuild();
    }

    void OnMenuChanged()
    {
        if (_disposed) return;
        if (_window.Platform.Dispatcher.CheckAccess()) Rebuild();
        else _window.Platform.Dispatcher.Post(Rebuild);
    }

    void Rebuild()
    {
        var hwnd = _window.Handle;
        if (_disposed || hwnd == IntPtr.Zero) return;
        var builder = new Win32MenuBuilder();
        bool built = _menu is not null && builder.Build(_menu, popup: false);
        User32.SetMenu(hwnd, built ? builder.Root : IntPtr.Zero);
        User32.DrawMenuBar(hwnd);
        var old = _builder;
        _builder = builder;
        old.Destroy();
    }

    /// <summary>WM_COMMAND 的 LOWORD；属于本菜单时触发点击并返回 true。</summary>
    internal bool HandleCommand(int id)
    {
        if (_disposed) return false;
        if (!_builder.TryGetItem(id, out var item)) return false;
        item.RaiseClick();
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_menu is not null)
        {
            _menu.Changed -= OnMenuChanged;
            _menu = null;
        }
        var hwnd = _window.Handle;
        if (hwnd != IntPtr.Zero) User32.SetMenu(hwnd, IntPtr.Zero);
        _builder.Destroy();
    }
}
