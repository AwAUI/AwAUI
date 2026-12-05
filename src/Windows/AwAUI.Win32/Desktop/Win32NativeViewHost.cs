using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// Win32 原生子视图的纯几何换算（不依赖 user32/gdi32，可在任意平台上单元测试）：
/// 把逻辑像素的 Bounds / ClipRect 按 DPI 缩放换算为外层裁剪容器 HWND 与内层原生 HWND 的物理像素坐标。
/// </summary>
public static class Win32NativeViewLayoutMath
{
    public readonly struct PixelRect32 : IEquatable<PixelRect32>
    {
        public PixelRect32(int x, int y, int width, int height)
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

        public bool Equals(PixelRect32 other) => X == other.X && Y == other.Y && Width == other.Width && Height == other.Height;
        public override bool Equals(object? obj) => obj is PixelRect32 other && Equals(other);
        public override int GetHashCode() => unchecked((((X * 397) ^ Y) * 397 ^ Width) * 397 ^ Height);
    }

    public readonly struct Frames : IEquatable<Frames>
    {
        public Frames(PixelRect32 clipContainer, PixelRect32 childInClip, int cornerRadiusPx, bool isVisible)
        {
            ClipContainer = clipContainer;
            ChildInClip = childInClip;
            CornerRadiusPx = cornerRadiusPx;
            IsVisible = isVisible;
        }

        public PixelRect32 ClipContainer { get; }
        public PixelRect32 ChildInClip { get; }
        public int CornerRadiusPx { get; }
        public bool IsVisible { get; }

        public bool Equals(Frames other) =>
            ClipContainer.Equals(other.ClipContainer)
            && ChildInClip.Equals(other.ChildInClip)
            && CornerRadiusPx == other.CornerRadiusPx
            && IsVisible == other.IsVisible;

        public override bool Equals(object? obj) => obj is Frames other && Equals(other);
        public override int GetHashCode() => unchecked((ClipContainer.GetHashCode() * 397) ^ ChildInClip.GetHashCode());
    }

    public static Frames Compute(in NativeViewLayout layout)
    {
        if (!layout.IsVisible || layout.Bounds.IsEmpty || layout.ClipRect.IsEmpty)
            return new Frames(default, default, 0, isVisible: false);

        double scale = layout.RenderScale > 0 ? layout.RenderScale : 1.0;
        int clipLeft = (int)Math.Round(layout.ClipRect.Left * scale);
        int clipTop = (int)Math.Round(layout.ClipRect.Top * scale);
        int clipRight = (int)Math.Round(layout.ClipRect.Right * scale);
        int clipBottom = (int)Math.Round(layout.ClipRect.Bottom * scale);
        int clipW = Math.Max(0, clipRight - clipLeft);
        int clipH = Math.Max(0, clipBottom - clipTop);
        if (clipW <= 0 || clipH <= 0)
            return new Frames(default, default, 0, isVisible: false);

        int boundsLeft = (int)Math.Round(layout.Bounds.Left * scale);
        int boundsTop = (int)Math.Round(layout.Bounds.Top * scale);
        int boundsRight = (int)Math.Round(layout.Bounds.Right * scale);
        int boundsBottom = (int)Math.Round(layout.Bounds.Bottom * scale);
        int boundsW = Math.Max(0, boundsRight - boundsLeft);
        int boundsH = Math.Max(0, boundsBottom - boundsTop);

        var r = layout.ClipRadius;
        float maxRadius = Math.Max(Math.Max(r.TopLeft, r.TopRight), Math.Max(r.BottomRight, r.BottomLeft));
        int radiusPx = maxRadius > 0 ? Math.Max(0, (int)Math.Round(maxRadius * scale)) : 0;

        return new Frames(
            new PixelRect32(clipLeft, clipTop, clipW, clipH),
            new PixelRect32(boundsLeft - clipLeft, boundsTop - clipTop, boundsW, boundsH),
            radiusPx,
            isVisible: true);
    }
}

/// <summary>
/// Win32 窗口级原生子视图宿主管理器（design/31 §4.1）：
/// 在主 <c>HWND</c>（已开启 <c>WS_CLIPCHILDREN</c>）下为每个原生子视图创建外层裁剪容器 <c>HWND</c>，
/// 并用 <c>BeginDeferWindowPos / DeferWindowPos / EndDeferWindowPos</c> 在单帧内原子同步。
/// </summary>
internal sealed unsafe class Win32NativeViewHostManager : NativeViewHostManager
{
    readonly Win32Window _window;
    readonly List<Win32NativeViewSlot> _slots = new();
    IntPtr _hdwp;

    internal Win32NativeViewHostManager(Win32Window window) => _window = window;

    internal Win32Window Window => _window;

    public override NativeViewSlot Attach(NativeViewHandle handle)
    {
        if (handle.Handle == IntPtr.Zero)
            throw new ArgumentException("Win32 NativeViewHandle must specify a non-zero HWND.", nameof(handle));

        IntPtr parentHwnd = _window.Handle;
        IntPtr clipHwnd;
        fixed (char* cls = "STATIC")
        fixed (char* empty = "")
        {
            clipHwnd = User32.CreateWindowExW(
                0,
                cls,
                empty,
                WS_CHILD | WS_CLIPSIBLINGS | WS_CLIPCHILDREN,
                0, 0, 0, 0,
                parentHwnd,
                IntPtr.Zero,
                _window.Platform.Instance,
                IntPtr.Zero);
        }

        if (clipHwnd == IntPtr.Zero)
            throw new InvalidOperationException("Failed to create Win32 native view clip container HWND.");

        User32.SetParent(handle.Handle, clipHwnd);
        var slot = new Win32NativeViewSlot(this, handle, clipHwnd);
        _slots.Add(slot);
        return slot;
    }

    public override void BeginLayoutTransaction()
    {
        if (_slots.Count == 0 || _hdwp != IntPtr.Zero) return;
        // 仅批量提交同一父窗口下的外层裁剪容器 _clipHwnd（Win32 DeferWindowPos 要求同父窗口）
        _hdwp = User32.BeginDeferWindowPos(Math.Max(1, _slots.Count));
    }

    public override void EndLayoutTransaction()
    {
        if (_hdwp == IntPtr.Zero) return;
        IntPtr hdwp = _hdwp;
        _hdwp = IntPtr.Zero;
        User32.EndDeferWindowPos(hdwp);
    }

    internal void PositionWindow(IntPtr hwnd, int x, int y, int w, int h, uint flags)
    {
        if (_hdwp != IntPtr.Zero)
        {
            IntPtr next = User32.DeferWindowPos(_hdwp, hwnd, IntPtr.Zero, x, y, w, h, flags);
            if (next != IntPtr.Zero)
            {
                _hdwp = next;
                return;
            }
            _hdwp = IntPtr.Zero;
        }
        User32.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, flags);
    }

    internal void Remove(Win32NativeViewSlot slot) => _slots.Remove(slot);

    internal void DisposeAll()
    {
        EndLayoutTransaction();
        for (int i = _slots.Count - 1; i >= 0; i--) _slots[i].Dispose();
        _slots.Clear();
    }
}

internal sealed class Win32NativeViewSlot : NativeViewSlot
{
    readonly Win32NativeViewHostManager _owner;
    IntPtr _clipHwnd;
    int _lastRadiusPx;
    int _lastClipW;
    int _lastClipH;
    bool _disposed;

    internal Win32NativeViewSlot(Win32NativeViewHostManager owner, NativeViewHandle handle, IntPtr clipHwnd)
    {
        _owner = owner;
        Handle = handle;
        _clipHwnd = clipHwnd;
    }

    public override NativeViewHandle Handle { get; }

    public override void UpdateLayout(in NativeViewLayout layout)
    {
        if (_disposed || _clipHwnd == IntPtr.Zero) return;
        var frames = Win32NativeViewLayoutMath.Compute(in layout);
        if (!frames.IsVisible)
        {
            _owner.PositionWindow(_clipHwnd, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_HIDEWINDOW);
            return;
        }

        _owner.PositionWindow(
            _clipHwnd,
            frames.ClipContainer.X,
            frames.ClipContainer.Y,
            frames.ClipContainer.Width,
            frames.ClipContainer.Height,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);

        // 内层原生子 HWND 隶属于 _clipHwnd（与主窗口父级不同），直接通过 SetWindowPos 更新，避免破坏主窗口的 HDWP 批处理
        User32.SetWindowPos(
            Handle.Handle,
            IntPtr.Zero,
            frames.ChildInClip.X,
            frames.ChildInClip.Y,
            frames.ChildInClip.Width,
            frames.ChildInClip.Height,
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);

        if (frames.CornerRadiusPx != _lastRadiusPx
            || (frames.CornerRadiusPx > 0 && (frames.ClipContainer.Width != _lastClipW || frames.ClipContainer.Height != _lastClipH)))
        {
            _lastRadiusPx = frames.CornerRadiusPx;
            _lastClipW = frames.ClipContainer.Width;
            _lastClipH = frames.ClipContainer.Height;
            IntPtr hrgn = frames.CornerRadiusPx > 0
                ? Gdi32.CreateRoundRectRgn(0, 0, frames.ClipContainer.Width + 1, frames.ClipContainer.Height + 1,
                    frames.CornerRadiusPx * 2, frames.CornerRadiusPx * 2)
                : IntPtr.Zero;
            if (User32.SetWindowRgn(_clipHwnd, hrgn, 1) == 0 && hrgn != IntPtr.Zero)
                Gdi32.DeleteObject(hrgn);
        }
    }

    public override void Focus()
    {
        if (!_disposed && Handle.Handle != IntPtr.Zero)
            User32.SetFocus(Handle.Handle);
    }

    public override void Blur()
    {
        if (!_disposed && _owner.Window.Handle != IntPtr.Zero)
            User32.SetFocus(_owner.Window.Handle);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner.Remove(this);
        if (Handle.Handle != IntPtr.Zero)
            User32.SetParent(Handle.Handle, HWND_MESSAGE);
        if (_clipHwnd != IntPtr.Zero)
        {
            User32.DestroyWindow(_clipHwnd);
            _clipHwnd = IntPtr.Zero;
        }
    }
}
