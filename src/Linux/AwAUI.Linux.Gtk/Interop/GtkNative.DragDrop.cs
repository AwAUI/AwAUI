using System;
using System.Runtime.InteropServices;

namespace AwAUI.Linux.Gtk.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct GtkTargetEntry
{
    public IntPtr Target;
    public uint Flags;
    public uint Info;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GList
{
    public IntPtr Data;
    public GList* Next;
    public GList* Prev;
}

internal static unsafe partial class GtkNative
{
    static IntPtr s_gioLib;

    // GLib / GObject 共享符号
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_free;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_error_free;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> g_object_ref;

    // GTK4 GtkDropTargetAsync / GdkDrop / GdkContentFormats / GIO GInputStream
    public static delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr> gtk_drop_target_async_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> gdk_drop_get_formats;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint> gdk_drop_get_actions;
    public static delegate* unmanaged[Cdecl]<IntPtr, byte**, int, IntPtr, IntPtr, IntPtr, void> gdk_drop_read_async;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte**, IntPtr*, IntPtr> gdk_drop_read_finish;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint, void> gdk_drop_finish;
    public static delegate* unmanaged[Cdecl]<IntPtr, nuint*, byte**> gdk_content_formats_get_mime_types;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> gdk_content_formats_ref;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gdk_content_formats_unref;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> gdk_content_formats_union_serialize_mime_types;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint> gtk_event_controller_get_current_event_state;
    public static delegate* unmanaged[Cdecl]<IntPtr, nuint, int, IntPtr, IntPtr, IntPtr, void> g_input_stream_read_bytes_async;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, IntPtr> g_input_stream_read_bytes_finish;
    public static delegate* unmanaged[Cdecl]<IntPtr, nuint*, IntPtr> g_bytes_get_data;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_bytes_unref;
    public static delegate* unmanaged[Cdecl]<IntPtr> g_cancellable_new;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> g_cancellable_cancel;

    // GTK3 gtk_drag_dest_* / GdkDragContext / GtkSelectionData
    public static delegate* unmanaged[Cdecl]<IntPtr, int, GtkTargetEntry*, int, uint, void> gtk_drag_dest_set;
    public static delegate* unmanaged[Cdecl]<IntPtr, void> gtk_drag_dest_unset;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr> gtk_drag_dest_find_target;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, uint, void> gtk_drag_get_data;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, int, uint, void> gtk_drag_finish;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint, uint, void> gdk_drag_status;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint> gdk_drag_context_get_actions;
    public static delegate* unmanaged[Cdecl]<IntPtr, uint> gdk_drag_context_get_suggested_action;
    public static delegate* unmanaged[Cdecl]<IntPtr, GList*> gdk_drag_context_list_targets;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> gdk_atom_name;
    public static delegate* unmanaged[Cdecl]<IntPtr, int*, IntPtr> gtk_selection_data_get_data_with_length;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> gtk_selection_data_get_target;
    public static delegate* unmanaged[Cdecl]<uint*, int> gtk_get_current_event_state;

    public static bool SupportsDragDrop =>
        Version == GtkApiVersion.Gtk4
            ? gtk_drop_target_async_new != null
              && gtk_widget_add_controller != null
              && gtk_event_controller_set_propagation_phase != null
              && gdk_drop_get_formats != null
              && gdk_drop_get_actions != null
              && gdk_drop_read_async != null
              && gdk_drop_read_finish != null
              && gdk_drop_finish != null
              && gdk_content_formats_get_mime_types != null
              && g_input_stream_read_bytes_async != null
              && g_input_stream_read_bytes_finish != null
              && g_bytes_get_data != null
              && g_bytes_unref != null
              && g_object_ref != null
              && g_object_unref != null
              && g_error_free != null
            : Version == GtkApiVersion.Gtk3
              && gtk_drag_dest_set != null
              && gtk_drag_dest_unset != null
              && gtk_drag_dest_find_target != null
              && gtk_drag_get_data != null
              && gtk_drag_finish != null
              && gdk_drag_status != null
              && gdk_drag_context_get_actions != null
              && gdk_drag_context_get_suggested_action != null
              && gdk_drag_context_list_targets != null
              && gdk_atom_name != null
              && gtk_selection_data_get_data_with_length != null
              && gtk_selection_data_get_target != null
              && g_free != null;

    static void BindDragDropSymbols()
    {
        g_free = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_glibLib, "g_free");
        g_error_free = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_glibLib, "g_error_free");
        g_object_ref = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gobjLib, "g_object_ref");

        if (Version == GtkApiVersion.Gtk4)
        {
            s_gioLib = TryDlOpen("libgio-2.0.so.0");
            IntPtr gio = s_gioLib != IntPtr.Zero ? s_gioLib : s_gtkLib;

            gtk_drop_target_async_new = (delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr>)Sym(s_gtkLib, "gtk_drop_target_async_new");
            gdk_drop_get_formats = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gtkLib, "gdk_drop_get_formats");
            gdk_drop_get_actions = (delegate* unmanaged[Cdecl]<IntPtr, uint>)Sym(s_gtkLib, "gdk_drop_get_actions");
            gdk_drop_read_async = (delegate* unmanaged[Cdecl]<IntPtr, byte**, int, IntPtr, IntPtr, IntPtr, void>)Sym(s_gtkLib, "gdk_drop_read_async");
            gdk_drop_read_finish = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte**, IntPtr*, IntPtr>)Sym(s_gtkLib, "gdk_drop_read_finish");
            gdk_drop_finish = (delegate* unmanaged[Cdecl]<IntPtr, uint, void>)Sym(s_gtkLib, "gdk_drop_finish");
            gdk_content_formats_get_mime_types = (delegate* unmanaged[Cdecl]<IntPtr, nuint*, byte**>)Sym(s_gtkLib, "gdk_content_formats_get_mime_types");
            gdk_content_formats_ref = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gtkLib, "gdk_content_formats_ref");
            gdk_content_formats_unref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtkLib, "gdk_content_formats_unref");
            gdk_content_formats_union_serialize_mime_types = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gtkLib, "gdk_content_formats_union_serialize_mime_types");
            gtk_event_controller_get_current_event_state = (delegate* unmanaged[Cdecl]<IntPtr, uint>)Sym(s_gtkLib, "gtk_event_controller_get_current_event_state");

            g_input_stream_read_bytes_async = (delegate* unmanaged[Cdecl]<IntPtr, nuint, int, IntPtr, IntPtr, IntPtr, void>)Sym(gio, "g_input_stream_read_bytes_async");
            g_input_stream_read_bytes_finish = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr*, IntPtr>)Sym(gio, "g_input_stream_read_bytes_finish");
            g_bytes_get_data = (delegate* unmanaged[Cdecl]<IntPtr, nuint*, IntPtr>)Sym(s_glibLib, "g_bytes_get_data");
            g_bytes_unref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_glibLib, "g_bytes_unref");
            g_cancellable_new = (delegate* unmanaged[Cdecl]<IntPtr>)Sym(gio, "g_cancellable_new");
            g_cancellable_cancel = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(gio, "g_cancellable_cancel");
            return;
        }

        if (Version == GtkApiVersion.Gtk3)
        {
            gtk_drag_dest_set = (delegate* unmanaged[Cdecl]<IntPtr, int, GtkTargetEntry*, int, uint, void>)Sym(s_gtkLib, "gtk_drag_dest_set");
            gtk_drag_dest_unset = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(s_gtkLib, "gtk_drag_dest_unset");
            gtk_drag_dest_find_target = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr>)Sym(s_gtkLib, "gtk_drag_dest_find_target");
            gtk_drag_get_data = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, uint, void>)Sym(s_gtkLib, "gtk_drag_get_data");
            gtk_drag_finish = (delegate* unmanaged[Cdecl]<IntPtr, int, int, uint, void>)Sym(s_gtkLib, "gtk_drag_finish");
            gdk_drag_status = (delegate* unmanaged[Cdecl]<IntPtr, uint, uint, void>)Sym(s_gtkLib, "gdk_drag_status");
            gdk_drag_context_get_actions = (delegate* unmanaged[Cdecl]<IntPtr, uint>)Sym(s_gtkLib, "gdk_drag_context_get_actions");
            gdk_drag_context_get_suggested_action = (delegate* unmanaged[Cdecl]<IntPtr, uint>)Sym(s_gtkLib, "gdk_drag_context_get_suggested_action");
            gdk_drag_context_list_targets = (delegate* unmanaged[Cdecl]<IntPtr, GList*>)Sym(s_gtkLib, "gdk_drag_context_list_targets");
            gdk_atom_name = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gtkLib, "gdk_atom_name");
            gtk_selection_data_get_data_with_length = (delegate* unmanaged[Cdecl]<IntPtr, int*, IntPtr>)Sym(s_gtkLib, "gtk_selection_data_get_data_with_length");
            gtk_selection_data_get_target = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(s_gtkLib, "gtk_selection_data_get_target");
            gtk_get_current_event_state = (delegate* unmanaged[Cdecl]<uint*, int>)Sym(s_gtkLib, "gtk_get_current_event_state");
        }
    }
}
