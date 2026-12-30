using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AwAUI.Linux.Gtk.Interop;

/// <summary>运行时动态探测到的系统 GTK 版本。</summary>
public enum GtkApiVersion
{
    None = 0,
    Gtk3 = 3,
    Gtk4 = 4,
}

/// <summary>
/// 轻量 GTK4/GTK3 + GLib + Cairo 裸动态加载互操作（design/31 §4.3）：
/// 仅绑定窗口壳、输入、DrawingArea 软件帧缓冲绘制与 GtkOverlay/GtkFixed 原生子控件承载所需的最小符号集。
/// </summary>
internal static unsafe partial class GtkNative
{
    const int RTLD_LAZY = 0x1;
    const int RTLD_GLOBAL = 0x100;

    [DllImport("libdl.so.2", EntryPoint = "dlopen")] static extern IntPtr DlOpen2(byte* path, int flags);
    [DllImport("libdl.so.2", EntryPoint = "dlsym")] static extern IntPtr DlSym2(IntPtr handle, byte* name);
    [DllImport("libc.so.6", EntryPoint = "dlopen")] static extern IntPtr DlOpenC(byte* path, int flags);
    [DllImport("libc.so.6", EntryPoint = "dlsym")] static extern IntPtr DlSymC(IntPtr handle, byte* name);

    static readonly object s_gate = new();
    static bool s_probed;
    static bool s_useLibC;
    static IntPtr s_gtkLib;
    static IntPtr s_glibLib;
    static IntPtr s_gobjLib;
    static IntPtr s_cairoLib;

    public static GtkApiVersion Version { get; private set; }

    // GLib / GObject
    public static delegate* unmanaged[Cdecl]<IntPtr> g_main_context_default;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int> g_main_context_iteration;
    public static delegate* unmanaged[Cdecl]<IntPtr> g_main_context_wakeup_ptr;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_main_context_wakeup;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint> g_idle_add;
    public static delegate* unmanaged[Cdecl]<uint, IntPtr, IntPtr, uint> g_timeout_add;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr, IntPtr, IntPtr, int, ulong> g_signal_connect_data;
    public static delegate* unmanaged[Cdecl]<IntPtr, ulong, void> g_signal_handler_disconnect;

    // GTK
    public static delegate* unmanaged[Cdecl]<int> gtk_init_check_v4;
    public static delegate* unmanaged[Cdecl]<int*, IntPtr*, int> gtk_init_check_v3;
    public static delegate* unmanaged[Cdecl]<IntPtr> gtk_window_new_v4;
    public static delegate* unmanaged[Cdecl]<int, IntPtr> gtk_window_new_v3;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, void> gtk_window_set_title;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, void> gtk_window_set_default_size;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gtk_window_present;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gtk_window_destroy;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gtk_widget_destroy;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> gtk_window_set_child;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> gtk_container_add;
    public static delegate* unmanaged[Cdecl]<IntPtr> gtk_overlay_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> gtk_overlay_set_child;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> gtk_overlay_add_overlay;
    public static delegate* unmanaged[Cdecl]<IntPtr> gtk_fixed_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, double, double, void> gtk_fixed_put_v4;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, void> gtk_fixed_put_v3;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, double, double, void> gtk_fixed_move_v4;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, void> gtk_fixed_move_v3;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> gtk_fixed_remove;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> gtk_container_remove;
    public static delegate* unmanaged[Cdecl]<IntPtr> gtk_drawing_area_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, void> gtk_drawing_area_set_draw_func;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, void> gtk_widget_set_size_request;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, void> gtk_widget_set_visible;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gtk_widget_show_all;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gtk_widget_queue_draw;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gtk_widget_get_scale_factor;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, uint> gtk_widget_add_tick_callback;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint, void> gtk_widget_remove_tick_callback;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> gtk_native_get_surface;
    public static delegate* unmanaged[Cdecl]<IntPtr, double> gdk_surface_get_scale;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> gdk_surface_set_input_region;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, void> gdk_window_input_shape_combine_region;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int*, int*, int> gtk_widget_translate_coordinates;
    public static delegate* unmanaged[Cdecl]<IntPtr> cairo_region_create;
    public static delegate* unmanaged[Cdecl]<IntPtr, PixelRect*, int> cairo_region_union_rectangle;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> cairo_region_destroy;

    public static bool SupportsInputRegion =>
        gtk_widget_queue_draw != null && cairo_region_create != null && cairo_region_union_rectangle != null && cairo_region_destroy != null
        && (Version == GtkApiVersion.Gtk4
            ? gtk_native_get_surface != null && gtk_native_get_surface_transform != null
                && gtk_widget_compute_point != null && gdk_surface_set_input_region != null
            : gtk_widget_get_window != null && gtk_widget_translate_coordinates != null && gdk_window_input_shape_combine_region != null);
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gtk_widget_get_width;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gtk_widget_get_height;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, void> gtk_widget_set_overflow;

    // Cairo
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, int, int, IntPtr> cairo_image_surface_create_for_data;
    public static delegate* unmanaged[Cdecl]<IntPtr, double, double, void> cairo_scale;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, double, double, void> cairo_set_source_surface;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> cairo_paint;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> cairo_surface_destroy;

    public static bool EnsureLoaded()
    {
        if (s_probed) return Version != GtkApiVersion.None;
        lock (s_gate)
        {
            if (s_probed) return Version != GtkApiVersion.None;
            s_probed = true;
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return false;

            s_glibLib = TryDlOpen("libglib-2.0.so.0");
            s_gobjLib = TryDlOpen("libgobject-2.0.so.0");
            s_cairoLib = TryDlOpen("libcairo.so.2");
            if (s_glibLib == IntPtr.Zero || s_gobjLib == IntPtr.Zero) return false;

            s_gtkLib = TryDlOpen("libgtk-4.so.1");
            if (s_gtkLib != IntPtr.Zero)
            {
                Version = GtkApiVersion.Gtk4;
            }
            else
            {
                s_gtkLib = TryDlOpen("libgtk-3.so.0");
                if (s_gtkLib != IntPtr.Zero) Version = GtkApiVersion.Gtk3;
            }
            if (Version == GtkApiVersion.None) return false;

            BindSymbols();
            if (!ValidateRequiredSymbols() || !BindInputSymbols())
            {
                Version = GtkApiVersion.None;
                return false;
            }
            BindDragDropSymbols();
            return true;
        }
    }

    static bool ValidateRequiredSymbols()
    {
        if (g_main_context_default == null || g_main_context_iteration == null || g_signal_connect_data == null)
            return false;
        if (gtk_window_set_title == null || gtk_window_set_default_size == null || gtk_window_present == null
            || gtk_overlay_new == null || gtk_overlay_add_overlay == null || gtk_fixed_new == null
            || gtk_widget_add_tick_callback == null || gtk_widget_remove_tick_callback == null
            || gtk_drawing_area_new == null || gtk_widget_set_size_request == null || gtk_widget_set_visible == null)
            return false;
        return Version == GtkApiVersion.Gtk4
            ? gtk_init_check_v4 != null && gtk_window_new_v4 != null && gtk_window_set_child != null
              && gtk_overlay_set_child != null && gtk_fixed_put_v4 != null && gtk_fixed_move_v4 != null
            : gtk_init_check_v3 != null && gtk_window_new_v3 != null && gtk_container_add != null
              && gtk_fixed_put_v3 != null && gtk_fixed_move_v3 != null;
    }

    static void BindSymbols()
    {
        g_main_context_default = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_glibLib, "g_main_context_default");
        g_main_context_iteration = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)Sym(s_glibLib, "g_main_context_iteration");
        g_main_context_wakeup = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_glibLib, "g_main_context_wakeup");
        g_idle_add = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint>)Sym(s_glibLib, "g_idle_add");
        g_timeout_add = (delegate* unmanaged[Cdecl]<uint, IntPtr, IntPtr, uint>)Sym(s_glibLib, "g_timeout_add");
        g_signal_connect_data = (delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr, IntPtr, IntPtr, int, ulong>)Sym(s_gobjLib, "g_signal_connect_data");
        g_signal_handler_disconnect = (delegate* unmanaged[Cdecl]<IntPtr, ulong, void>)Sym(s_gobjLib, "g_signal_handler_disconnect");

        gtk_window_set_title = (delegate* unmanaged[Cdecl]<IntPtr, byte*, void>)Sym(s_gtkLib, "gtk_window_set_title");
        gtk_window_set_default_size = (delegate* unmanaged[Cdecl]<IntPtr, int, int, void>)Sym(s_gtkLib, "gtk_window_set_default_size");
        gtk_window_present = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtkLib, "gtk_window_present");
        gtk_overlay_new = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_gtkLib, "gtk_overlay_new");
        gtk_overlay_add_overlay = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_gtkLib, "gtk_overlay_add_overlay");
        gtk_fixed_new = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_gtkLib, "gtk_fixed_new");
        gtk_drawing_area_new = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_gtkLib, "gtk_drawing_area_new");
        gtk_widget_set_size_request = (delegate* unmanaged[Cdecl]<IntPtr, int, int, void>)Sym(s_gtkLib, "gtk_widget_set_size_request");
        gtk_widget_set_visible = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Sym(s_gtkLib, "gtk_widget_set_visible");
        gtk_widget_queue_draw = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtkLib, "gtk_widget_queue_draw");
        gtk_widget_add_tick_callback = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, uint>)Sym(s_gtkLib, "gtk_widget_add_tick_callback");
        gtk_widget_remove_tick_callback = (delegate* unmanaged[Cdecl]<IntPtr, uint, void>)Sym(s_gtkLib, "gtk_widget_remove_tick_callback");
        gtk_widget_get_scale_factor = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, "gtk_widget_get_scale_factor");

        if (Version == GtkApiVersion.Gtk4)
        {
            gtk_native_get_surface = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gtkLib, "gtk_native_get_surface");
            gdk_surface_set_input_region = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_gtkLib, "gdk_surface_set_input_region");
            gdk_surface_get_scale = (delegate* unmanaged[Cdecl]<IntPtr, double>)Sym(s_gtkLib, "gdk_surface_get_scale");
            gtk_init_check_v4 = (delegate* unmanaged[Cdecl]<int>)Sym(s_gtkLib, "gtk_init_check");
            gtk_window_new_v4 = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_gtkLib, "gtk_window_new");
            gtk_window_destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtkLib, "gtk_window_destroy");
            gtk_window_set_child = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_gtkLib, "gtk_window_set_child");
            gtk_overlay_set_child = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_gtkLib, "gtk_overlay_set_child");
            gtk_fixed_put_v4 = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, double, double, void>)Sym(s_gtkLib, "gtk_fixed_put");
            gtk_fixed_move_v4 = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, double, double, void>)Sym(s_gtkLib, "gtk_fixed_move");
            gtk_fixed_remove = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_gtkLib, "gtk_fixed_remove");
            gtk_drawing_area_set_draw_func = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, void>)Sym(s_gtkLib, "gtk_drawing_area_set_draw_func");
            gtk_widget_get_width = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, "gtk_widget_get_width");
            gtk_widget_get_height = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gtkLib, "gtk_widget_get_height");
            gtk_widget_set_overflow = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Sym(s_gtkLib, "gtk_widget_set_overflow");
        }
        else
        {
            gtk_init_check_v3 = (delegate* unmanaged[Cdecl]<int*, IntPtr*, int>)Sym(s_gtkLib, "gtk_init_check");
            gtk_widget_translate_coordinates = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, int*, int*, int>)Sym(s_gtkLib, "gtk_widget_translate_coordinates");
            gdk_window_input_shape_combine_region = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, void>)Sym(s_gtkLib, "gdk_window_input_shape_combine_region");
            gtk_window_new_v3 = (delegate* unmanaged[Cdecl]<int, IntPtr>)Sym(s_gtkLib, "gtk_window_new");
            gtk_widget_destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtkLib, "gtk_widget_destroy");
            gtk_container_add = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_gtkLib, "gtk_container_add");
            gtk_container_remove = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_gtkLib, "gtk_container_remove");
            gtk_fixed_put_v3 = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, void>)Sym(s_gtkLib, "gtk_fixed_put");
            gtk_fixed_move_v3 = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, void>)Sym(s_gtkLib, "gtk_fixed_move");
            gtk_widget_show_all = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtkLib, "gtk_widget_show_all");
        }

        if (s_cairoLib != IntPtr.Zero)
        {
            cairo_image_surface_create_for_data = (delegate* unmanaged[Cdecl]<IntPtr, int, int, int, int, IntPtr>)Sym(s_cairoLib, "cairo_image_surface_create_for_data");
            cairo_scale = (delegate* unmanaged[Cdecl]<IntPtr, double, double, void>)Sym(s_cairoLib, "cairo_scale");
            cairo_set_source_surface = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, double, double, void>)Sym(s_cairoLib, "cairo_set_source_surface");
            cairo_paint = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_cairoLib, "cairo_paint");
            cairo_region_create = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_cairoLib, "cairo_region_create");
            cairo_region_union_rectangle = (delegate* unmanaged[Cdecl]<IntPtr, PixelRect*, int>)Sym(s_cairoLib, "cairo_region_union_rectangle");
            cairo_region_destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_cairoLib, "cairo_region_destroy");
            cairo_surface_destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_cairoLib, "cairo_surface_destroy");
        }
    }

    static IntPtr TryDlOpen(string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            if (!s_useLibC)
            {
                try { return DlOpen2(p, RTLD_LAZY | RTLD_GLOBAL); }
                catch (DllNotFoundException) { s_useLibC = true; }
            }
            try { return DlOpenC(p, RTLD_LAZY | RTLD_GLOBAL); }
            catch { return IntPtr.Zero; }
        }
    }

    static IntPtr Sym(IntPtr lib, string name)
    {
        if (lib == IntPtr.Zero) return IntPtr.Zero;
        var bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = bytes)
            return s_useLibC ? DlSymC(lib, p) : DlSym2(lib, p);
    }
}
