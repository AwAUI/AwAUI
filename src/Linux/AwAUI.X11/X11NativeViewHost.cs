using System;
using System.Collections.Generic;
using AwAUI.Platform;
using static AwAUI.X11.Interop.Xlib;

namespace AwAUI.X11;

/// <summary>
/// X11 原生子视图的纯几何换算（不依赖 libX11，可在任意平台上单元测试）：
/// 将逻辑像素按 DPI 缩放换算为外层裁剪子 XWindow 与内层子 XWindow 的设备像素坐标。
/// </summary>
public static class X11NativeViewLayoutMath
{
    public readonly struct X11Rect : IEquatable<X11Rect>
    {
        public X11Rect(int x, int y, int width, int height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }

        public bool Equals(X11Rect other) => X == other.X && Y == other.Y && Width == other.Width && Height == other.Height;
        public override bool Equals(object? obj) => obj is X11Rect other && Equals(other);
        public override int GetHashCode() => unchecked((((X * 397) ^ Y) * 397 ^ Width) * 397 ^ Height);
    }

    public readonly struct Frames : IEquatable<Frames>
    {
        public Frames(X11Rect clipWindow, X11Rect childWindow, bool isVisible)
        {
            ClipWindow = clipWindow;
            ChildWindow = childWindow;
            IsVisible = isVisible;
        }

        public X11Rect ClipWindow { get; }
        public X11Rect ChildWindow { get; }
        public bool IsVisible { get; }

        public bool Equals(Frames other) =>
            ClipWindow.Equals(other.ClipWindow) && ChildWindow.Equals(other.ChildWindow) && IsVisible == other.IsVisible;
        public override bool Equals(object? obj) => obj is Frames other && Equals(other);
        public override int GetHashCode() => unchecked((ClipWindow.GetHashCode() * 397) ^ ChildWindow.GetHashCode());
    }

    public static Frames Compute(in NativeViewLayout layout)
    {
        if (!layout.IsVisible || layout.Bounds.IsEmpty || layout.ClipRect.IsEmpty)
            return new Frames(default, default, isVisible: false);

        double scale = layout.RenderScale > 0 ? layout.RenderScale : 1.0;
        int clipX = (int)Math.Round(layout.ClipRect.Left * scale);
        int clipY = (int)Math.Round(layout.ClipRect.Top * scale);
        int clipW = Math.Max(0, (int)Math.Round(layout.ClipRect.Right * scale) - clipX);
        int clipH = Math.Max(0, (int)Math.Round(layout.ClipRect.Bottom * scale) - clipY);
        if (clipW <= 0 || clipH <= 0)
            return new Frames(default, default, isVisible: false);

        int boundsX = (int)Math.Round(layout.Bounds.Left * scale);
        int boundsY = (int)Math.Round(layout.Bounds.Top * scale);
        int boundsW = Math.Max(1, (int)Math.Round(layout.Bounds.Right * scale) - boundsX);
        int boundsH = Math.Max(1, (int)Math.Round(layout.Bounds.Bottom * scale) - boundsY);

        return new Frames(
            new X11Rect(clipX, clipY, clipW, clipH),
            new X11Rect(boundsX - clipX, boundsY - clipY, boundsW, boundsH),
            isVisible: true);
    }
}

/// <summary>
/// X11 窗口级原生子视图宿主管理器（design/31 §4.3）：
/// 在主 XWindow 下创建裁剪子窗口并通过 <c>XReparentWindow</c> 挂接目标 X11 窗口，
/// 在布局事务结束时统一 <c>XFlush</c>。
/// </summary>
internal sealed class X11NativeViewHostManager : NativeViewHostManager
{
    readonly X11Window _window;
    readonly List<X11NativeViewSlot> _slots = new();
    bool _inTransaction;

    internal X11NativeViewHostManager(X11Window window) => _window = window;

    internal X11Window Window => _window;

    public override NativeViewSlot Attach(NativeViewHandle handle)
    {
        ulong childXid = (ulong)handle.Handle.ToInt64();
        if (childXid == 0)
            throw new ArgumentException("X11 NativeViewHandle must specify a non-zero X11 Window ID.", nameof(handle));

        IntPtr dpy = _window.DisplayHandle;
        ulong parentXid = _window.WindowHandle;
        ulong clipXid = XCreateSimpleWindow(dpy, parentXid, 0, 0, 1, 1, 0, 0, 0);
        XReparentWindow(dpy, childXid, clipXid, 0, 0);
        XMapWindow(dpy, childXid);
        XFlush(dpy);

        var slot = new X11NativeViewSlot(this, handle, clipXid, childXid);
        _slots.Add(slot);
        return slot;
    }

    public override void BeginLayoutTransaction() => _inTransaction = true;

    public override void EndLayoutTransaction()
    {
        if (!_inTransaction) return;
        _inTransaction = false;
        if (!_window.IsClosed) XFlush(_window.DisplayHandle);
    }

    internal void FlushIfImmediate()
    {
        if (!_inTransaction && !_window.IsClosed) XFlush(_window.DisplayHandle);
    }

    internal void Remove(X11NativeViewSlot slot) => _slots.Remove(slot);

    internal void DisposeAll()
    {
        for (int i = _slots.Count - 1; i >= 0; i--) _slots[i].Dispose();
        _slots.Clear();
    }
}

internal sealed class X11NativeViewSlot : NativeViewSlot
{
    const int RevertToParent = 2;

    readonly X11NativeViewHostManager _owner;
    ulong _clipXid;
    readonly ulong _childXid;
    bool _mapped;
    bool _disposed;

    internal X11NativeViewSlot(X11NativeViewHostManager owner, NativeViewHandle handle, ulong clipXid, ulong childXid)
    {
        _owner = owner;
        Handle = handle;
        _clipXid = clipXid;
        _childXid = childXid;
    }

    public override NativeViewHandle Handle { get; }

    public override void UpdateLayout(in NativeViewLayout layout)
    {
        if (_disposed || _clipXid == 0 || _owner.Window.IsClosed) return;
        IntPtr dpy = _owner.Window.DisplayHandle;
        var frames = X11NativeViewLayoutMath.Compute(in layout);
        if (!frames.IsVisible)
        {
            if (_mapped)
            {
                XUnmapWindow(dpy, _clipXid);
                _mapped = false;
                _owner.FlushIfImmediate();
            }
            return;
        }

        XMoveResizeWindow(dpy, _clipXid, frames.ClipWindow.X, frames.ClipWindow.Y, (uint)frames.ClipWindow.Width, (uint)frames.ClipWindow.Height);
        XMoveResizeWindow(dpy, _childXid, frames.ChildWindow.X, frames.ChildWindow.Y, (uint)frames.ChildWindow.Width, (uint)frames.ChildWindow.Height);
        if (!_mapped)
        {
            XMapWindow(dpy, _clipXid);
            _mapped = true;
        }
        XRaiseWindow(dpy, _clipXid);
        _owner.FlushIfImmediate();
    }

    public override void Focus()
    {
        if (_disposed || _owner.Window.IsClosed) return;
        XSetInputFocus(_owner.Window.DisplayHandle, _childXid, RevertToParent, 0);
        XFlush(_owner.Window.DisplayHandle);
    }

    public override void Blur()
    {
        if (_disposed || _owner.Window.IsClosed) return;
        XSetInputFocus(_owner.Window.DisplayHandle, _owner.Window.WindowHandle, RevertToParent, 0);
        XFlush(_owner.Window.DisplayHandle);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner.Remove(this);
        if (_clipXid != 0 && !_owner.Window.IsClosed)
        {
            IntPtr dpy = _owner.Window.DisplayHandle;
            XUnmapWindow(dpy, _childXid);
            XUnmapWindow(dpy, _clipXid);
            XReparentWindow(dpy, _childXid, _owner.Window.HostPlatform.Root, 0, 0);
            XDestroyWindow(dpy, _clipXid);
            XFlush(dpy);
        }
        _clipXid = 0;
    }
}
