using System;
using System.Collections.Generic;
using System.IO;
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
internal struct GTypeQuery
{
    public nuint Type;
    public IntPtr TypeName;
    public uint ClassSize;
    public uint InstanceSize;
}

/// <summary>Linux WebKit GLib API 与 GTK 宿主的动态互操作表。同一进程只加载一种 WebKit 端口。</summary>
internal static unsafe class WebKitGtkNative
{
    const int RTLD_LAZY = 0x1;
    const int RTLD_NOW = 0x2;
    const int RTLD_GLOBAL = 0x100;

    [DllImport("libdl.so.2", EntryPoint = "dlopen")] static extern IntPtr DlOpen2(byte* path, int flags);
    [DllImport("libdl.so.2", EntryPoint = "dlerror")] static extern byte* DlError2();
    [DllImport("libdl.so.2", EntryPoint = "dlsym")] static extern IntPtr DlSym2(IntPtr handle, byte* name);
    [DllImport("libc.so.6", EntryPoint = "dlopen")] static extern IntPtr DlOpenC(byte* path, int flags);
    [DllImport("libc.so.6", EntryPoint = "dlerror")] static extern byte* DlErrorC();
    [DllImport("libc.so.6", EntryPoint = "dlsym")] static extern IntPtr DlSymC(IntPtr handle, byte* name);

    static readonly object s_gate = new();
    static bool s_useLibC;
    static bool s_bound;
    static IntPtr s_wkLib;
    static IntPtr s_glibLib;
    static IntPtr s_gobjLib;
    static IntPtr s_gioLib;
    static IntPtr s_gtk3Lib;
    static IntPtr s_gdk3Lib;
    static IntPtr s_cairoLib;

    public static string? LoadedLibraryName { get; private set; }
    internal static string? WpeLoadError { get; private set; }
    public static bool IsWpe => LoadedLibraryName == WpeNative.Library;
    internal static bool SupportsWpeScreenTiming => IsWpe && WpeNative.HasScreenTiming(s_wkLib);
    public static bool UsesJscValues => IsWpe || IsWebKit6;
    public static bool IsWebKit6 => string.Equals(LoadedLibraryName, WebKitGtkLibraryResolver.WebKitGtk6, StringComparison.Ordinal);

    // GLib / GObject
    public static delegate* unmanaged[Cdecl]<IntPtr> g_main_context_default;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int> g_main_context_iteration;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> g_main_context_acquire;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_main_context_release;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, int> g_main_context_prepare;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int*, void*, int, int> g_main_context_query;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, void*, int, int> g_main_context_check;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_main_context_dispatch;

    public static bool SupportsGlibMainContextPoll =>
        g_main_context_default != null
        && g_main_context_acquire != null
        && g_main_context_release != null
        && g_main_context_prepare != null
        && g_main_context_query != null
        && g_main_context_check != null
        && g_main_context_dispatch != null;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr, IntPtr, IntPtr, int, ulong> g_signal_connect_data;
    public static delegate* unmanaged[Cdecl]<IntPtr, ulong, void> g_signal_handler_disconnect;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> g_object_ref_sink;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_object_unref;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_free;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_error_free;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> g_object_ref;
    // guint g_idle_add(GSourceFunc, gpointer): the default main context, safe to call from any thread.
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint> g_idle_add;
    // GBytes* g_bytes_new(gconstpointer data, gsize size): copies the data.
    public static delegate* unmanaged[Cdecl]<byte*, nuint, IntPtr> g_bytes_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_bytes_unref;
    // GInputStream* g_memory_input_stream_new_from_bytes(GBytes*): takes its own reference to the bytes (gio).
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> g_memory_input_stream_new_from_bytes;
    // GQuark (guint32) g_quark_from_string(const gchar*): copies the string.
    public static delegate* unmanaged[Cdecl]<byte*, uint> g_quark_from_string;
    // GError* g_error_new_literal(GQuark domain, gint code, const gchar* message)
    public static delegate* unmanaged[Cdecl]<uint, int, byte*, IntPtr> g_error_new_literal;
    // GCancellable* g_cancellable_new(void) / void g_cancellable_cancel(GCancellable*) / gboolean g_cancellable_is_cancelled(GCancellable*)
    public static delegate* unmanaged[Cdecl]<IntPtr> g_cancellable_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_cancellable_cancel;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> g_cancellable_is_cancelled;
    // GIO GInputStream & GObject dynamic subclassing for bounded streaming responses
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, nuint, IntPtr, IntPtr*, nint> g_input_stream_read;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, int> g_input_stream_close;
    public static delegate* unmanaged[Cdecl]<nuint> g_input_stream_get_type;
    public static delegate* unmanaged[Cdecl]<nuint, nuint> g_type_parent;
    public static delegate* unmanaged[Cdecl]<nuint, GTypeQuery*, void> g_type_query;
    public static delegate* unmanaged[Cdecl]<nuint, byte*, uint, IntPtr, uint, IntPtr, int, nuint> g_type_register_static_simple;
    public static delegate* unmanaged[Cdecl]<nuint, uint, IntPtr, IntPtr, IntPtr> g_object_new_with_properties;
    public static delegate* unmanaged[Cdecl]<nuint, uint, IntPtr, IntPtr> g_object_newv;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr, IntPtr, void> g_object_set_qdata_full;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr> g_object_get_qdata;

    // Custom URI schemes (WebKitWebContext / WebKitSecurityManager / WebKitURISchemeRequest / WebKitURISchemeResponse)
    public static delegate* unmanaged[Cdecl]<IntPtr> webkit_web_context_get_default;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> webkit_web_view_get_context;
    // void (WebKitWebContext*, const gchar* scheme, WebKitURISchemeRequestCallback, gpointer user_data, GDestroyNotify)
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr, IntPtr, IntPtr, void> webkit_web_context_register_uri_scheme;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> webkit_web_context_get_security_manager;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, void> webkit_security_manager_register_uri_scheme_as_secure;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, void> webkit_security_manager_register_uri_scheme_as_cors_enabled;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*> webkit_uri_scheme_request_get_uri;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> webkit_uri_scheme_request_get_web_view;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*> webkit_uri_scheme_request_get_http_method;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> webkit_uri_scheme_request_get_http_headers;
    // GInputStream* (WebKitURISchemeRequest*) — WebKitGTK 2.40+ / 6.0 / WPE 2.0 (transfer none)
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> webkit_uri_scheme_request_get_http_body;
    // void (WebKitURISchemeRequest*, GInputStream*, gint64 stream_length, const gchar* content_type)
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, long, byte*, void> webkit_uri_scheme_request_finish;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> webkit_uri_scheme_request_finish_error;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> webkit_uri_scheme_request_finish_with_response;
    // WebKitURISchemeResponse* (GInputStream*, gint64 stream_length)
    public static delegate* unmanaged[Cdecl]<IntPtr, long, IntPtr> webkit_uri_scheme_response_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, void> webkit_uri_scheme_response_set_status;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, void> webkit_uri_scheme_response_set_content_type;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> webkit_uri_scheme_response_set_http_headers;
    // libsoup (2.4 for WebKit2GTK 4.0, 3.0 otherwise), resolved through WebKit's own dependencies.
    public static delegate* unmanaged[Cdecl]<int, IntPtr> soup_message_headers_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, byte*, void> soup_message_headers_append;
    // void (SoupMessageHeaders*, SoupMessageHeadersForeachFunc, gpointer user_data)
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void> soup_message_headers_foreach;

    /// <summary>The minimum needed to serve a custom scheme: registration plus a body stream and a way to finish.</summary>
    public static bool SupportsUriSchemes =>
        s_wkLib != IntPtr.Zero
        && webkit_web_context_register_uri_scheme != null
        && webkit_uri_scheme_request_get_uri != null
        && webkit_uri_scheme_request_get_web_view != null
        && g_bytes_new != null && g_bytes_unref != null && g_memory_input_stream_new_from_bytes != null
        && g_object_ref != null && g_object_unref != null && g_idle_add != null
        && (webkit_uri_scheme_request_finish != null || webkit_uri_scheme_request_finish_with_response != null);

    /// <summary>WebKitGTK 2.36+: status codes and headers. Older versions can only answer 200 or fail the request.</summary>
    public static bool SupportsUriSchemeResponses =>
        webkit_uri_scheme_request_finish_with_response != null
        && webkit_uri_scheme_response_new != null
        && webkit_uri_scheme_response_set_status != null
        && webkit_uri_scheme_response_set_content_type != null;

    /// <summary>WebKitGTK 2.36+: request headers exposed as <c>SoupMessageHeaders</c>.</summary>
    public static bool SupportsUriSchemeRequestHeaders =>
        webkit_uri_scheme_request_get_http_headers != null
        && soup_message_headers_foreach != null;

    /// <summary>WebKitGTK 2.40+: request body exposed as <c>GInputStream</c>.</summary>
    public static bool SupportsUriSchemeRequestBody =>
        webkit_uri_scheme_request_get_http_body != null
        && g_input_stream_read != null
        && g_object_ref != null
        && g_object_unref != null;

    /// <summary>On-demand bounded streaming responses via a dynamic <c>GInputStream</c> subclass.</summary>
    public static bool SupportsUriSchemeStreamingResponse =>
        SupportsUriSchemes
        && g_input_stream_get_type != null
        && g_type_parent != null
        && g_type_query != null
        && g_type_register_static_simple != null
        && (g_object_new_with_properties != null || g_object_newv != null)
        && g_object_set_qdata_full != null
        && g_object_get_qdata != null
        && g_quark_from_string != null;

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
    public static delegate* unmanaged[Cdecl]<IntPtr, void*, void> webkit_web_view_set_background_color;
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

    // WebKitGTK 6.0 (GTK4) 的快照为 GdkTexture。
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gdk_texture_get_width;
    public static delegate* unmanaged[Cdecl]<IntPtr, int> gdk_texture_get_height;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte*, nuint, void> gdk_texture_download;

    // WebKit2GTK 4.0 / 4.1 (GTK3) 的快照为 cairo_surface_t。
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
        && (IsWpe || (IsWebKit6
            ? gdk_texture_get_width != null && gdk_texture_get_height != null
              && gdk_texture_download != null && g_object_unref != null
            : cairo_surface_status != null && cairo_surface_destroy != null
              && cairo_image_surface_get_width != null && cairo_image_surface_get_height != null
              && cairo_image_surface_get_stride != null && cairo_image_surface_get_format != null
              && cairo_image_surface_get_data != null));

    public static bool EnsureLoaded(GtkApiVersion hostGtkVersion) =>
        EnsureLoaded(hostGtkVersion, WebKitGtkLibraryResolver.GetCandidateLibraries(hostGtkVersion));

    internal static bool HasConflictingPort(GtkApiVersion? hostGtkVersion)
    {
        lock (s_gate)
        {
            if (s_wkLib == IntPtr.Zero) return false;
            if (IsWpe != (hostGtkVersion is null)) return true;
            if (hostGtkVersion == GtkApiVersion.Gtk4 && !IsWebKit6) return true;
            if (hostGtkVersion == GtkApiVersion.Gtk3 && IsWebKit6) return true;
            return false;
        }
    }

    internal static bool HasX11Gtk3Symbols => gtk_init_check != null && gdk_x11_window_get_xid != null;

    public static bool EnsureWpeLoaded(string? libraryPath = null)
    {
        if (libraryPath is not null && (!Path.IsPathFullyQualified(libraryPath) || libraryPath.Contains('\0')))
            throw new ArgumentException("The WPE WebKit library path must be absolute.", nameof(libraryPath));
        return EnsureLoaded(null, [libraryPath ?? WpeNative.Library]);
    }

    static bool EnsureLoaded(GtkApiVersion? hostGtkVersion, IReadOnlyList<string> candidates)
    {
        lock (s_gate)
        {
            if (s_wkLib != IntPtr.Zero)
            {
                // 两个端口导出同名符号并注册同名 GType，混载会破坏已存在的视图。
                if (IsWpe != (hostGtkVersion is null)) return false;
                if (hostGtkVersion == GtkApiVersion.Gtk4 && !IsWebKit6) return false;
                if (hostGtkVersion == GtkApiVersion.Gtk3 && IsWebKit6) return false;
                return s_bound;
            }
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return false;

            if (s_glibLib == IntPtr.Zero) s_glibLib = TryDlOpen("libglib-2.0.so.0");
            if (s_gobjLib == IntPtr.Zero) s_gobjLib = TryDlOpen("libgobject-2.0.so.0");
            if (s_gioLib == IntPtr.Zero) s_gioLib = TryDlOpen("libgio-2.0.so.0");
            if (s_glibLib == IntPtr.Zero || s_gobjLib == IntPtr.Zero) return false;

            for (int i = 0; i < candidates.Count; i++)
            {
                // WPE 子进程启动前就解析依赖，避免等到第一次调用缺失符号时终止整个应用。
                IntPtr h = TryDlOpen(candidates[i], hostGtkVersion is null ? RTLD_NOW : RTLD_LAZY);
                if (hostGtkVersion is null)
                    WpeLoadError = h == IntPtr.Zero ? ReadUtf8(s_useLibC ? DlErrorC() : DlError2()) : null;
                if (h != IntPtr.Zero)
                {
                    s_wkLib = h;
                    LoadedLibraryName = hostGtkVersion is null ? WpeNative.Library : candidates[i];
                    break;
                }
            }
            if (s_wkLib == IntPtr.Zero) return false;

            if (!IsWpe && !IsWebKit6)
            {
                s_gtk3Lib = TryDlOpen("libgtk-3.so.0");
                s_gdk3Lib = TryDlOpen("libgdk-3.so.0");
                s_cairoLib = TryDlOpen("libcairo.so.2");
            }

            BindSymbols();
            s_bound = ValidateRequiredSymbols(hostGtkVersion);
            if (!s_bound && IsWpe)
                WpeLoadError = "The loaded WPE WebKit lacks required WPEPlatform or WebKitImage APIs.";
            return s_bound;
        }
    }

    static bool ValidateRequiredSymbols(GtkApiVersion? hostGtkVersion)
    {
        if (g_main_context_default == null || g_main_context_iteration == null
            || webkit_web_view_load_uri == null || webkit_web_view_load_html == null)
            return false;
        if (IsWpe)
            return g_object_ref != null && g_object_unref != null && g_signal_connect_data != null
                && g_signal_handler_disconnect != null && WpeNative.IsSupported(s_wkLib);
        if (webkit_web_view_new == null) return false;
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
        g_main_context_acquire = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_glibLib, "g_main_context_acquire");
        g_main_context_release = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_glibLib, "g_main_context_release");
        g_main_context_prepare = (delegate* unmanaged[Cdecl]<IntPtr, int*, int>)Sym(s_glibLib, "g_main_context_prepare");
        g_main_context_query = (delegate* unmanaged[Cdecl]<IntPtr, int, int*, void*, int, int>)Sym(s_glibLib, "g_main_context_query");
        g_main_context_check = (delegate* unmanaged[Cdecl]<IntPtr, int, void*, int, int>)Sym(s_glibLib, "g_main_context_check");
        g_main_context_dispatch = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_glibLib, "g_main_context_dispatch");
        g_free = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_glibLib, "g_free");
        g_error_free = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_glibLib, "g_error_free");
        g_signal_connect_data = (delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr, IntPtr, IntPtr, int, ulong>)Sym(s_gobjLib, "g_signal_connect_data");
        g_signal_handler_disconnect = (delegate* unmanaged[Cdecl]<IntPtr, ulong, void>)Sym(s_gobjLib, "g_signal_handler_disconnect");
        g_object_ref_sink = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gobjLib, "g_object_ref_sink");
        g_object_unref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gobjLib, "g_object_unref");
        g_object_ref = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gobjLib, "g_object_ref");
        g_idle_add = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint>)Sym(s_glibLib, "g_idle_add");
        g_bytes_new = (delegate* unmanaged[Cdecl]<byte*, nuint, IntPtr>)Sym(s_glibLib, "g_bytes_new");
        g_bytes_unref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_glibLib, "g_bytes_unref");
        g_quark_from_string = (delegate* unmanaged[Cdecl]<byte*, uint>)Sym(s_glibLib, "g_quark_from_string");
        g_error_new_literal = (delegate* unmanaged[Cdecl]<uint, int, byte*, IntPtr>)Sym(s_glibLib, "g_error_new_literal");
        g_cancellable_new = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_gioLib, "g_cancellable_new");
        g_cancellable_cancel = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gioLib, "g_cancellable_cancel");
        g_cancellable_is_cancelled = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_gioLib, "g_cancellable_is_cancelled");
        g_memory_input_stream_new_from_bytes = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gioLib, "g_memory_input_stream_new_from_bytes");
        g_input_stream_read = (delegate* unmanaged[Cdecl]<IntPtr, byte*, nuint, IntPtr, IntPtr*, nint>)Sym(s_gioLib, "g_input_stream_read");
        g_input_stream_close = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, int>)Sym(s_gioLib, "g_input_stream_close");
        g_input_stream_get_type = (delegate* unmanaged[Cdecl]<nuint>)Sym(s_gioLib, "g_input_stream_get_type");
        g_type_parent = (delegate* unmanaged[Cdecl]<nuint, nuint>)Sym(s_gobjLib, "g_type_parent");
        g_type_query = (delegate* unmanaged[Cdecl]<nuint, GTypeQuery*, void>)Sym(s_gobjLib, "g_type_query");
        g_type_register_static_simple = (delegate* unmanaged[Cdecl]<nuint, byte*, uint, IntPtr, uint, IntPtr, int, nuint>)Sym(s_gobjLib, "g_type_register_static_simple");
        g_object_new_with_properties = (delegate* unmanaged[Cdecl]<nuint, uint, IntPtr, IntPtr, IntPtr>)Sym(s_gobjLib, "g_object_new_with_properties");
        g_object_newv = (delegate* unmanaged[Cdecl]<nuint, uint, IntPtr, IntPtr>)Sym(s_gobjLib, "g_object_newv");
        g_object_set_qdata_full = (delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr, IntPtr, void>)Sym(s_gobjLib, "g_object_set_qdata_full");
        g_object_get_qdata = (delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr>)Sym(s_gobjLib, "g_object_get_qdata");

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
        webkit_web_view_set_background_color = (delegate* unmanaged[Cdecl]<IntPtr, void*, void>)Sym(s_wkLib, "webkit_web_view_set_background_color");
        webkit_web_view_get_uri = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)Sym(s_wkLib, "webkit_web_view_get_uri");
        webkit_web_view_get_title = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)Sym(s_wkLib, "webkit_web_view_get_title");
        webkit_web_view_evaluate_javascript = (delegate* unmanaged[Cdecl]<IntPtr, byte*, nint, byte*, byte*, IntPtr, IntPtr, IntPtr, void>)Sym(s_wkLib, "webkit_web_view_evaluate_javascript");
        webkit_web_view_evaluate_javascript_finish = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, IntPtr>)Sym(s_wkLib, "webkit_web_view_evaluate_javascript_finish");
        webkit_web_view_run_javascript = (delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr, IntPtr, IntPtr, void>)Sym(s_wkLib, "webkit_web_view_run_javascript");
        webkit_web_view_run_javascript_finish = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, IntPtr>)Sym(s_wkLib, "webkit_web_view_run_javascript_finish");
        webkit_web_view_get_inspector = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_wkLib, "webkit_web_view_get_inspector");
        webkit_web_inspector_show = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_wkLib, "webkit_web_inspector_show");

        webkit_web_context_get_default = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(s_wkLib, "webkit_web_context_get_default");
        webkit_web_view_get_context = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_wkLib, "webkit_web_view_get_context");
        webkit_web_context_register_uri_scheme = (delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr, IntPtr, IntPtr, void>)Sym(s_wkLib, "webkit_web_context_register_uri_scheme");
        webkit_web_context_get_security_manager = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_wkLib, "webkit_web_context_get_security_manager");
        webkit_security_manager_register_uri_scheme_as_secure = (delegate* unmanaged[Cdecl]<IntPtr, byte*, void>)Sym(s_wkLib, "webkit_security_manager_register_uri_scheme_as_secure");
        webkit_security_manager_register_uri_scheme_as_cors_enabled = (delegate* unmanaged[Cdecl]<IntPtr, byte*, void>)Sym(s_wkLib, "webkit_security_manager_register_uri_scheme_as_cors_enabled");
        webkit_uri_scheme_request_get_uri = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)Sym(s_wkLib, "webkit_uri_scheme_request_get_uri");
        webkit_uri_scheme_request_get_web_view = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_wkLib, "webkit_uri_scheme_request_get_web_view");
        webkit_uri_scheme_request_get_http_method = (delegate* unmanaged[Cdecl]<IntPtr, byte*>)Sym(s_wkLib, "webkit_uri_scheme_request_get_http_method");
        webkit_uri_scheme_request_get_http_headers = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_wkLib, "webkit_uri_scheme_request_get_http_headers");
        webkit_uri_scheme_request_get_http_body = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_wkLib, "webkit_uri_scheme_request_get_http_body");
        webkit_uri_scheme_request_finish = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, long, byte*, void>)Sym(s_wkLib, "webkit_uri_scheme_request_finish");
        webkit_uri_scheme_request_finish_error = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_wkLib, "webkit_uri_scheme_request_finish_error");
        webkit_uri_scheme_request_finish_with_response = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_wkLib, "webkit_uri_scheme_request_finish_with_response");
        webkit_uri_scheme_response_new = (delegate* unmanaged[Cdecl]<IntPtr, long, IntPtr>)Sym(s_wkLib, "webkit_uri_scheme_response_new");
        webkit_uri_scheme_response_set_status = (delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, void>)Sym(s_wkLib, "webkit_uri_scheme_response_set_status");
        webkit_uri_scheme_response_set_content_type = (delegate* unmanaged[Cdecl]<IntPtr, byte*, void>)Sym(s_wkLib, "webkit_uri_scheme_response_set_content_type");
        webkit_uri_scheme_response_set_http_headers = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)Sym(s_wkLib, "webkit_uri_scheme_response_set_http_headers");
        // dlsym on a dlopen handle also searches that library's dependencies, which include the libsoup WebKit links.
        soup_message_headers_new = (delegate* unmanaged[Cdecl]<int, IntPtr>)Sym(s_wkLib, "soup_message_headers_new");
        soup_message_headers_append = (delegate* unmanaged[Cdecl]<IntPtr, byte*, byte*, void>)Sym(s_wkLib, "soup_message_headers_append");
        soup_message_headers_foreach = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)Sym(s_wkLib, "soup_message_headers_foreach");

        webkit_settings_set_enable_javascript = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Sym(s_wkLib, "webkit_settings_set_enable_javascript");
        webkit_settings_set_enable_developer_extras = (delegate* unmanaged[Cdecl]<IntPtr, int, void>)Sym(s_wkLib, "webkit_settings_set_enable_developer_extras");
        webkit_settings_set_user_agent = (delegate* unmanaged[Cdecl]<IntPtr, byte*, void>)Sym(s_wkLib, "webkit_settings_set_user_agent");

        if (IsWebKit6)
        {
            gdk_texture_get_width = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_wkLib, "gdk_texture_get_width");
            gdk_texture_get_height = (delegate* unmanaged[Cdecl]<IntPtr, int>)Sym(s_wkLib, "gdk_texture_get_height");
            gdk_texture_download = (delegate* unmanaged[Cdecl]<IntPtr, byte*, nuint, void>)Sym(s_wkLib, "gdk_texture_download");
        }
        else if (s_cairoLib != IntPtr.Zero)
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

    static IntPtr TryDlOpen(string name, int mode = RTLD_LAZY)
    {
        var bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            if (!s_useLibC)
            {
                try
                {
                    if (mode == RTLD_NOW) _ = DlError2();
                    return DlOpen2(p, mode | RTLD_GLOBAL);
                }
                catch (DllNotFoundException) { s_useLibC = true; }
            }
            try
            {
                if (mode == RTLD_NOW) _ = DlErrorC();
                return DlOpenC(p, mode | RTLD_GLOBAL);
            }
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
