using System;

namespace AwAUI.Linux.Gtk.Interop;

internal static unsafe partial class GtkNative
{
    // 选用与实际 GdkSurface/GdkWindow 一致的后端。仅在首次选择文件时查找可选符号。
    internal static class FileChooser
    {
        static FileChooser() { }

        static readonly bool s_v4 = Version == GtkApiVersion.Gtk4;
        static readonly delegate* unmanaged[Cdecl]<IntPtr, nuint, int> s_isA =
            (delegate* unmanaged[Cdecl]<IntPtr, nuint, int>)Sym(s_gobjLib, "g_type_check_instance_is_a");
        static readonly delegate* unmanaged[Cdecl]<nuint> s_x11Type =
            (delegate* unmanaged[Cdecl]<nuint>)Sym(s_gtkLib, s_v4 ? "gdk_x11_surface_get_type" : "gdk_x11_window_get_type");
        static readonly delegate* unmanaged[Cdecl]<IntPtr, nuint> s_xid =
            (delegate* unmanaged[Cdecl]<IntPtr, nuint>)Sym(s_gtkLib, s_v4 ? "gdk_x11_surface_get_xid" : "gdk_x11_window_get_xid");
        static readonly delegate* unmanaged[Cdecl]<nuint> s_waylandType =
            (delegate* unmanaged[Cdecl]<nuint>)Sym(s_gtkLib, s_v4 ? "gdk_wayland_toplevel_get_type" : "gdk_wayland_window_get_type");
        static readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr> s_display =
            (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gtkLib, s_v4 ? "gdk_surface_get_display" : "gdk_window_get_display");
        static readonly delegate* unmanaged[Cdecl]<IntPtr, byte*, int> s_query =
            (delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)Sym(s_gtkLib, "gdk_wayland_display_query_registry");
        public static readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, int> Export =
            (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, int>)Sym(s_gtkLib, s_v4 ? "gdk_wayland_toplevel_export_handle" : "gdk_wayland_window_export_handle");
        public static readonly delegate* unmanaged[Cdecl]<IntPtr, void> Unexport =
            (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtkLib, s_v4 ? "gdk_wayland_toplevel_unexport_handle" : "gdk_wayland_window_unexport_handle");
        public static readonly delegate* unmanaged[Cdecl]<IntPtr, byte*, void> DropHandle =
            (delegate* unmanaged[Cdecl]<IntPtr, byte*, void>)Sym(s_gtkLib, "gdk_wayland_toplevel_drop_exported_handle");

        static readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr> s_surface =
            (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gtkLib, s_v4 ? "gtk_native_get_surface" : "gtk_widget_get_window");

        public static IntPtr Surface(IntPtr widget) => s_surface == null ? IntPtr.Zero : s_surface(widget);

        public static nuint Xid(IntPtr surface) =>
            s_isA != null && s_x11Type != null && s_xid != null && s_isA(surface, s_x11Type()) != 0 ? s_xid(surface) : 0;

        public static bool CanExport(IntPtr surface)
        {
            if (s_isA == null || s_waylandType == null || Export == null || (DropHandle == null && Unexport == null)
                || s_isA(surface, s_waylandType()) == 0) return false;

            // 缺少 xdg-foreign 时 GTK 3 会发出警告，先查 GDK 已缓存的全局接口。
            if (s_display == null || s_query == null) return true;
            IntPtr display = s_display(surface);
            if (display == IntPtr.Zero) return false;
            fixed (byte* v2 = "zxdg_exporter_v2\0"u8)
            fixed (byte* v1 = "zxdg_exporter_v1\0"u8)
                return s_query(display, v2) != 0 || s_query(display, v1) != 0;
        }
    }
}
