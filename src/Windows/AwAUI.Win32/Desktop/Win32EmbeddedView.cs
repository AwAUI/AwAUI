using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// DirectComposition 视觉托管的嵌入式视图内部契约（design/60 D102，对称于 <c>AwAUI.Wayland.IWaylandEmbeddedView</c>）：
/// 无独立可见子 <c>HWND</c>，由主窗口 <see cref="Win32Window"/> 统一负责命中测试、鼠标/滚轮/触摸转发、光标同步与父窗位置通知。
/// </summary>
internal interface IWin32EmbeddedView : IDisposable
{
    /// <summary>用于与 <see cref="NativeViewHandle.Handle"/> 匹配的唯一非零标识（非 HWND）。</summary>
    IntPtr Token { get; }

    /// <summary>当前嵌入式视图请求的系统光标（<c>HCURSOR</c>；<see cref="IntPtr.Zero"/> 表示 CSS <c>cursor: none</c>）。</summary>
    IntPtr CurrentCursor { get; }

    void OnVisualAttached(
        IntPtr contentVisual,
        Action<IntPtr> onCursorChanged,
        Action<bool> onFocusChanged,
        Action<bool> onFocusExitRequested);

    void OnVisualDetached();

    void SetLayout(in NativeViewLayout layout, in Win32NativeViewLayoutMath.Frames frames);

    void NotifyParentWindowPositionChanged();

    void SetFocus(bool focused, bool deferred);

    void SendMouseInput(uint eventKind, uint virtualKeys, uint mouseData, int localX, int localY);

    void SendPointerInput(uint wmPointerMessage, uint pointerId, in POINTER_INFO info, int boundsLeft, int boundsTop);

    int DragEnter(IntPtr dataObject, uint keyState, int localX, int localY, ref uint effect) => 0;
    int DragOver(uint keyState, int localX, int localY, ref uint effect) => 0;
    int DragLeave() => 0;
    int Drop(IntPtr dataObject, uint keyState, int localX, int localY, ref uint effect) => 0;
}

internal sealed unsafe partial class Win32NativeViewHostManager
{
    Dictionary<IntPtr, IWin32EmbeddedView>? _embeddedViews;
    readonly List<Win32CompositionViewSlot> _compositionSlots = new();
    readonly List<Win32CompositionViewSlot> _visibleOrderedScratch = new();
    readonly List<IntPtr> _visibleVisualsScratch = new();
    bool _compositionDirty;
    bool _inTransaction;

    Win32CompositionViewSlot? _hoverSlot;
    Win32CompositionViewSlot? _capturedSlot;
    PointerButtons _capturedButtons;
    Win32CompositionViewSlot? _focusedSlot;
    Dictionary<uint, Win32CompositionViewSlot>? _pointerTargets;
    Win32CompositionDoubleClickTracker _doubleClickTracker;
    Win32CompositionViewSlot? _dragSlot;

    internal bool HasCompositionSlots => _compositionSlots.Count > 0;

    internal void Register(IWin32EmbeddedView view)
    {
        if (view is null || view.Token == IntPtr.Zero) return;
        (_embeddedViews ??= new Dictionary<IntPtr, IWin32EmbeddedView>())[view.Token] = view;
    }

    internal void Unregister(IWin32EmbeddedView view)
    {
        if (view is null || _embeddedViews?.Remove(view.Token) != true) return;
        for (int i = _compositionSlots.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_compositionSlots[i].View, view))
                _compositionSlots[i].Dispose();
        }
    }

    internal void MarkCompositionDirty()
    {
        _compositionDirty = true;
        if (!_inTransaction) FlushCompositionChanges();
    }

    void FlushCompositionChanges()
    {
        if (!_compositionDirty) return;
        _compositionDirty = false;
        var host = _window.CompositionHost;
        if (host is null || host.IsDisposed) return;

        _visibleOrderedScratch.Clear();
        for (int i = 0; i < _compositionSlots.Count; i++)
        {
            var slot = _compositionSlots[i];
            if (!slot.IsDisposed && slot.IsVisible && slot.ClipVisual != IntPtr.Zero)
                _visibleOrderedScratch.Add(slot);
        }
        if (_visibleOrderedScratch.Count > 1)
            _visibleOrderedScratch.Sort(static (a, b) => a.ZOrder.CompareTo(b.ZOrder));

        _visibleVisualsScratch.Clear();
        for (int i = 0; i < _visibleOrderedScratch.Count; i++)
            _visibleVisualsScratch.Add(_visibleOrderedScratch[i].ClipVisual);

        host.SyncOverlayOrder(_visibleVisualsScratch);
        host.Commit();
    }

    internal void ForgetCompositionInput(Win32CompositionViewSlot slot)
    {
        if (ReferenceEquals(_hoverSlot, slot))
        {
            _hoverSlot = null;
            _doubleClickTracker.Reset();
        }
        if (ReferenceEquals(_capturedSlot, slot))
        {
            _capturedSlot = null;
            _capturedButtons = PointerButtons.None;
            if (!_window.IsClosed && _window.Handle != IntPtr.Zero && User32.GetCapture() == _window.Handle)
                User32.ReleaseCapture();
        }
        if (ReferenceEquals(_focusedSlot, slot))
            _focusedSlot = null;
        if (ReferenceEquals(_dragSlot, slot))
            _dragSlot = null;
        if (_pointerTargets is { Count: > 0 })
        {
            List<uint>? toRemove = null;
            foreach (var kv in _pointerTargets)
            {
                if (ReferenceEquals(kv.Value, slot))
                    (toRemove ??= new List<uint>()).Add(kv.Key);
            }
            if (toRemove is not null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                    _pointerTargets.Remove(toRemove[i]);
            }
        }
    }

    internal void RemoveCompositionSlot(Win32CompositionViewSlot slot)
    {
        ForgetCompositionInput(slot);
        _compositionSlots.Remove(slot);
        _compositionDirty = true;
        if (!_inTransaction) FlushCompositionChanges();
        _window.OnCompositionSlotCountChanged(_compositionSlots.Count);
    }

    internal Win32CompositionViewSlot? HitTestComposition(int clientX, int clientY)
    {
        Win32CompositionViewSlot? hit = null;
        for (int i = 0; i < _compositionSlots.Count; i++)
        {
            var slot = _compositionSlots[i];
            if (slot.IsDisposed || !slot.IsVisible) continue;
            var frames = slot.CurrentFrames;
            var clip = frames.ClipContainer;
            var radii = frames.RadiiPx;
            if (!Win32NativeViewLayoutMath.HitTestRoundedRect(clientX, clientY, in clip, in radii))
                continue;
            if (hit is null || slot.ZOrder >= hit.ZOrder)
                hit = slot;
        }
        return hit;
    }

    internal bool ShouldBypassDirectManipulation(int clientX, int clientY) =>
        _compositionSlots.Count > 0 && HitTestComposition(clientX, clientY) is not null;

    internal bool TryGetHoverCursor(out IntPtr cursor)
    {
        if (_hoverSlot is { IsDisposed: false, IsVisible: true } slot)
        {
            cursor = slot.View.CurrentCursor;
            return true;
        }
        cursor = IntPtr.Zero;
        return false;
    }

    internal void OnSlotCursorChanged(Win32CompositionViewSlot slot, IntPtr cursor)
    {
        if (!ReferenceEquals(_hoverSlot, slot) || slot.IsDisposed || _window.IsClosed) return;
        User32.SetCursor(cursor);
    }

    internal void OnSlotFocusChanged(Win32CompositionViewSlot slot, bool focused)
    {
        if (slot.IsDisposed) return;
        if (focused)
        {
            _focusedSlot = slot;
            slot.Events?.OnNativeFocused();
        }
        else if (ReferenceEquals(_focusedSlot, slot))
        {
            _focusedSlot = null;
            slot.Events?.OnNativeBlurred();
        }
    }

    internal void OnSlotFocusExitRequested(Win32CompositionViewSlot slot, bool forward)
    {
        if (slot.IsDisposed) return;
        if (ReferenceEquals(_focusedSlot, slot))
            _focusedSlot = null;
        if (!_window.IsClosed && _window.Handle != IntPtr.Zero)
            User32.SetFocus(_window.Handle);
        slot.Events?.OnNativeFocusExitRequested(forward);
    }

    internal void SetCompositionFocus(Win32CompositionViewSlot slot, bool focused, bool deferred)
    {
        if (slot.IsDisposed) return;
        if (focused)
        {
            if (_focusedSlot is not null && !ReferenceEquals(_focusedSlot, slot))
                _focusedSlot.View.SetFocus(false, deferred: false);
            _focusedSlot = slot;
            if (slot.IsVisible)
                slot.View.SetFocus(true, deferred);
        }
        else
        {
            if (ReferenceEquals(_focusedSlot, slot))
                _focusedSlot = null;
            slot.View.SetFocus(false, deferred: false);
        }
    }

    internal void HandleWindowFocusChanged(bool focused)
    {
        // 当顶层窗口经 Alt+Tab 等重新收到 WM_SETFOCUS 且当前聚焦槽位仍为合成 WebView 时，
        // 延后一拍再 MoveFocus 恢复网页与 TSF/IME 焦点（design/60 §6.2）；
        // Blur 路径会先清空 _focusedSlot 再 SetFocus(_hwnd)，因此不会误把焦点抢回 WebView。
        if (focused && _focusedSlot is { IsDisposed: false, IsVisible: true } slot)
            slot.View.SetFocus(true, deferred: true);
    }

    internal void NotifyParentWindowPositionChanged()
    {
        for (int i = 0; i < _compositionSlots.Count; i++)
        {
            var slot = _compositionSlots[i];
            if (!slot.IsDisposed)
                slot.View.NotifyParentWindowPositionChanged();
        }
    }

    internal bool TryDispatchMouseMessage(
        uint msg,
        IntPtr wParam,
        IntPtr lParam,
        PointerButtons windowButtons,
        out bool enteredFromHost,
        out IntPtr lResult)
    {
        enteredFromHost = false;
        lResult = IntPtr.Zero;
        if (_compositionSlots.Count == 0) return false;

        bool isWheel = msg is WM_MOUSEWHEEL or WM_MOUSEHWHEEL;
        bool isDown = msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN;
        bool isUp = msg is WM_LBUTTONUP or WM_RBUTTONUP or WM_MBUTTONUP or WM_XBUTTONUP;

        // 在 AwAUI 主窗口起手的拖拽划过 WebView 时不能被截走
        if (_capturedSlot is null && !isDown && !isWheel && windowButtons != PointerButtons.None)
            return false;

        int clientX;
        int clientY;
        if (isWheel)
        {
            var pt = new POINT { X = (short)((long)lParam & 0xFFFF), Y = (short)(((long)lParam >> 16) & 0xFFFF) };
            User32.ScreenToClient(_window.Handle, &pt);
            clientX = pt.X;
            clientY = pt.Y;
        }
        else
        {
            clientX = (short)((long)lParam & 0xFFFF);
            clientY = (short)(((long)lParam >> 16) & 0xFFFF);
        }

        var target = _capturedSlot is { IsDisposed: false, IsVisible: true }
            ? _capturedSlot
            : HitTestComposition(clientX, clientY);

        if (!isWheel && !ReferenceEquals(_hoverSlot, target))
        {
            var prev = _hoverSlot;
            if (prev is { IsDisposed: false })
                SendLeaveToSlot(prev);
            _hoverSlot = target;
            _doubleClickTracker.Reset();
            if (prev is null && target is not null)
                enteredFromHost = true;
            if (target is not null)
                User32.SetCursor(target.View.CurrentCursor);
        }

        if (target is null)
            return false;

        uint mouseData = 0;
        PointerButtons button = PointerButtons.None;
        int buttonKey = 0;
        if (isWheel)
        {
            mouseData = (uint)(short)(((long)wParam >> 16) & 0xFFFF);
        }
        else if (msg is WM_XBUTTONDOWN or WM_XBUTTONUP)
        {
            int xbtn = (int)(((long)wParam >> 16) & 0xFFFF);
            mouseData = (uint)xbtn;
            button = xbtn == XBUTTON1 ? PointerButtons.X1 : xbtn == XBUTTON2 ? PointerButtons.X2 : PointerButtons.None;
            buttonKey = 0x200 + xbtn;
            lResult = new IntPtr(1);
        }
        else if (msg is WM_LBUTTONDOWN or WM_LBUTTONUP)
        {
            button = PointerButtons.Left;
            buttonKey = 1;
        }
        else if (msg is WM_RBUTTONDOWN or WM_RBUTTONUP)
        {
            button = PointerButtons.Right;
            buttonKey = 2;
        }
        else if (msg is WM_MBUTTONDOWN or WM_MBUTTONUP)
        {
            button = PointerButtons.Middle;
            buttonKey = 3;
        }

        bool isDoubleClick = false;
        if (isDown && button != PointerButtons.None)
        {
            _capturedSlot = target;
            _capturedButtons |= button;
            if (!_window.IsClosed && _window.Handle != IntPtr.Zero && User32.GetCapture() != _window.Handle)
                User32.SetCapture(_window.Handle);

            uint timeMs = unchecked((uint)User32.GetMessageTime());
            uint maxTime = User32.GetDoubleClickTime();
            int maxW = User32.GetSystemMetrics(SM_CXDOUBLECLK);
            int maxH = User32.GetSystemMetrics(SM_CYDOUBLECLK);
            isDoubleClick = _doubleClickTracker.RegisterButtonDown(buttonKey, timeMs, clientX, clientY, maxTime, maxW, maxH);

            // 点击合成 WebView 时同步将焦点切入（会经 OnNativeFocused 通知 AwAUI 断开自绘 IME）
            target.Focus();
            target.Events?.OnNativeFocused();
        }

        if (!Win32CompositionMouse.TryMapEventKind(msg, isDoubleClick, out uint eventKind))
            return false;

        uint virtualKeys = Win32CompositionMouse.ExtractVirtualKeys(wParam);
        var bounds = target.BoundsPx;
        target.View.SendMouseInput(eventKind, virtualKeys, mouseData, clientX - bounds.X, clientY - bounds.Y);

        if (isUp && button != PointerButtons.None)
        {
            _capturedButtons &= ~button;
            if (_capturedButtons == PointerButtons.None && ReferenceEquals(_capturedSlot, target))
            {
                _capturedSlot = null;
                if (!_window.IsClosed && _window.Handle != IntPtr.Zero && User32.GetCapture() == _window.Handle)
                    User32.ReleaseCapture();

                var under = HitTestComposition(clientX, clientY);
                if (!ReferenceEquals(under, _hoverSlot))
                {
                    if (_hoverSlot is { IsDisposed: false })
                        SendLeaveToSlot(_hoverSlot);
                    _hoverSlot = under;
                    if (under is not null)
                        User32.SetCursor(under.View.CurrentCursor);
                }
            }
        }

        return true;
    }

    internal bool TryDispatchPointerWheel(bool horizontal, int rawDelta, int clientX, int clientY, IntPtr wParam)
    {
        if (_compositionSlots.Count == 0) return false;
        var target = _capturedSlot is { IsDisposed: false, IsVisible: true }
            ? _capturedSlot
            : HitTestComposition(clientX, clientY);
        if (target is null) return false;

        var bounds = target.BoundsPx;
        uint eventKind = horizontal ? Win32CompositionMouse.HorizontalWheel : Win32CompositionMouse.Wheel;
        uint vkeys = Win32CompositionMouse.ExtractVirtualKeys(wParam);
        target.View.SendMouseInput(eventKind, vkeys, unchecked((uint)(short)rawDelta), clientX - bounds.X, clientY - bounds.Y);
        return true;
    }

    internal bool TryDispatchPointerMessage(uint msg, uint pointerId, in POINTER_INFO info)
    {
        if (_compositionSlots.Count == 0) return false;

        var pt = info.ptPixelLocation;
        User32.ScreenToClient(_window.Handle, &pt);

        Win32CompositionViewSlot? target;
        if (msg == WM_POINTERDOWN)
        {
            target = HitTestComposition(pt.X, pt.Y);
            if (target is not null)
            {
                (_pointerTargets ??= new Dictionary<uint, Win32CompositionViewSlot>())[pointerId] = target;
                target.Focus();
                target.Events?.OnNativeFocused();
            }
        }
        else if (_pointerTargets is not null && _pointerTargets.TryGetValue(pointerId, out var existing))
        {
            target = existing is { IsDisposed: false, IsVisible: true } ? existing : null;
            if (msg is WM_POINTERUP or WM_POINTERCAPTURECHANGED or WM_POINTERLEAVE)
                _pointerTargets.Remove(pointerId);
        }
        else if (msg is WM_POINTERUPDATE or WM_POINTERENTER or WM_POINTERLEAVE)
        {
            target = HitTestComposition(pt.X, pt.Y);
        }
        else
        {
            target = null;
        }

        if (target is null) return false;

        var bounds = target.BoundsPx;
        target.View.SendPointerInput(msg, pointerId, in info, bounds.X, bounds.Y);
        return true;
    }

    internal void HandleMouseLeave()
    {
        if (_capturedSlot is not null) return;
        if (_hoverSlot is { IsDisposed: false } prev)
            SendLeaveToSlot(prev);
        _hoverSlot = null;
        _doubleClickTracker.Reset();
    }

    internal void HandleCaptureChanged(IntPtr newCaptureHwnd)
    {
        if (newCaptureHwnd == _window.Handle) return;
        if (_capturedSlot is { IsDisposed: false } prev)
        {
            _capturedSlot = null;
            _capturedButtons = PointerButtons.None;
            SendLeaveToSlot(prev);
            if (ReferenceEquals(_hoverSlot, prev))
                _hoverSlot = null;
            _doubleClickTracker.Reset();
        }
    }

    static void SendLeaveToSlot(Win32CompositionViewSlot slot)
    {
        slot.View.SendMouseInput(Win32CompositionMouse.Leave, 0, 0, 0, 0);
    }

    // ------------------------------------------------------------ Phase 2 拖放代理钩子

    internal bool TryDispatchDragEnter(IntPtr dataObject, uint keyState, int clientX, int clientY, ref uint effect)
    {
        if (_compositionSlots.Count == 0) return false;
        var target = HitTestComposition(clientX, clientY);
        if (target is null)
        {
            _dragSlot = null;
            return false;
        }
        var bounds = target.BoundsPx;
        if (target.View.DragEnter(dataObject, keyState, clientX - bounds.X, clientY - bounds.Y, ref effect) >= 0)
        {
            _dragSlot = target;
            return true;
        }
        _dragSlot = null;
        return false;
    }

    internal bool TryDispatchDragOver(IntPtr dataObject, uint keyState, int clientX, int clientY, ref uint effect)
    {
        if (_compositionSlots.Count == 0) return false;
        var target = HitTestComposition(clientX, clientY);
        if (!ReferenceEquals(target, _dragSlot))
        {
            if (_dragSlot is { IsDisposed: false })
                _ = _dragSlot.View.DragLeave();
            _dragSlot = null;
            if (target is not null && dataObject != IntPtr.Zero)
            {
                var enterBounds = target.BoundsPx;
                if (target.View.DragEnter(dataObject, keyState, clientX - enterBounds.X, clientY - enterBounds.Y, ref effect) >= 0)
                {
                    _dragSlot = target;
                    return true;
                }
                return false;
            }
        }
        if (target is null) return false;
        var bounds = target.BoundsPx;
        return target.View.DragOver(keyState, clientX - bounds.X, clientY - bounds.Y, ref effect) >= 0;
    }

    internal void HandleDragLeave()
    {
        if (_dragSlot is { IsDisposed: false })
            _ = _dragSlot.View.DragLeave();
        _dragSlot = null;
    }

    internal bool TryDispatchDrop(IntPtr dataObject, uint keyState, int clientX, int clientY, ref uint effect)
    {
        var target = _dragSlot is { IsDisposed: false, IsVisible: true }
            ? _dragSlot
            : HitTestComposition(clientX, clientY);
        _dragSlot = null;
        if (target is null) return false;
        var bounds = target.BoundsPx;
        return target.View.Drop(dataObject, keyState, clientX - bounds.X, clientY - bounds.Y, ref effect) >= 0;
    }
}

/// <summary>挂接到 <see cref="Win32CompositionHost"/> 视觉树的单个合成原生子视图槽位。</summary>
internal sealed class Win32CompositionViewSlot : NativeViewSlot
{
    readonly Win32NativeViewHostManager _owner;
    readonly Win32CompositionHost _host;
    IntPtr _clipVisual;
    IntPtr _contentVisual;
    IntPtr _rectClip;
    Win32NativeViewLayoutMath.Frames _frames;
    int _zOrder;
    bool _hasRoundedLayerEffect;
    bool _disposed;

    internal Win32CompositionViewSlot(
        Win32NativeViewHostManager owner,
        Win32CompositionHost host,
        NativeViewHandle handle,
        IWin32EmbeddedView view,
        IntPtr clipVisual,
        IntPtr contentVisual,
        IntPtr rectClip)
    {
        _owner = owner;
        _host = host;
        Handle = handle;
        View = view;
        _clipVisual = clipVisual;
        _contentVisual = contentVisual;
        _rectClip = rectClip;

        View.OnVisualAttached(
            _contentVisual,
            cursor => _owner.OnSlotCursorChanged(this, cursor),
            focused => _owner.OnSlotFocusChanged(this, focused),
            forward => _owner.OnSlotFocusExitRequested(this, forward));
    }

    public override NativeViewHandle Handle { get; }
    internal IWin32EmbeddedView View { get; }
    internal IntPtr ClipVisual => _clipVisual;
    internal bool IsDisposed => _disposed;
    internal bool IsVisible => !_disposed && _frames.IsVisible;
    internal int ZOrder => _zOrder;
    internal Win32NativeViewLayoutMath.Frames CurrentFrames => _frames;
    internal Win32NativeViewLayoutMath.PixelRect32 BoundsPx => new(
        _frames.ClipContainer.X + _frames.ChildInClip.X,
        _frames.ClipContainer.Y + _frames.ChildInClip.Y,
        _frames.ChildInClip.Width,
        _frames.ChildInClip.Height);

    public override void UpdateLayout(in NativeViewLayout layout)
    {
        if (_disposed) return;
        var frames = Win32NativeViewLayoutMath.Compute(in layout);
        _frames = frames;
        _zOrder = layout.ZOrder;

        if (!frames.IsVisible)
        {
            _owner.ForgetCompositionInput(this);
            View.SetLayout(in layout, in frames);
            _owner.MarkCompositionDirty();
            return;
        }

        _host.UpdateOverlaySlotGeometry(_clipVisual, _contentVisual, _rectClip, in frames, ref _hasRoundedLayerEffect);
        View.SetLayout(in layout, in frames);
        _owner.MarkCompositionDirty();
    }

    public override void Focus()
    {
        if (!_disposed)
            _owner.SetCompositionFocus(this, focused: true, deferred: false);
    }

    public override void Blur()
    {
        if (!_disposed)
        {
            _owner.SetCompositionFocus(this, focused: false, deferred: false);
            if (!_owner.Window.IsClosed && _owner.Window.Handle != IntPtr.Zero)
                User32.SetFocus(_owner.Window.Handle);
        }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        View.OnVisualDetached();
        _host.ReleaseOverlaySlotVisuals(_clipVisual, _contentVisual, _rectClip);
        _clipVisual = IntPtr.Zero;
        _contentVisual = IntPtr.Zero;
        _rectClip = IntPtr.Zero;
        _owner.RemoveCompositionSlot(this);
    }
}
