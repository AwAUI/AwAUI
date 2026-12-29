using System;
using AwAUI.Platform;
using AwAUI.WebView.Win32.Interop;
using AwAUI.Win32;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;
using WvPoint = AwAUI.WebView.Win32.Interop.POINT;
using WvRect = AwAUI.WebView.Win32.Interop.RECT;
using Win32Point = AwAUI.Win32.Interop.POINT;
using Win32Rect = AwAUI.Win32.Interop.RECT;

namespace AwAUI.WebView.Win32;

/// <summary>
/// WebView2 DirectComposition 合成路径的指针/底色换算与 <c>IWin32EmbeddedView</c> 转发实现（design/60 D102–D105）。
/// </summary>
internal sealed unsafe partial class Win32WebViewInstance : IWin32EmbeddedView
{
    static long s_nextCompositionToken = 0x5756_0000L; // 非零合成句柄令牌前缀（非 HWND）

    /// <summary>
    /// 将 AwAUI <see cref="Color"/> 规范化为 WebView2 可接受的 <see cref="COREWEBVIEW2_COLOR"/>：
    /// WebView2 仅接受 <c>A = 0</c>（全透明）或 <c>A = 255</c>（不透明），半透明值会触发 <c>E_INVALIDARG</c>。
    /// </summary>
    internal static COREWEBVIEW2_COLOR ToWebView2Color(Color color, bool allowTransparent)
    {
        static byte ToByte(float v) => (byte)Math.Round(Math.Max(0f, Math.Min(1f, v)) * 255f);

        if (allowTransparent && color.A <= 0f)
            return new COREWEBVIEW2_COLOR { A = 0, R = 0, G = 0, B = 0 };

        return new COREWEBVIEW2_COLOR
        {
            A = 255,
            R = ToByte(color.R),
            G = ToByte(color.G),
            B = ToByte(color.B),
        };
    }

    internal static bool TryMapPointerEventKind(uint wmPointerMessage, out uint eventKind)
    {
        switch (wmPointerMessage)
        {
            case WM_POINTERUPDATE: eventKind = WebView2VtableSlots.PointerEventKind_Update; return true;
            case WM_POINTERDOWN: eventKind = WebView2VtableSlots.PointerEventKind_Down; return true;
            case WM_POINTERUP: eventKind = WebView2VtableSlots.PointerEventKind_Up; return true;
            case WM_POINTERENTER: eventKind = WebView2VtableSlots.PointerEventKind_Enter; return true;
            case WM_POINTERLEAVE:
            case WM_POINTERCAPTURECHANGED:
                eventKind = WebView2VtableSlots.PointerEventKind_Leave;
                return true;
            default:
                eventKind = 0;
                return false;
        }
    }

    IntPtr IWin32EmbeddedView.Token => _compositionToken;
    IntPtr IWin32EmbeddedView.CurrentCursor => _currentCursor;

    void IWin32EmbeddedView.OnVisualAttached(
        IntPtr contentVisual,
        Action<IntPtr> onCursorChanged,
        Action<bool> onFocusChanged,
        Action<bool> onFocusExitRequested)
    {
        _attachedContentVisual = contentVisual;
        _onCursorChanged = onCursorChanged;
        _onFocusChanged = onFocusChanged;
        _onFocusExitRequested = onFocusExitRequested;

        if (!_disposed && _compositionController != IntPtr.Zero && contentVisual != IntPtr.Zero)
        {
            var putTarget = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)
                WebView2Com.GetVtableSlot(_compositionController, WebView2VtableSlots.CompositionController_put_RootVisualTarget);
            _ = putTarget(_compositionController, contentVisual);
            RefreshCompositionCursor();
        }
    }

    void IWin32EmbeddedView.OnVisualDetached()
    {
        _attachedContentVisual = IntPtr.Zero;
        _onCursorChanged = null;
        _onFocusChanged = null;
        _onFocusExitRequested = null;
        _compositionVisible = false;
        _hasLastBounds = false;

        if (_compositionController != IntPtr.Zero)
        {
            var putTarget = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)
                WebView2Com.GetVtableSlot(_compositionController, WebView2VtableSlots.CompositionController_put_RootVisualTarget);
            _ = putTarget(_compositionController, IntPtr.Zero);
        }
        if (_controller != IntPtr.Zero)
        {
            var putVisible = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)
                WebView2Com.GetVtableSlot(_controller, WebView2VtableSlots.Controller_put_IsVisible);
            _ = putVisible(_controller, 0);
        }
    }

    void IWin32EmbeddedView.SetLayout(in NativeViewLayout layout, in Win32NativeViewLayoutMath.Frames frames)
    {
        if (_disposed || _controller == IntPtr.Zero) return;

        if (!frames.IsVisible)
        {
            if (_compositionVisible)
            {
                _compositionVisible = false;
                var putVisible = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)
                    WebView2Com.GetVtableSlot(_controller, WebView2VtableSlots.Controller_put_IsVisible);
                _ = putVisible(_controller, 0);
            }
            return;
        }

        int boundsLeft = frames.ClipContainer.X + frames.ChildInClip.X;
        int boundsTop = frames.ClipContainer.Y + frames.ChildInClip.Y;
        var bounds = new WvRect
        {
            Left = boundsLeft,
            Top = boundsTop,
            Right = boundsLeft + frames.ChildInClip.Width,
            Bottom = boundsTop + frames.ChildInClip.Height,
        };

        bool boundsChanged = !_hasLastBounds
            || bounds.Left != _lastBounds.Left
            || bounds.Top != _lastBounds.Top
            || bounds.Right != _lastBounds.Right
            || bounds.Bottom != _lastBounds.Bottom;

        if (boundsChanged)
        {
            _lastBounds = bounds;
            _hasLastBounds = true;
            var putBounds = (delegate* unmanaged[Stdcall]<IntPtr, WvRect, int>)
                WebView2Com.GetVtableSlot(_controller, WebView2VtableSlots.Controller_put_Bounds);
            _ = putBounds(_controller, bounds);
            NotifyParentWindowPositionChangedCore();
        }

        if (!_compositionVisible)
        {
            _compositionVisible = true;
            var putVisible = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)
                WebView2Com.GetVtableSlot(_controller, WebView2VtableSlots.Controller_put_IsVisible);
            _ = putVisible(_controller, 1);
        }
    }

    void IWin32EmbeddedView.NotifyParentWindowPositionChanged() => NotifyParentWindowPositionChangedCore();

    void NotifyParentWindowPositionChangedCore()
    {
        if (_disposed || _controller == IntPtr.Zero) return;
        var notify = (delegate* unmanaged[Stdcall]<IntPtr, int>)
            WebView2Com.GetVtableSlot(_controller, WebView2VtableSlots.Controller_NotifyParentWindowPositionChanged);
        _ = notify(_controller);
    }

    void IWin32EmbeddedView.SetFocus(bool focused, bool deferred)
    {
        if (_disposed || _controller == IntPtr.Zero || !focused) return;
        if (deferred)
        {
            PostToUi(() =>
            {
                if (!_disposed && _controller != IntPtr.Zero && _attachedContentVisual != IntPtr.Zero && _compositionVisible)
                    MoveFocusProgrammatic();
            });
            return;
        }
        MoveFocusProgrammatic();
    }

    void MoveFocusProgrammatic()
    {
        var moveFocus = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)
            WebView2Com.GetVtableSlot(_controller, WebView2VtableSlots.Controller_MoveFocus);
        _ = moveFocus(_controller, WebView2VtableSlots.MoveFocusReason_Programmatic);
    }

    void IWin32EmbeddedView.SendMouseInput(uint eventKind, uint virtualKeys, uint mouseData, int localX, int localY)
    {
        if (_disposed || _compositionController == IntPtr.Zero) return;
        var sendMouse = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, WvPoint, int>)
            WebView2Com.GetVtableSlot(_compositionController, WebView2VtableSlots.CompositionController_SendMouseInput);
        _ = sendMouse(_compositionController, eventKind, virtualKeys, mouseData, new WvPoint { X = localX, Y = localY });
    }

    void IWin32EmbeddedView.SendPointerInput(uint wmPointerMessage, uint pointerId, in POINTER_INFO info, int boundsLeft, int boundsTop)
    {
        if (_disposed || _compositionController == IntPtr.Zero || _environment3 == IntPtr.Zero) return;
        if (!TryMapPointerEventKind(wmPointerMessage, out uint eventKind)) return;

        IntPtr pointerInfo = IntPtr.Zero;
        var createInfo = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
            WebView2Com.GetVtableSlot(_environment3, WebView2VtableSlots.Env3_CreateCoreWebView2PointerInfo);
        if (createInfo(_environment3, &pointerInfo) < 0 || pointerInfo == IntPtr.Zero)
            return;

        try
        {
            PopulatePointerInfo(pointerInfo, pointerId, in info, boundsLeft, boundsTop);
            var sendPointer = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)
                WebView2Com.GetVtableSlot(_compositionController, WebView2VtableSlots.CompositionController_SendPointerInput);
            _ = sendPointer(_compositionController, eventKind, pointerInfo);
        }
        finally
        {
            WebView2Com.Release(pointerInfo);
        }
    }

    void PopulatePointerInfo(IntPtr pointerInfo, uint pointerId, in POINTER_INFO info, int boundsLeft, int boundsTop)
    {
        IntPtr parentHwnd = _hostWindow?.Handle ?? IntPtr.Zero;

        static void PutUInt(IntPtr target, int slot, uint value) =>
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)WebView2Com.GetVtableSlot(target, slot))(target, value);
        static void PutInt(IntPtr target, int slot, int value) =>
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)WebView2Com.GetVtableSlot(target, slot))(target, value);
        static void PutULong(IntPtr target, int slot, ulong value) =>
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, ulong, int>)WebView2Com.GetVtableSlot(target, slot))(target, value);
        static void PutPoint(IntPtr target, int slot, WvPoint value) =>
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, WvPoint, int>)WebView2Com.GetVtableSlot(target, slot))(target, value);
        static void PutRect(IntPtr target, int slot, WvRect value) =>
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, WvRect, int>)WebView2Com.GetVtableSlot(target, slot))(target, value);

        WvPoint ToLocalPoint(Win32Point screenPt)
        {
            var pt = screenPt;
            if (parentHwnd != IntPtr.Zero)
                User32.ScreenToClient(parentHwnd, &pt);
            return new WvPoint { X = pt.X - boundsLeft, Y = pt.Y - boundsTop };
        }

        WvRect ToLocalRect(Win32Rect screenRect)
        {
            var tl = new Win32Point { X = screenRect.Left, Y = screenRect.Top };
            var br = new Win32Point { X = screenRect.Right, Y = screenRect.Bottom };
            if (parentHwnd != IntPtr.Zero)
            {
                User32.ScreenToClient(parentHwnd, &tl);
                User32.ScreenToClient(parentHwnd, &br);
            }
            return new WvRect
            {
                Left = tl.X - boundsLeft,
                Top = tl.Y - boundsTop,
                Right = br.X - boundsLeft,
                Bottom = br.Y - boundsTop,
            };
        }

        PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_PointerKind, info.pointerType);
        PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_PointerId, info.pointerId);
        PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_FrameId, info.frameId);
        PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_PointerFlags, info.pointerFlags);
        if (info.sourceDevice != IntPtr.Zero)
        {
            Win32Rect deviceRect, displayRect;
            try
            {
                if (User32.GetPointerDeviceRects(info.sourceDevice, &deviceRect, &displayRect) != 0)
                {
                    PutRect(pointerInfo, WebView2VtableSlots.PointerInfo_put_PointerDeviceRect,
                        new WvRect { Left = deviceRect.Left, Top = deviceRect.Top, Right = deviceRect.Right, Bottom = deviceRect.Bottom });
                    PutRect(pointerInfo, WebView2VtableSlots.PointerInfo_put_DisplayRect,
                        new WvRect { Left = displayRect.Left, Top = displayRect.Top, Right = displayRect.Right, Bottom = displayRect.Bottom });
                }
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        PutPoint(pointerInfo, WebView2VtableSlots.PointerInfo_put_PixelLocation, ToLocalPoint(info.ptPixelLocation));
        // 与 Microsoft WebView2APISample ViewComponent.cpp 一致：Himetric 字段同样经过 ScreenToClient 与 WebView 偏移变换
        PutPoint(pointerInfo, WebView2VtableSlots.PointerInfo_put_HimetricLocation, ToLocalPoint(info.ptHimetricLocation));
        PutPoint(pointerInfo, WebView2VtableSlots.PointerInfo_put_PixelLocationRaw, ToLocalPoint(info.ptPixelLocationRaw));
        PutPoint(pointerInfo, WebView2VtableSlots.PointerInfo_put_HimetricLocationRaw, ToLocalPoint(info.ptHimetricLocationRaw));
        PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_Time, info.dwTime);
        PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_HistoryCount, info.historyCount);
        PutInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_InputData, info.InputData);
        PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_KeyStates, info.dwKeyStates);
        PutULong(pointerInfo, WebView2VtableSlots.PointerInfo_put_PerformanceCount, info.PerformanceCount);
        PutInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_ButtonChangeKind, info.ButtonChangeType);

        if (info.pointerType == Win32Pointer.TypeTouch)
        {
            POINTER_TOUCH_INFO touch;
            if (User32.GetPointerTouchInfo(pointerId, &touch) != 0)
            {
                PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_TouchFlags, touch.touchFlags);
                PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_TouchMask, touch.touchMask);
                PutRect(pointerInfo, WebView2VtableSlots.PointerInfo_put_TouchContact, ToLocalRect(touch.rcContact));
                PutRect(pointerInfo, WebView2VtableSlots.PointerInfo_put_TouchContactRaw, ToLocalRect(touch.rcContactRaw));
                PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_TouchOrientation, touch.orientation);
                PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_TouchPressure, touch.pressure);
            }
        }
        else if (info.pointerType == Win32Pointer.TypePen)
        {
            POINTER_PEN_INFO pen;
            if (User32.GetPointerPenInfo(pointerId, &pen) != 0)
            {
                PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_PenFlags, pen.penFlags);
                PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_PenMask, pen.penMask);
                PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_PenPressure, pen.pressure);
                PutUInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_PenRotation, pen.rotation);
                PutInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_PenTiltX, pen.tiltX);
                PutInt(pointerInfo, WebView2VtableSlots.PointerInfo_put_PenTiltY, pen.tiltY);
            }
        }
    }

    int IWin32EmbeddedView.DragEnter(IntPtr dataObject, uint keyState, int localX, int localY, ref uint effect)
    {
        if (_disposed || _compositionController3 == IntPtr.Zero) return WebView2Com.E_NOTIMPL;
        uint value = effect;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, WvPoint, uint*, int>)
            WebView2Com.GetVtableSlot(_compositionController3, WebView2VtableSlots.CompositionController3_DragEnter);
        int hr = fn(_compositionController3, dataObject, keyState, new WvPoint { X = localX, Y = localY }, &value);
        effect = value;
        return hr;
    }

    int IWin32EmbeddedView.DragOver(uint keyState, int localX, int localY, ref uint effect)
    {
        if (_disposed || _compositionController3 == IntPtr.Zero) return WebView2Com.E_NOTIMPL;
        uint value = effect;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, WvPoint, uint*, int>)
            WebView2Com.GetVtableSlot(_compositionController3, WebView2VtableSlots.CompositionController3_DragOver);
        int hr = fn(_compositionController3, keyState, new WvPoint { X = localX, Y = localY }, &value);
        effect = value;
        return hr;
    }

    int IWin32EmbeddedView.DragLeave()
    {
        if (_disposed || _compositionController3 == IntPtr.Zero) return WebView2Com.E_NOTIMPL;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)
            WebView2Com.GetVtableSlot(_compositionController3, WebView2VtableSlots.CompositionController3_DragLeave);
        return fn(_compositionController3);
    }

    int IWin32EmbeddedView.Drop(IntPtr dataObject, uint keyState, int localX, int localY, ref uint effect)
    {
        if (_disposed || _compositionController3 == IntPtr.Zero) return WebView2Com.E_NOTIMPL;
        uint value = effect;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, WvPoint, uint*, int>)
            WebView2Com.GetVtableSlot(_compositionController3, WebView2VtableSlots.CompositionController3_Drop);
        int hr = fn(_compositionController3, dataObject, keyState, new WvPoint { X = localX, Y = localY }, &value);
        effect = value;
        return hr;
    }

    void RefreshCompositionCursor()
    {
        if (_disposed || _compositionController == IntPtr.Zero) return;
        IntPtr cursor = IntPtr.Zero;
        var getCursor = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)
            WebView2Com.GetVtableSlot(_compositionController, WebView2VtableSlots.CompositionController_get_Cursor);
        if (getCursor(_compositionController, &cursor) >= 0)
        {
            _currentCursor = cursor;
            _onCursorChanged?.Invoke(cursor);
        }
    }
}
