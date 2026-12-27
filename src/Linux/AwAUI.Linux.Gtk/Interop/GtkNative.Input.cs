using System;

namespace AwAUI.Linux.Gtk.Interop;

internal static unsafe partial class GtkNative
{
    // GTK3 / GTK4
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gdk_event_get_event_type;
    public static delegate* unmanaged[Cdecl]<uint, uint> gdk_keyval_to_unicode;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gtk_widget_has_focus;
    public static delegate* unmanaged[Cdecl]<IntPtr> gtk_im_multicontext_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, void> gtk_im_context_set_use_preedit;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gtk_im_context_focus_in;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gtk_im_context_focus_out;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> gtk_im_context_filter_keypress;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_object_unref;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> scroll_event_device;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> scroll_event_is_stop;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gdk_device_get_source;

    // GTK4
    static delegate* unmanaged[Cdecl]<IntPtr, int> gtk_widget_grab_focus_v4;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, void> gtk_widget_set_focusable;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> gtk_widget_add_controller;
    public static delegate* unmanaged[Cdecl]<IntPtr> gtk_event_controller_legacy_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, void> gtk_event_controller_set_propagation_phase;
    public static delegate* unmanaged[Cdecl]<IntPtr> gtk_event_controller_motion_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gtk_event_controller_motion_is_pointer;
    public static delegate* unmanaged[Cdecl]<IntPtr, double*, double*, void> gtk_native_get_surface_transform;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, Point*, Point*, int> gtk_widget_compute_point;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> gtk_im_context_set_client_widget;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint> gdk_event_get_modifier_state;
    public static delegate* unmanaged[Cdecl]<IntPtr, double*, double*, int> gdk_event_get_position;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint> gdk_button_event_get_button;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint> gdk_key_event_get_keycode;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint> gdk_key_event_get_keyval;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gdk_scroll_event_get_direction;
    public static delegate* unmanaged[Cdecl]<IntPtr, double*, double*, void> gdk_scroll_event_get_deltas;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gdk_scroll_event_get_unit;

    // GTK3
    static delegate* unmanaged[Cdecl]<IntPtr, void> gtk_widget_grab_focus_v3;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, void> gtk_widget_set_can_focus;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, void> gtk_widget_add_events;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, void> gtk_overlay_set_overlay_pass_through;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> gtk_widget_get_window;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gtk_widget_get_allocated_width;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gtk_widget_get_allocated_height;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> gtk_im_context_set_client_window;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint*, int> gdk_event_get_state;
    public static delegate* unmanaged[Cdecl]<IntPtr, double*, double*, int> gdk_event_get_coords;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint*, int> gdk_event_get_button;
    public static delegate* unmanaged[Cdecl]<IntPtr, ushort*, int> gdk_event_get_keycode;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint*, int> gdk_event_get_keyval;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, int> gdk_event_get_scroll_direction;
    public static delegate* unmanaged[Cdecl]<IntPtr, double*, double*, int> gdk_event_get_scroll_deltas;

    public static void GrabFocus(IntPtr widget)
    {
        if (Version == GtkApiVersion.Gtk4) gtk_widget_grab_focus_v4(widget);
        else gtk_widget_grab_focus_v3(widget);
    }

    static bool BindInputSymbols()
    {
        // GTK3 需要获取物理来源，GTK4 由事件设备直接提供。旧库缺少可选符号时保留原始滚轮路径。
        bool gtk4 = Version == GtkApiVersion.Gtk4;
        scroll_event_device = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gtkLib, gtk4 ? "gdk_event_get_device" : "gdk_event_get_source_device");
        scroll_event_is_stop = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, gtk4 ? "gdk_scroll_event_is_stop" : "gdk_event_is_scroll_stop_event");
        gdk_device_get_source = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, "gdk_device_get_source");
        gdk_event_get_event_type = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, "gdk_event_get_event_type");
        gdk_keyval_to_unicode = (delegate* unmanaged[Cdecl]<uint, uint>)Sym(s_gtkLib, "gdk_keyval_to_unicode");
        gtk_widget_has_focus = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, "gtk_widget_has_focus");
        gtk_im_multicontext_new = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_gtkLib, "gtk_im_multicontext_new");
        gtk_im_context_set_use_preedit = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Sym(s_gtkLib, "gtk_im_context_set_use_preedit");
        gtk_im_context_focus_in = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtkLib, "gtk_im_context_focus_in");
        gtk_im_context_focus_out = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtkLib, "gtk_im_context_focus_out");
        gtk_im_context_filter_keypress = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)Sym(s_gtkLib, "gtk_im_context_filter_keypress");
        g_object_unref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gobjLib, "g_object_unref");
        if (gdk_event_get_event_type == null || gdk_keyval_to_unicode == null || gtk_widget_has_focus == null
            || gtk_im_multicontext_new == null || gtk_im_context_set_use_preedit == null
            || gtk_im_context_focus_in == null || gtk_im_context_focus_out == null
            || gtk_im_context_filter_keypress == null || g_object_unref == null)
            return false;

        if (Version == GtkApiVersion.Gtk4)
        {
            gtk_widget_grab_focus_v4 = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, "gtk_widget_grab_focus");
            gtk_widget_set_focusable = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Sym(s_gtkLib, "gtk_widget_set_focusable");
            gtk_widget_add_controller = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_gtkLib, "gtk_widget_add_controller");
            gtk_event_controller_legacy_new = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_gtkLib, "gtk_event_controller_legacy_new");
            gtk_event_controller_set_propagation_phase = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Sym(s_gtkLib, "gtk_event_controller_set_propagation_phase");
            gtk_event_controller_motion_new = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_gtkLib, "gtk_event_controller_motion_new");
            gtk_event_controller_motion_is_pointer = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, "gtk_event_controller_motion_is_pointer");
            gtk_native_get_surface_transform = (delegate* unmanaged[Cdecl]<IntPtr, double*, double*, void>)Sym(s_gtkLib, "gtk_native_get_surface_transform");
            gtk_widget_compute_point = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, Point*, Point*, int>)Sym(s_gtkLib, "gtk_widget_compute_point");
            gtk_im_context_set_client_widget = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_gtkLib, "gtk_im_context_set_client_widget");
            gdk_event_get_modifier_state = (delegate* unmanaged[Cdecl]<IntPtr, uint>)Sym(s_gtkLib, "gdk_event_get_modifier_state");
            gdk_event_get_position = (delegate* unmanaged[Cdecl]<IntPtr, double*, double*, int>)Sym(s_gtkLib, "gdk_event_get_position");
            gdk_button_event_get_button = (delegate* unmanaged[Cdecl]<IntPtr, uint>)Sym(s_gtkLib, "gdk_button_event_get_button");
            gdk_key_event_get_keycode = (delegate* unmanaged[Cdecl]<IntPtr, uint>)Sym(s_gtkLib, "gdk_key_event_get_keycode");
            gdk_key_event_get_keyval = (delegate* unmanaged[Cdecl]<IntPtr, uint>)Sym(s_gtkLib, "gdk_key_event_get_keyval");
            gdk_scroll_event_get_direction = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, "gdk_scroll_event_get_direction");
            gdk_scroll_event_get_deltas = (delegate* unmanaged[Cdecl]<IntPtr, double*, double*, void>)Sym(s_gtkLib, "gdk_scroll_event_get_deltas");
            gdk_scroll_event_get_unit = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, "gdk_scroll_event_get_unit");
            return gtk_widget_grab_focus_v4 != null && gtk_widget_set_focusable != null && gtk_widget_add_controller != null
                && gtk_event_controller_legacy_new != null && gtk_event_controller_set_propagation_phase != null
                && gtk_event_controller_motion_new != null && gtk_event_controller_motion_is_pointer != null
                && gtk_native_get_surface_transform != null && gtk_widget_compute_point != null
                && gtk_im_context_set_client_widget != null && gdk_event_get_modifier_state != null
                && gdk_event_get_position != null && gdk_button_event_get_button != null
                && gdk_key_event_get_keycode != null && gdk_key_event_get_keyval != null
                && gdk_scroll_event_get_direction != null && gdk_scroll_event_get_deltas != null;
        }

        gtk_widget_grab_focus_v3 = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtkLib, "gtk_widget_grab_focus");
        gtk_widget_set_can_focus = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Sym(s_gtkLib, "gtk_widget_set_can_focus");
        gtk_widget_add_events = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Sym(s_gtkLib, "gtk_widget_add_events");
        gtk_overlay_set_overlay_pass_through = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, void>)Sym(s_gtkLib, "gtk_overlay_set_overlay_pass_through");
        gtk_widget_get_window = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gtkLib, "gtk_widget_get_window");
        gtk_widget_get_allocated_width = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, "gtk_widget_get_allocated_width");
        gtk_widget_get_allocated_height = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, "gtk_widget_get_allocated_height");
        gtk_im_context_set_client_window = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_gtkLib, "gtk_im_context_set_client_window");
        gdk_event_get_state = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)Sym(s_gtkLib, "gdk_event_get_state");
        gdk_event_get_coords = (delegate* unmanaged[Cdecl]<IntPtr, double*, double*, int>)Sym(s_gtkLib, "gdk_event_get_coords");
        gdk_event_get_button = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)Sym(s_gtkLib, "gdk_event_get_button");
        gdk_event_get_keycode = (delegate* unmanaged[Cdecl]<IntPtr, ushort*, int>)Sym(s_gtkLib, "gdk_event_get_keycode");
        gdk_event_get_keyval = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)Sym(s_gtkLib, "gdk_event_get_keyval");
        gdk_event_get_scroll_direction = (delegate* unmanaged[Cdecl]<IntPtr, int*, int>)Sym(s_gtkLib, "gdk_event_get_scroll_direction");
        gdk_event_get_scroll_deltas = (delegate* unmanaged[Cdecl]<IntPtr, double*, double*, int>)Sym(s_gtkLib, "gdk_event_get_scroll_deltas");
        return gtk_widget_grab_focus_v3 != null && gtk_widget_set_can_focus != null && gtk_widget_add_events != null
            && gtk_overlay_set_overlay_pass_through != null && gtk_widget_get_window != null
            && gtk_widget_get_allocated_width != null && gtk_widget_get_allocated_height != null
            && gtk_im_context_set_client_window != null && gdk_event_get_state != null
            && gdk_event_get_coords != null && gdk_event_get_button != null
            && gdk_event_get_keycode != null && gdk_event_get_keyval != null
            && gdk_event_get_scroll_direction != null && gdk_event_get_scroll_deltas != null;
    }
}
