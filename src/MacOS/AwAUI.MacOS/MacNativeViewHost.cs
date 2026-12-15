using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.MacOS.Interop;
using static AwAUI.MacOS.Interop.ObjC;

namespace AwAUI.MacOS;

/// <summary>
/// macOS 原生子视图的纯几何换算（不依赖 AppKit，可在任意平台上单元测试）：
/// 把 AwAUI 左上角逻辑像素（Bounds / ClipRect）换算为 AppKit 非翻转坐标系（左下角原点）的外层裁剪框与内层偏移框。
/// </summary>
public static class MacNativeViewLayoutMath
{
    public readonly struct Frames : IEquatable<Frames>
    {
        public Frames(Rect clipFrame, Rect childFrame, float cornerRadius, bool isVisible)
        {
            ClipFrame = clipFrame;
            ChildFrame = childFrame;
            CornerRadius = cornerRadius;
            IsVisible = isVisible;
        }

        /// <summary>外层裁剪 NSView 在根内容视图（AppKit 左下角坐标系）中的 frame。</summary>
        public Rect ClipFrame { get; }

        /// <summary>内层原生子视图在外层裁剪 NSView 局部坐标系（左下角原点）中的 frame。</summary>
        public Rect ChildFrame { get; }

        /// <summary>近似统一圆角半径（CALayer.cornerRadius）。</summary>
        public float CornerRadius { get; }

        public bool IsVisible { get; }

        public bool Equals(Frames other) =>
            ClipFrame.Equals(other.ClipFrame)
            && ChildFrame.Equals(other.ChildFrame)
            && CornerRadius.Equals(other.CornerRadius)
            && IsVisible == other.IsVisible;

        public override bool Equals(object? obj) => obj is Frames other && Equals(other);

        public override int GetHashCode() =>
            unchecked((ClipFrame.GetHashCode() * 397) ^ ChildFrame.GetHashCode());
    }

    public static Frames Compute(in NativeViewLayout layout, Size clientSize)
    {
        if (!layout.IsVisible || layout.Bounds.IsEmpty || layout.ClipRect.IsEmpty)
            return new Frames(Rect.Empty, Rect.Empty, 0f, isVisible: false);

        float clientHeight = clientSize.Height;
        var clip = layout.ClipRect;
        var bounds = layout.Bounds;

        var clipFrame = new Rect(
            clip.X,
            clientHeight - clip.Bottom,
            clip.Width,
            clip.Height);

        var childFrame = new Rect(
            bounds.X - clip.X,
            clip.Bottom - bounds.Bottom,
            bounds.Width,
            bounds.Height);

        var r = layout.ClipRadius;
        float radius = Math.Max(Math.Max(r.TopLeft, r.TopRight), Math.Max(r.BottomRight, r.BottomLeft));
        return new Frames(clipFrame, childFrame, radius, isVisible: true);
    }
}

/// <summary>
/// macOS 窗口级原生子视图宿主管理器（design/31 §4.2）：
/// 每个原生子视图包裹在独立裁剪 <c>NSView</c>（<c>wantsLayer=YES</c>、<c>masksToBounds=YES</c>）中，
/// 挂在 <see cref="MacWindow"/> 根内容视图之上（位于 <c>CAMetalLayer</c> 子层上方），并经 <c>CATransaction</c> 批量提交。
/// </summary>
internal sealed class MacNativeViewHostManager : NativeViewHostManager
{
    readonly MacWindow _window;
    readonly List<MacNativeViewSlot> _slots = new();
    bool _inTransaction;

    internal MacNativeViewHostManager(MacWindow window) => _window = window;

    internal MacWindow Window => _window;

    public override NativeViewSlot Attach(NativeViewHandle handle)
    {
        if (handle.Handle == IntPtr.Zero)
            throw new ArgumentException("macOS NativeViewHandle must specify a non-zero NSView pointer.", nameof(handle));

        IntPtr rootView = _window.ViewHandle;
        IntPtr clipView = Send(Send(Class("NSView"), Sel("alloc")), Sel("initWithFrame:"), new NSRect(0, 0, 0, 0));
        SendBool(clipView, Sel("setWantsLayer:"), 1);
        IntPtr layer = Send(clipView, Sel("layer"));
        if (layer != IntPtr.Zero) SendBool(layer, Sel("setMasksToBounds:"), 1);
        SendBool(clipView, Sel("setHidden:"), 1);

        SendVoid(clipView, Sel("addSubview:"), handle.Handle);
        if (rootView != IntPtr.Zero) SendVoid(rootView, Sel("addSubview:"), clipView);

        var slot = new MacNativeViewSlot(this, handle, clipView);
        _slots.Add(slot);
        return slot;
    }

    public override void BeginLayoutTransaction()
    {
        if (_inTransaction) return;
        _inTransaction = true;
        IntPtr caTx = TryClass("CATransaction");
        if (caTx != IntPtr.Zero)
        {
            Send(caTx, Sel("begin"));
            SendBool(caTx, Sel("setDisableActions:"), 1);
        }
    }

    public override void EndLayoutTransaction()
    {
        if (!_inTransaction) return;
        _inTransaction = false;
        IntPtr caTx = TryClass("CATransaction");
        if (caTx != IntPtr.Zero) Send(caTx, Sel("commit"));
    }

    internal void Remove(MacNativeViewSlot slot) => _slots.Remove(slot);

    internal void DisposeAll()
    {
        for (int i = _slots.Count - 1; i >= 0; i--) _slots[i].Dispose();
        _slots.Clear();
    }
}

internal sealed class MacNativeViewSlot : NativeViewSlot
{
    readonly MacNativeViewHostManager _owner;
    IntPtr _clipView;
    bool _disposed;

    internal MacNativeViewSlot(MacNativeViewHostManager owner, NativeViewHandle handle, IntPtr clipView)
    {
        _owner = owner;
        Handle = handle;
        _clipView = clipView;
    }

    public override NativeViewHandle Handle { get; }

    // 最近一次提交到 AppKit 的状态：只下发真正变化的属性。滚动/动画时常见只有裁剪框平移而子视图尺寸不变，
    // 跳过子视图 setFrame 可避免 WKWebView 触发多余的 viewport 重算；圆角、masksToBounds 与 hidden 也不再每帧重复设置。
    Rect _appliedClipFrame;
    Rect _appliedChildFrame;
    float _appliedCornerRadius;
    bool _hasAppliedFrames;
    bool _appliedHidden = true;

    public override void UpdateLayout(in NativeViewLayout layout)
    {
        if (_disposed || _clipView == IntPtr.Zero) return;
        var frames = MacNativeViewLayoutMath.Compute(in layout, _owner.Window.ClientSize);
        if (!frames.IsVisible)
        {
            SetHidden(true);
            return;
        }

        if (!_hasAppliedFrames || !_appliedClipFrame.Equals(frames.ClipFrame))
        {
            Send(_clipView, Sel("setFrame:"), new NSRect(frames.ClipFrame.X, frames.ClipFrame.Y, frames.ClipFrame.Width, frames.ClipFrame.Height));
            _appliedClipFrame = frames.ClipFrame;
        }
        if (!_hasAppliedFrames || !_appliedChildFrame.Equals(frames.ChildFrame))
        {
            Send(Handle.Handle, Sel("setFrame:"), new NSRect(frames.ChildFrame.X, frames.ChildFrame.Y, frames.ChildFrame.Width, frames.ChildFrame.Height));
            _appliedChildFrame = frames.ChildFrame;
        }
        if (!_hasAppliedFrames || !_appliedCornerRadius.Equals(frames.CornerRadius))
        {
            IntPtr layer = Send(_clipView, Sel("layer"));
            if (layer != IntPtr.Zero) SendDoubleArg(layer, Sel("setCornerRadius:"), frames.CornerRadius);
            _appliedCornerRadius = frames.CornerRadius;
        }
        _hasAppliedFrames = true;
        SetHidden(false);
    }

    void SetHidden(bool hidden)
    {
        if (_appliedHidden == hidden) return;
        _appliedHidden = hidden;
        SendBool(_clipView, Sel("setHidden:"), hidden ? (byte)1 : (byte)0);
    }

    public override void Focus()
    {
        if (_disposed) return;
        IntPtr nsWindow = _owner.Window.WindowHandle;
        if (nsWindow != IntPtr.Zero) Send(nsWindow, Sel("makeFirstResponder:"), Handle.Handle);
    }

    public override void Blur()
    {
        if (_disposed) return;
        IntPtr nsWindow = _owner.Window.WindowHandle;
        IntPtr rootView = _owner.Window.ViewHandle;
        if (nsWindow != IntPtr.Zero && rootView != IntPtr.Zero)
            Send(nsWindow, Sel("makeFirstResponder:"), rootView);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _owner.Remove(this);
        if (Handle.Handle != IntPtr.Zero) Send(Handle.Handle, Sel("removeFromSuperview"));
        if (_clipView != IntPtr.Zero)
        {
            Send(_clipView, Sel("removeFromSuperview"));
            Release(_clipView);
            _clipView = IntPtr.Zero;
        }
    }
}
