using System;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using AwAUI.Linux.Gtk.Interop;
using AwAUI.Platform;
using static AwAUI.Linux.Gtk.Interop.GtkNative;

namespace AwAUI.Linux.Gtk;

public sealed unsafe partial class GtkWindow
{
    readonly GtkInput _input = new();
    IntPtr _imContext;
    bool _pointerInside;
    bool _hasFocus;

    void WireInput()
    {
        _imContext = gtk_im_multicontext_new();
        gtk_im_context_set_use_preedit(_imContext, 0);
        Connect(_imContext, "commit"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnCommit);
        Connect(_drawingArea, "notify::has-focus"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnFocus);

        if (ApiVersion == GtkApiVersion.Gtk4)
        {
            gtk_widget_set_focusable(_drawingArea, 1);
            gtk_im_context_set_client_widget(_imContext, _drawingArea);
            // GtkFixed 覆盖整个自绘区。只处理直接命中空白处的事件，不接收原生子控件冒泡的输入。
            AddTargetController(_fixedOverlay);
            AddTargetController(_drawingArea);
            IntPtr motion = gtk_event_controller_motion_new();
            Connect(motion, "enter"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, double, double, IntPtr, void>)&OnEnter);
            Connect(motion, "notify::is-pointer"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnPointerTargetChanged);
            gtk_widget_add_controller(_fixedOverlay, motion);
        }
        else
        {
            // GTK3 的覆盖层有独立的 GdkWindow；只让空白区域透传给 GtkDrawingArea。
            gtk_overlay_set_overlay_pass_through(_overlay, _fixedOverlay, 1);
            gtk_widget_set_can_focus(_drawingArea, 1);
            const int motion = 1 << 2, buttons = (1 << 8) | (1 << 9), keys = (1 << 10) | (1 << 11);
            const int crossing = (1 << 12) | (1 << 13), focus = 1 << 14, scroll = (1 << 21) | (1 << 23);
            gtk_widget_add_events(_drawingArea, motion | buttons | keys | crossing | focus | scroll);
            ConnectEvent(_drawingArea);
        }
    }

    void AddTargetController(IntPtr widget)
    {
        const int GTK_PHASE_TARGET = 3;
        IntPtr controller = gtk_event_controller_legacy_new();
        gtk_event_controller_set_propagation_phase(controller, GTK_PHASE_TARGET);
        ConnectEvent(controller);
        gtk_widget_add_controller(widget, controller);
    }

    void ConnectEvent(IntPtr source) =>
        Connect(source, "event"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int>)&OnEvent);

    void Connect(IntPtr source, ReadOnlySpan<byte> signal, IntPtr callback)
    {
        fixed (byte* name = signal)
            g_signal_connect_data(source, name, callback, _drawingArea, IntPtr.Zero, 0);
    }

    void ReleaseInput()
    {
        if (ApiVersion == GtkApiVersion.Gtk4) gtk_im_context_set_client_widget(_imContext, IntPtr.Zero);
        else gtk_im_context_set_client_window(_imContext, IntPtr.Zero);
        g_object_unref(_imContext);
    }

    // 不允许托管异常越过 GObject 回调边界，在 UI 线程的托管事件循环中重新抛出。
    void ReportInputError(Exception ex) => _platform.Dispatcher.Post(ExceptionDispatchInfo.Capture(ex).Throw);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static int OnEvent(IntPtr source, IntPtr evt, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win)) return 0;
        try { return win.HandleEvent(evt) ? 1 : 0; }
        catch (Exception ex) { win.ReportInputError(ex); return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnCommit(IntPtr context, IntPtr text, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win)) return;
        try
        {
            if (Marshal.PtrToStringUTF8(text) is { Length: > 0 } value)
                win.Events?.OnTextInput(value);
        }
        catch (Exception ex) { win.ReportInputError(ex); }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnFocus(IntPtr widget, IntPtr property, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win)) return;
        try
        {
            bool focused = gtk_widget_has_focus(area) != 0;
            if (win._hasFocus == focused) return;
            win._hasFocus = focused;
            if (focused)
            {
                if (win.ApiVersion == GtkApiVersion.Gtk3)
                    gtk_im_context_set_client_window(win._imContext, gtk_widget_get_window(area));
                gtk_im_context_focus_in(win._imContext);
            }
            else
            {
                gtk_im_context_focus_out(win._imContext);
                win._input.ClearKeys();
                win.CancelPointer(win.InputTime);
            }
            win.Events?.OnFocusChanged(focused);
        }
        catch (Exception ex) { win.ReportInputError(ex); }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnEnter(IntPtr motion, double x, double y, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win)) return;
        try
        {
            if (gtk_event_controller_motion_is_pointer(motion) != 0)
                win.Enter(new Point((float)x, (float)y), KeyModifiers.None, win.InputTime);
        }
        catch (Exception ex) { win.ReportInputError(ex); }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnPointerTargetChanged(IntPtr motion, IntPtr property, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win)) return;
        try
        {
            if (win._pointerInside && gtk_event_controller_motion_is_pointer(motion) == 0)
                win.Leave(win._input.Position, KeyModifiers.None, win.InputTime);
        }
        catch (Exception ex) { win.ReportInputError(ex); }
    }

    // GDK 时间戳的起点取决于合成器，焦点和边界通知也没有 GdkEvent。统一使用窗口的帧时钟。
    TimeSpan InputTime => System.Diagnostics.Stopwatch.GetElapsedTime(_startTicks);

    void CancelPointer(TimeSpan time)
    {
        if (_input.Cancel(time) is { } cancel) Events?.OnPointer(cancel);
    }

    void Enter(Point position, KeyModifiers mods, TimeSpan time)
    {
        if (_pointerInside) return;
        _pointerInside = true;
        Events?.OnPointer(_input.Pointer(RawPointerEventType.Enter, position, mods, time));
    }

    void Leave(Point position, KeyModifiers mods, TimeSpan time)
    {
        _pointerInside = false;
        Events?.OnPointer(_input.Pointer(RawPointerEventType.Leave, position, mods, time));
    }

    // GdkEventType 的数值在 GTK3 与 GTK4 之间不同。GTK3 额外合成的双击、三击不能重复派发按下。
    enum InputEvent { Other, Motion, Press, Release, KeyPress, KeyRelease, Enter, Leave, Scroll, GrabBroken }

    bool HandleEvent(IntPtr evt)
    {
        bool v4 = ApiVersion == GtkApiVersion.Gtk4;
        var kind = (ApiVersion, gdk_event_get_event_type(evt)) switch
        {
            (GtkApiVersion.Gtk3, 3) or (GtkApiVersion.Gtk4, 1) => InputEvent.Motion,
            (GtkApiVersion.Gtk3, 4) or (GtkApiVersion.Gtk4, 2) => InputEvent.Press,
            (GtkApiVersion.Gtk3, 7) or (GtkApiVersion.Gtk4, 3) => InputEvent.Release,
            (GtkApiVersion.Gtk3, 8) or (GtkApiVersion.Gtk4, 4) => InputEvent.KeyPress,
            (GtkApiVersion.Gtk3, 9) or (GtkApiVersion.Gtk4, 5) => InputEvent.KeyRelease,
            (GtkApiVersion.Gtk3, 10) => InputEvent.Enter,
            (GtkApiVersion.Gtk3, 11) => InputEvent.Leave,
            (GtkApiVersion.Gtk3, 31) or (GtkApiVersion.Gtk4, 15) => InputEvent.Scroll,
            (GtkApiVersion.Gtk3, 35) or (GtkApiVersion.Gtk4, 16) => InputEvent.GrabBroken,
            _ => InputEvent.Other,
        };
        if (kind == InputEvent.Other) return false;
        var time = InputTime;
        if (kind == InputEvent.GrabBroken)
        {
            CancelPointer(time);
            return false;
        }

        uint state = 0;
        if (v4) state = gdk_event_get_modifier_state(evt);
        else gdk_event_get_state(evt, &state);
        var mods = GtkInput.Modifiers(state);
        if (kind is InputEvent.KeyPress or InputEvent.KeyRelease)
        {
            HandleKey(evt, kind == InputEvent.KeyPress, mods, time);
            return true;
        }

        if (kind == InputEvent.Scroll)
        {
            HandleScroll(evt, mods, time);
            return true;
        }

        Point position;
        double x, y;
        if (v4)
        {
            // GTK4 报告的是整个 GdkSurface 的坐标，包含客户端装饰和窗口阴影。
            if (gdk_event_get_position(evt, &x, &y) == 0) return false;
            double tx, ty;
            gtk_native_get_surface_transform(_gtkWindow, &tx, &ty);
            var point = new Point((float)(x - tx), (float)(y - ty));
            if (gtk_widget_compute_point(_gtkWindow, _drawingArea, &point, &position) == 0) return false;
        }
        else
        {
            if (gdk_event_get_coords(evt, &x, &y) == 0) return false;
            position = new Point((float)x, (float)y);
        }

        if (kind == InputEvent.Leave)
        {
            Leave(position, mods, time);
            return false;
        }
        Enter(position, mods, time);
        if (_closed) return true;
        switch (kind)
        {
            case InputEvent.Motion:
                Events?.OnPointer(_input.Pointer(RawPointerEventType.Move, position, mods, time));
                break;
            case InputEvent.Press:
            case InputEvent.Release:
                uint button;
                if (v4) button = gdk_button_event_get_button(evt);
                else gdk_event_get_button(evt, &button);
                if (kind == InputEvent.Press && !_hasFocus) GrabFocus(_drawingArea);
                if (!_closed && _input.Button(kind == InputEvent.Press, button, position, mods, time) is { } e)
                    Events?.OnPointer(e);
                break;
        }
        return true;
    }

    void HandleKey(IntPtr evt, bool down, KeyModifiers mods, TimeSpan time)
    {
        uint code, keyval;
        if (ApiVersion == GtkApiVersion.Gtk4)
        {
            code = gdk_key_event_get_keycode(evt);
            keyval = gdk_key_event_get_keyval(evt);
        }
        else
        {
            ushort hardwareCode;
            gdk_event_get_keycode(evt, &hardwareCode);
            code = hardwareCode;
            gdk_event_get_keyval(evt, &keyval);
        }
        uint scalar = gdk_keyval_to_unicode(keyval);
        string? text = scalar == 0 ? null : char.ConvertFromUtf32((int)scalar);
        Events?.OnKey(_input.Key(down, code, keyval, text, mods, time));
        // 文本只由输入法的 commit 信号交付，避免组合输入和普通按键重复上屏。
        if (!_closed) gtk_im_context_filter_keypress(_imContext, evt);
    }

    void HandleScroll(IntPtr evt, KeyModifiers mods, TimeSpan time)
    {
        const int GDK_SCROLL_UP = 0, GDK_SCROLL_DOWN = 1, GDK_SCROLL_LEFT = 2, GDK_SCROLL_RIGHT = 3;
        const int GDK_SCROLL_SMOOTH = 4, GDK_SCROLL_UNIT_SURFACE = 1;
        Point? position = null;
        double dx = 0, dy = 0;
        bool pixels = false;
        int direction = GDK_SCROLL_SMOOTH;
        if (ApiVersion == GtkApiVersion.Gtk4)
        {
            // GTK 4.8 起滚轮也有单位和增量，直接读取以保留高分辨率滚轮的部分刻度。
            if (gdk_scroll_event_get_unit != null)
                pixels = gdk_scroll_event_get_unit(evt) == GDK_SCROLL_UNIT_SURFACE;
            else
                direction = gdk_scroll_event_get_direction(evt);
            if (direction == GDK_SCROLL_SMOOTH)
                gdk_scroll_event_get_deltas(evt, &dx, &dy);
        }
        else
        {
            double x, y;
            gdk_event_get_coords(evt, &x, &y);
            position = new Point((float)x, (float)y);
            if (gdk_event_get_scroll_direction(evt, &direction) == 0)
            {
                gdk_event_get_scroll_deltas(evt, &dx, &dy);
                direction = GDK_SCROLL_SMOOTH;
            }
        }

        switch (direction)
        {
            case GDK_SCROLL_UP: dy = -1; break;
            case GDK_SCROLL_DOWN: dy = 1; break;
            case GDK_SCROLL_LEFT: dx = -1; break;
            case GDK_SCROLL_RIGHT: dx = 1; break;
        }
        var device = scroll_event_device != null ? scroll_event_device(evt) : IntPtr.Zero;
        bool isStopEvent = scroll_event_is_stop != null && scroll_event_is_stop(evt) != 0;
        bool smoothOrPixels = ApiVersion == GtkApiVersion.Gtk4 && gdk_scroll_event_get_unit != null
            ? (pixels || isStopEvent)
            : direction == GDK_SCROLL_SMOOTH;
        bool touchpad = smoothOrPixels && device != IntPtr.Zero && gdk_device_get_source != null
            && GtkInput.IsTouchpad(ApiVersion == GtkApiVersion.Gtk4, gdk_device_get_source(device));
        bool stop = touchpad && isStopEvent;
        Events?.OnPointer(_input.Wheel(position, dx, dy, pixels, mods, time, touchpad, stop));
    }
}
