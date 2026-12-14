using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Linux.Gtk.Interop;

namespace AwAUI.WebView.Linux.Interop;

/// <summary>WebKitGTK 动态库探测顺序（纯逻辑，跨平台可测）。</summary>
public static class WebKitGtkLibraryResolver
{
    public const string WebKitGtk6 = "libwebkitgtk-6.0.so.4";
    public const string WebKit2Gtk41 = "libwebkit2gtk-4.1.so.0";
    public const string WebKit2Gtk40 = "libwebkit2gtk-4.0.so.37";

    /// <summary>
    /// 按宿主 GTK 版本返回匹配的 WebKitGTK 候选库顺序：
    /// GTK4 宿主只匹配 WebKitGTK 6.0；GTK3 或 X11 嵌入优先 4.1 并回退 4.0（防止混载 GTK3/GTK4 符号冲突）。
    /// </summary>
    public static IReadOnlyList<string> GetCandidateLibraries(GtkApiVersion hostGtkVersion) => hostGtkVersion switch
    {
        GtkApiVersion.Gtk4 => new[] { WebKitGtk6 },
        GtkApiVersion.Gtk3 => new[] { WebKit2Gtk41, WebKit2Gtk40 },
        _ => new[] { WebKitGtk6, WebKit2Gtk41, WebKit2Gtk40 },
    };
}

[StructLayout(LayoutKind.Sequential)]
internal struct GdkRGBA
{
    public double Red, Green, Blue, Alpha;
}

/// <summary>WebKitGTK 6.0 / WebKit2GTK 4.1 裸 <c>dlopen / dlsym</c> 互操作表。</summary>
internal static unsafe class WebKitGtkNative
{
    const int RTLD_LAZY = 0x1;
    const int RTLD_GLOBAL = 0x100;

    [DllImport("libdl.so.2", EntryPoint = "dlopen")] static extern IntPtr DlOpen2(byte* path, int flags);
    [DllImport("libdl.so.2", EntryPoint = "dlsym")] static extern IntPtr DlSym2(IntPtr handle, byte* name);
    [DllImport("libc.so.6", EntryPoint = "dlopen")] static extern IntPtr DlOpenC(byte* path, int flags);
    [DllImport("libc.so.6", EntryPoint = "dlsym")] static extern IntPtr DlSymC(IntPtr handle, byte* name);

    static readonly object s_gate = new();
    static bool s_useLibC;
    static IntPtr s_wkLib;
    static IntPtr s_glibLib;
    static IntPtr s_gobjLib;
    static IntPtr s_gtk3Lib;
    static IntPtr s_gdk3Lib;
    static IntPtr s_cairoLib;

    public static string? LoadedLibraryName { get; private set; }
    public static bool IsWebKit6 => string.Equals(LoadedLibraryName, WebKitGtkLibraryResolver.WebKitGtk6, StringComparison.Ordinal);

    // GLib / GObject
    public static delegate* unmanaged[Cdecl]<IntPtr> g_main_context_default;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int> g_main_context_iteration;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr, IntPtr, IntPtr, int, ulong> g_signal_connect_data;
    public static delegate* unmanaged[Cdecl]<IntPtr, ulong, void> g_signal_handler_disconnect;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> g_object_ref_sink;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_object_unref;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_free;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_error_free;

    // GTK3 X11 嵌入辅助（仅 X11 路径）
    public static delegate* unmanaged[Cdecl]<byte*, void> gdk_set_allowed_backends;
    public static delegate* unmanaged[Cdecl]<IntPtr> gdk_display_get_default;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gdk_display_sync;
    public static delegate* unmanaged[Cdecl]<int*, IntPtr*, int> gtk_init_check;
    public static delegate* unmanaged[Cdecl]<int, IntPtr> gtk_window_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> gtk_container_add;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gtk_widget_realize;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gtk_widget_show_all;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gtk_widget_destroy;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> gtk_widget_get_window;
    public static delegate* unmanaged[Cdecl]<IntPtr, ulong> gdk_x11_window_get_xid;

    // WebKitGTK
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> webkit_web_view_get_user_content_manager;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> webkit_user_content_manager_add_script;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, int> webkit_user_content_manager_register_script_message_handler_v4;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, byte*, int> webkit_user_content_manager_register_script_message_handler_v6;
    public static delegate* unmanaged[Cdecl]<byte*, int, int, IntPtr, IntPtr, IntPtr> webkit_user_script_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> webkit_user_script_unref;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> webkit_javascript_result_get_js_value;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint, byte*> jsc_value_to_json;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*> jsc_value_to_string;

    public static delegate* unmanaged[Cdecl]<IntPtr> webkit_web_view_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> webkit_web_view_get_settings;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, void> webkit_web_view_load_uri;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, byte*, void> webkit_web_view_load_html;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> webkit_web_view_go_back;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> webkit_web_view_go_forward;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> webkit_web_view_can_go_back;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> webkit_web_view_can_go_forward;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> webkit_web_view_reload;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> webkit_web_view_stop_loading;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, IntPtr, IntPtr, IntPtr, void> webkit_web_view_get_snapshot;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, IntPtr> webkit_web_view_get_snapshot_finish;
    public static delegate* unmanaged[Cdecl]<IntPtr, double, void> webkit_web_view_set_zoom_level;
    public static delegate* unmanaged[Cdecl]<IntPtr, GdkRGBA*, void> webkit_web_view_set_background_color;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*> webkit_web_view_get_uri;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*> webkit_web_view_get_title;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, nint, byte*, byte*, IntPtr, IntPtr, IntPtr, void> webkit_web_view_evaluate_javascript;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, IntPtr> webkit_web_view_evaluate_javascript_finish;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr, IntPtr, IntPtr, void> webkit_web_view_run_javascript;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, IntPtr> webkit_web_view_run_javascript_finish;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> webkit_javascript_result_unref;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> webkit_web_view_get_inspector;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> webkit_web_inspector_show;

    public static delegate* unmanaged[Cdecl]<IntPtr, int, void> webkit_settings_set_enable_javascript;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, void> webkit_settings_set_enable_developer_extras;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, void> webkit_settings_set_user_agent;

    // Cairo（WebKitGTK 快照返回 cairo_surface_t）
    public static delegate* unmanaged[Cdecl]<IntPtr, int> cairo_surface_status;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> cairo_surface_destroy;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> cairo_image_surface_get_width;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> cairo_image_surface_get_height;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> cairo_image_surface_get_stride;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> cairo_image_surface_get_format;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> cairo_image_surface_get_data;

    public static bool SupportsSnapshot =>
        s_wkLib != IntPtr.Zero
        && webkit_web_view_get_snapshot != null
        && webkit_web_view_get_snapshot_finish != null
        && cairo_surface_status != null
        && cairo_surface_destroy != null
        && cairo_image_surface_get_width != null
        && cairo_image_surface_get_height != null
        && cairo_image_surface_get_stride != null
        && cairo_image_surface_get_format != null
        && cairo_image_surface_get_data != null;

    public static bool EnsureLoaded(GtkApiVersion hostGtkVersion)
    {
        lock (s_gate)
        {
            if (s_wkLib != IntPtr.Zero)
            {
                // 防止 GTK4 与 GTK3 宿主混用不匹配的已加载 WebKit 库
                if (hostGtkVersion == GtkApiVersion.Gtk4 && !IsWebKit6) return false;
                if (hostGtkVersion == GtkApiVersion.Gtk3 && IsWebKit6) return false;
                return ValidateRequiredSymbols(hostGtkVersion);
            }
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return false;

            s_glibLib = TryDlOpen("libglib-2.0.so.0");
            s_gobjLib = TryDlOpen("libgobject-2.0.so.0");
            s_cairoLib = TryDlOpen("libcairo.so.2");
            if (s_glibLib == IntPtr.Zero || s_gobjLib == IntPtr.Zero) return false;

            var candidates = WebKitGtkLibraryResolver.GetCandidateLibraries(hostGtkVersion);
            for (int i = 0; i < candidates.Count; i++)
            {
                IntPtr h = TryDlOpen(candidates[i]);
                if (h != IntPtr.Zero)
                {
                    s_wkLib = h;
                    LoadedLibraryName = candidates[i];
                    break;
                }
            }
            if (s_wkLib == IntPtr.Zero) return false;

            if (!IsWebKit6)
            {
                s_gtk3Lib = TryDlOpen("libgtk-3.so.0");
                s_gdk3Lib = TryDlOpen("libgdk-3.so.0");
            }

            BindSymbols();
            return ValidateRequiredSymbols(hostGtkVersion);
        }
    }

    static bool ValidateRequiredSymbols(GtkApiVersion hostGtkVersion)
    {
        if (g_main_context_default == null || g_main_context_iteration == null
            || webkit_web_view_new == null || webkit_web_view_load_uri == null || webkit_web_view_load_html == null)
            return false;
        if (hostGtkVersion == GtkApiVersion.Gtk3 && !IsWebKit6)
        {
            if (gtk_window_new == null || gtk_container_add == null || gtk_widget_realize == null
                || gtk_widget_show_all == null || gtk_widget_get_window == null)
                return false;
        }
        return true;
    }

    static void BindSymbols()
    {
        g_main_context_default = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_glibLib, "g_main_context_default");
        g_main_context_iteration = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)Sym(s_glibLib, "g_main_context_iteration");
        g_free = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_glibLib, "g_free");
        g_error_free = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_glibLib, "g_error_free");
        g_signal_connect_data = (delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr, IntPtr, IntPtr, int, ulong>)Sym(s_gobjLib, "g_signal_connect_data");
        g_signal_handler_disconnect = (delegate* unmanaged[Cdecl]<IntPtr, ulong, void>)Sym(s_gobjLib, "g_signal_handler_disconnect");
        g_object_ref_sink = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gobjLib, "g_object_ref_sink");
        g_object_unref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gobjLib, "g_object_unref");

        if (s_gtk3Lib != IntPtr.Zero)
        {
            gtk_init_check = (delegate* unmanaged[Cdecl]<int*, IntPtr*, int>)Sym(s_gtk3Lib, "gtk_init_check");
            gtk_window_new = (delegate* unmanaged[Cdecl]<int, IntPtr>)Sym(s_gtk3Lib, "gtk_window_new");
            gtk_container_add = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_gtk3Lib, "gtk_container_add");
            gtk_widget_realize = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtk3Lib, "gtk_widget_realize");
            gtk_widget_show_all = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtk3Lib, "gtk_widget_show_all");
            gtk_widget_destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtk3Lib, "gtk_widget_destroy");
            gtk_widget_get_window = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gtk3Lib, "gtk_widget_get_window");
        }
        if (s_gdk3Lib != IntPtr.Zero)
        {
            gdk_set_allowed_backends = (delegate* unmanaged[Cdecl]<byte*, void>)Sym(s_gdk3Lib, "gdk_set_allowed_backends");
            gdk_display_get_default = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_gdk3Lib, "gdk_display_get_default");
            gdk_display_sync = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gdk3Lib, "gdk_display_sync");
            gdk_x11_window_get_xid = (delegate* unmanaged[Cdecl]<IntPtr, ulong>)Sym(s_gdk3Lib, "gdk_x11_window_get_xid");
        }

        webkit_web_view_get_user_content_manager = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_wkLib, "webkit_web_view_get_user_content_manager");
        webkit_user_content_manager_add_script = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_wkLib, "webkit_user_content_manager_add_script");
        webkit_user_content_manager_register_script_message_handler_v4 = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int>)Sym(s_wkLib, "webkit_user_content_manager_register_script_message_handler");
        webkit_user_content_manager_register_script_message_handler_v6 = (delegate* unmanaged[Cdecl]<IntPtr, byte*, byte*, int>)Sym(s_wkLib, "webkit_user_content_manager_register_script_message_handler");
        webkit_user_script_new = (delegate* unmanaged[Cdecl]<byte*, int, int, IntPtr, IntPtr, IntPtr>)Sym(s_wkLib, "webkit_user_script_new");
        webkit_user_script_unref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_wkLib, "webkit_user_script_unref");
        webkit_javascript_result_get_js_value = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_wkLib, "webkit_javascript_result_get_js_value");
        webkit_javascript_result_unref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_wkLib, "webkit_javascript_result_unref");
        jsc_value_to_json = (delegate* unmanaged[Cdecl]<IntPtr, uint, byte*>)Sym(s_wkLib, "jsc_value_to_json");
        jsc_value_to_string = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)Sym(s_wkLib, "jsc_value_to_string");

        webkit_web_view_new = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_wkLib, "webkit_web_view_new");
        webkit_web_view_get_settings = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_wkLib, "webkit_web_view_get_settings");
        webkit_web_view_load_uri = (delegate* unmanaged[Cdecl]<IntPtr, byte*, void>)Sym(s_wkLib, "webkit_web_view_load_uri");
        webkit_web_view_load_html = (delegate* unmanaged[Cdecl]<IntPtr, byte*, byte*, void>)Sym(s_wkLib, "webkit_web_view_load_html");
        webkit_web_view_go_back = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_wkLib, "webkit_web_view_go_back");
        webkit_web_view_go_forward = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_wkLib, "webkit_web_view_go_forward");
        webkit_web_view_can_go_back = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_wkLib, "webkit_web_view_can_go_back");
        webkit_web_view_can_go_forward = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_wkLib, "webkit_web_view_can_go_forward");
        webkit_web_view_reload = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_wkLib, "webkit_web_view_reload");
        webkit_web_view_stop_loading = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_wkLib, "webkit_web_view_stop_loading");
        webkit_web_view_get_snapshot = (delegate* unmanaged[Cdecl]<IntPtr, int, int, IntPtr, IntPtr, IntPtr, void>)Sym(s_wkLib, "webkit_web_view_get_snapshot");
        webkit_web_view_get_snapshot_finish = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, IntPtr>)Sym(s_wkLib, "webkit_web_view_get_snapshot_finish");
        webkit_web_view_set_zoom_level = (delegate* unmanaged[Cdecl]<IntPtr, double, void>)Sym(s_wkLib, "webkit_web_view_set_zoom_level");
        webkit_web_view_set_background_color = (delegate* unmanaged[Cdecl]<IntPtr, GdkRGBA*, void>)Sym(s_wkLib, "webkit_web_view_set_background_color");
        webkit_web_view_get_uri = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)Sym(s_wkLib, "webkit_web_view_get_uri");
        webkit_web_view_get_title = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)Sym(s_wkLib, "webkit_web_view_get_title");
        webkit_web_view_evaluate_javascript = (delegate* unmanaged[Cdecl]<IntPtr, byte*, nint, byte*, byte*, IntPtr, IntPtr, IntPtr, void>)Sym(s_wkLib, "webkit_web_view_evaluate_javascript");
        webkit_web_view_evaluate_javascript_finish = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, IntPtr>)Sym(s_wkLib, "webkit_web_view_evaluate_javascript_finish");
        webkit_web_view_run_javascript = (delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr, IntPtr, IntPtr, void>)Sym(s_wkLib, "webkit_web_view_run_javascript");
        webkit_web_view_run_javascript_finish = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, IntPtr>)Sym(s_wkLib, "webkit_web_view_run_javascript_finish");
        webkit_web_view_get_inspector = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_wkLib, "webkit_web_view_get_inspector");
        webkit_web_inspector_show = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_wkLib, "webkit_web_inspector_show");

        webkit_settings_set_enable_javascript = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Sym(s_wkLib, "webkit_settings_set_enable_javascript");
        webkit_settings_set_enable_developer_extras = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Sym(s_wkLib, "webkit_settings_set_enable_developer_extras");
        webkit_settings_set_user_agent = (delegate* unmanaged[Cdecl]<IntPtr, byte*, void>)Sym(s_wkLib, "webkit_settings_set_user_agent");

        if (s_cairoLib != IntPtr.Zero)
        {
            cairo_surface_status = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_cairoLib, "cairo_surface_status");
            cairo_surface_destroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_cairoLib, "cairo_surface_destroy");
            cairo_image_surface_get_width = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_cairoLib, "cairo_image_surface_get_width");
            cairo_image_surface_get_height = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_cairoLib, "cairo_image_surface_get_height");
            cairo_image_surface_get_stride = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_cairoLib, "cairo_image_surface_get_stride");
            cairo_image_surface_get_format = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_cairoLib, "cairo_image_surface_get_format");
            cairo_image_surface_get_data = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_cairoLib, "cairo_image_surface_get_data");
        }
    }

    public static string ReadUtf8(byte* ptr)
    {
        if (ptr is null) return string.Empty;
        int len = 0;
        while (ptr[len] != 0) len++;
        if (len == 0) return string.Empty;
#if NET8_0_OR_GREATER
        return Encoding.UTF8.GetString(ptr, len);
#else
        var buf = new byte[len];
        Marshal.Copy((IntPtr)ptr, buf, 0, len);
        return Encoding.UTF8.GetString(buf);
#endif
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
