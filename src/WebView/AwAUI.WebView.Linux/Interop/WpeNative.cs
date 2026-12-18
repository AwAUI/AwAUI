using System;
using System.Runtime.InteropServices;

namespace AwAUI.WebView.Linux.Interop;

/// <summary>WPE WebKit 2.0 的 WPEPlatform 接口。所有对象和 GType 都是指针宽度。</summary>
internal static unsafe class WpeNative
{
    internal const string Library = "libWPEWebKit-2.0.so.1";
    const string GObject = "libgobject-2.0.so.0";

    // 同一 SONAME 的早期版本没有 WPEPlatform 或 WebKitImage。先探测再进入原生回调。
    internal static bool IsSupported(IntPtr handle) =>
        NativeLibrary.TryGetExport(handle, nameof(webkit_web_view_get_wpe_view), out _)
        && NativeLibrary.TryGetExport(handle, nameof(wpe_display_headless_new), out _)
        && NativeLibrary.TryGetExport(handle, nameof(wpe_toplevel_headless_get_type), out _)
        && NativeLibrary.TryGetExport(handle, nameof(wpe_display_set_primary), out _)
        && NativeLibrary.TryGetExport(handle, nameof(wpe_display_set_available_input_devices), out _)
        && NativeLibrary.TryGetExport(handle, nameof(wpe_buffer_import_to_pixels), out _)
        && NativeLibrary.TryGetExport(handle, nameof(wpe_clipboard_get_content), out _)
        && NativeLibrary.TryGetExport(handle, nameof(wpe_input_method_context_get_type), out _)
        && NativeLibrary.TryGetExport(handle, nameof(webkit_network_session_new_ephemeral), out _)
        && NativeLibrary.TryGetExport(handle, nameof(webkit_image_as_bytes), out _);

    internal static bool HasScreenTiming(IntPtr handle) =>
        NativeLibrary.TryGetExport(handle, nameof(wpe_screen_sync_observer_get_type), out _)
        && NativeLibrary.TryGetExport(handle, nameof(wpe_toplevel_screen_changed), out _)
        && NativeLibrary.TryGetExport(handle, nameof(wpe_screen_set_refresh_rate), out _)
        && NativeLibrary.TryGetExport(handle, nameof(wpe_display_screen_added), out _)
        && NativeLibrary.TryGetExport(handle, nameof(webkit_feature_list_find), out _);

    [StructLayout(LayoutKind.Sequential)]
    internal struct TypeQuery
    {
        public nuint Type;
        public IntPtr Name;
        public uint ClassSize;
        public uint InstanceSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GValue
    {
        public nuint Type;
        public ulong Data0, Data1;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rectangle
    {
        public int X, Y, Width, Height;
    }

    [DllImport(GObject)] internal static extern nuint g_object_get_type();
    [DllImport(GObject)] internal static extern void g_type_query(nuint type, out TypeQuery query);
    [DllImport(GObject)]
    internal static extern nuint g_type_register_static_simple(nuint parent, byte* name,
        uint classSize, delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> classInit, uint instanceSize, IntPtr init, uint flags);
    [DllImport(GObject)] internal static extern int g_type_check_instance_is_a(IntPtr instance, nuint type);
    [DllImport(GObject)] internal static extern IntPtr g_object_new_with_properties(nuint type, uint count, byte** names, GValue* values);
    [DllImport(GObject)] internal static extern GValue* g_value_init(GValue* value, nuint type);
    [DllImport(GObject)] internal static extern void g_value_set_object(GValue* value, IntPtr obj);
    [DllImport(GObject)] internal static extern void g_value_unset(GValue* value);
    [DllImport(GObject)] internal static extern void g_value_set_int(GValue* value, int number);
    [DllImport(GObject)] internal static extern void g_value_set_uint(GValue* value, uint number);
    [DllImport(GObject)] internal static extern void g_value_set_static_string(GValue* value, byte* text);
    [DllImport(GObject)] internal static extern uint g_signal_lookup(byte* name, nuint type);
    [DllImport(GObject)] internal static extern void g_signal_emitv(GValue* args, uint id, uint detail, GValue* result);
    [DllImport("libglib-2.0.so.0")] internal static extern byte* g_strdup(byte* text);
    [DllImport("libglib-2.0.so.0")] internal static extern IntPtr g_bytes_get_data(IntPtr bytes, out nuint size);

    [DllImport(Library)] internal static extern int webkit_file_chooser_request_get_select_multiple(IntPtr request);
    [DllImport(Library)] internal static extern byte** webkit_file_chooser_request_get_mime_types(IntPtr request);
    [DllImport(Library)] internal static extern void webkit_file_chooser_request_select_files(IntPtr request, IntPtr* paths);
    [DllImport(Library)] internal static extern void webkit_file_chooser_request_cancel(IntPtr request);
    [DllImport(Library)] internal static extern IntPtr webkit_network_session_new_ephemeral();
    [DllImport(Library)] internal static extern nuint webkit_network_session_get_type();
    [DllImport(Library)] internal static extern nuint webkit_web_view_get_type();
    [DllImport(Library)] internal static extern IntPtr webkit_web_view_get_wpe_view(IntPtr webView);
    [DllImport(Library)] internal static extern int webkit_image_get_width(IntPtr image);
    [DllImport(Library)] internal static extern int webkit_image_get_height(IntPtr image);
    [DllImport(Library)] internal static extern int webkit_image_get_stride(IntPtr image);
    [DllImport(Library)] internal static extern IntPtr webkit_image_as_bytes(IntPtr image);

    [DllImport(Library)] internal static extern nuint wpe_display_get_type();
    [DllImport(Library)] internal static extern nuint wpe_view_get_type();
    [DllImport(Library)] internal static extern nuint wpe_toplevel_headless_get_type();
    [DllImport(Library)] internal static extern nuint wpe_screen_get_type();
    [DllImport(Library)] internal static extern nuint wpe_screen_sync_observer_get_type();
    [DllImport(Library)] internal static extern nuint wpe_toplevel_get_type();
    [DllImport(Library)] internal static extern void wpe_toplevel_state_changed(IntPtr toplevel, uint state);
    [DllImport(Library)] internal static extern void wpe_toplevel_screen_changed(IntPtr toplevel);
    [DllImport(Library)] internal static extern void wpe_display_screen_added(IntPtr display, IntPtr screen);
    [DllImport(Library)] internal static extern void wpe_display_screen_removed(IntPtr display, IntPtr screen);
    [DllImport(Library)] internal static extern void wpe_screen_set_position(IntPtr screen, int x, int y);
    [DllImport(Library)] internal static extern void wpe_screen_set_size(IntPtr screen, int width, int height);
    [DllImport(Library)] internal static extern void wpe_screen_set_physical_size(IntPtr screen, int width, int height);
    [DllImport(Library)] internal static extern void wpe_screen_set_scale(IntPtr screen, double scale);
    [DllImport(Library)] internal static extern void wpe_screen_set_refresh_rate(IntPtr screen, int rate);
    [DllImport(Library)] internal static extern IntPtr webkit_settings_get_all_features();
    [DllImport(Library)] internal static extern IntPtr webkit_feature_list_find(IntPtr list, byte* identifier);
    [DllImport(Library)] internal static extern IntPtr webkit_feature_ref(IntPtr feature);
    [DllImport(Library)] internal static extern void webkit_feature_list_unref(IntPtr list);
    [DllImport(Library)] internal static extern void webkit_settings_set_feature_enabled(IntPtr settings, IntPtr feature, int enabled);
    [DllImport(Library)] internal static extern IntPtr wpe_display_headless_new();
    [DllImport(Library)] internal static extern int wpe_display_connect(IntPtr display, IntPtr error);
    [DllImport(Library)] internal static extern void wpe_display_set_primary(IntPtr display);
    [DllImport(Library)] internal static extern void wpe_display_set_available_input_devices(IntPtr display, uint devices);
    [DllImport(Library)] internal static extern IntPtr wpe_display_get_drm_device(IntPtr display);
    [DllImport(Library)] internal static extern IntPtr wpe_display_get_egl_display(IntPtr display, IntPtr error);
    [DllImport(Library)] internal static extern IntPtr wpe_display_get_clipboard(IntPtr display);
    [DllImport(Library)] internal static extern IntPtr wpe_clipboard_get_content(IntPtr clipboard);
    [DllImport(Library)] internal static extern void wpe_clipboard_set_content(IntPtr clipboard, IntPtr content);
    [DllImport(Library)] internal static extern IntPtr wpe_clipboard_content_new();
    [DllImport(Library)] internal static extern void wpe_clipboard_content_unref(IntPtr content);
    [DllImport(Library)] internal static extern void wpe_clipboard_content_set_text(IntPtr content, byte* text);
    [DllImport(Library)] internal static extern byte* wpe_clipboard_content_get_text(IntPtr content);

    [DllImport(Library)] internal static extern nuint wpe_input_method_context_get_type();
    [DllImport(Library)] internal static extern IntPtr wpe_input_method_context_get_view(IntPtr context);
    [DllImport(Library)] internal static extern int wpe_input_method_context_get_input_purpose(IntPtr context);
    [DllImport(Library)] internal static extern uint wpe_input_method_context_get_input_hints(IntPtr context);

    [DllImport(Library)] internal static extern IntPtr wpe_view_get_toplevel(IntPtr view);
    [DllImport(Library)] internal static extern void wpe_toplevel_resized(IntPtr toplevel, int width, int height);
    [DllImport(Library)] internal static extern void wpe_toplevel_scale_changed(IntPtr toplevel, double scale);
    [DllImport(Library)] internal static extern void wpe_view_resized(IntPtr view, int width, int height);
    [DllImport(Library)] internal static extern void wpe_view_set_visible(IntPtr view, int visible);
    [DllImport(Library)] internal static extern void wpe_view_focus_in(IntPtr view);
    [DllImport(Library)] internal static extern void wpe_view_focus_out(IntPtr view);
    [DllImport(Library)] internal static extern void wpe_view_buffer_rendered(IntPtr view, IntPtr buffer);
    [DllImport(Library)] internal static extern void wpe_view_buffer_released(IntPtr view, IntPtr buffer);
    [DllImport(Library)] internal static extern void wpe_buffer_set_user_data(IntPtr buffer, IntPtr data, delegate* unmanaged[Cdecl]<IntPtr, void> destroy);
    [DllImport(Library)] internal static extern int wpe_buffer_get_width(IntPtr buffer);
    [DllImport(Library)] internal static extern int wpe_buffer_get_height(IntPtr buffer);
    [DllImport(Library)] internal static extern IntPtr wpe_buffer_import_to_pixels(IntPtr buffer, IntPtr error);
    [DllImport(Library)] internal static extern nuint wpe_buffer_dma_buf_get_type();
    [DllImport(Library)] internal static extern uint wpe_buffer_dma_buf_get_format(IntPtr buffer);
    [DllImport(Library)] internal static extern ulong wpe_buffer_dma_buf_get_modifier(IntPtr buffer);
    [DllImport(Library)] internal static extern uint wpe_buffer_dma_buf_get_n_planes(IntPtr buffer);
    [DllImport(Library)] internal static extern int wpe_buffer_dma_buf_get_fd(IntPtr buffer, uint plane);
    [DllImport(Library)] internal static extern uint wpe_buffer_dma_buf_get_offset(IntPtr buffer, uint plane);
    [DllImport(Library)] internal static extern uint wpe_buffer_dma_buf_get_stride(IntPtr buffer, uint plane);

    [DllImport(Library)] internal static extern void wpe_view_event(IntPtr view, IntPtr input);
    [DllImport(Library)] internal static extern void wpe_event_unref(IntPtr input);
    [DllImport(Library)] internal static extern uint wpe_view_compute_press_count(IntPtr view, double x, double y, uint button, uint time);
    [DllImport(Library)]
    internal static extern IntPtr wpe_event_pointer_button_new(int type, IntPtr view, int source, uint time,
        uint modifiers, uint button, double x, double y, uint count);
    [DllImport(Library)]
    internal static extern IntPtr wpe_event_pointer_move_new(int type, IntPtr view, int source, uint time,
        uint modifiers, double x, double y, double dx, double dy);
    [DllImport(Library)]
    internal static extern IntPtr wpe_event_scroll_new(IntPtr view, int source, uint time, uint modifiers,
        double dx, double dy, int precise, int stop, double x, double y);
    [DllImport(Library)]
    internal static extern IntPtr wpe_event_keyboard_new(int type, IntPtr view, int source, uint time,
        uint modifiers, uint keycode, uint keysym);
    [DllImport(Library)]
    internal static extern IntPtr wpe_event_touch_new(int type, IntPtr view, int source, uint time,
        uint modifiers, uint sequence, double x, double y);
}
