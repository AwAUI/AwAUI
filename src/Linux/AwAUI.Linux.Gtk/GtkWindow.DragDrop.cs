using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Linux.Gtk.Interop;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using AwAUI.X11;
using static AwAUI.Linux.Gtk.Interop.GtkNative;

namespace AwAUI.Linux.Gtk;

public sealed unsafe partial class GtkWindow
{
    const int Gtk4ReadChunkBytes = 64 * 1024;
    const int GPriorityDefault = 0;
    const int MaxGtkOfferedTargets = 64;

    readonly GtkDragTargetSession _dragSession = new();
    bool _dragDropWired;
    Gtk4PendingDropRead? _pendingDropReadV4;
    int _dropReadGenerationV4;
    IntPtr _gtk3ActiveContext;

    void WireDragDrop()
    {
        if (!SupportsDragDrop) return;
        _dragDropWired = true;

        if (ApiVersion == GtkApiVersion.Gtk4)
        {
            const int GTK_PHASE_TARGET = 3;
            // formats=NULL 由 accept 信号检查展开后的 MIME 列表，同时覆盖外部 MIME 与进程内 GType 序列化格式。
            IntPtr dropTarget = gtk_drop_target_async_new(IntPtr.Zero, GtkDragDropLogic.Gtk4SupportedActions);
            if (dropTarget == IntPtr.Zero)
            {
                _dragDropWired = false;
                return;
            }
            gtk_event_controller_set_propagation_phase(dropTarget, GTK_PHASE_TARGET);
            Connect(dropTarget, "accept"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, int>)&OnDropAcceptV4);
            Connect(dropTarget, "drag-enter"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, double, double, IntPtr, uint>)&OnDragEnterV4);
            Connect(dropTarget, "drag-motion"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, double, double, IntPtr, uint>)&OnDragMotionV4);
            Connect(dropTarget, "drag-leave"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnDragLeaveV4);
            Connect(dropTarget, "drop"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, double, double, IntPtr, int>)&OnDropV4);
            gtk_widget_add_controller(_fixedOverlay, dropTarget);
            return;
        }

        // GTK3：flags=0 手动响应 drag-motion / drag-leave / drag-drop / drag-data-received，
        // 以便根据 IWindowDragDropEvents 返回值精确筛选 effect 并支持格式预览。
        fixed (byte* uriList = "text/uri-list\0"u8)
        fixed (byte* html = "text/html\0"u8)
        fixed (byte* textUtf8 = "text/plain;charset=utf-8\0"u8)
        fixed (byte* utf8String = "UTF8_STRING\0"u8)
        fixed (byte* textPlain = "text/plain\0"u8)
        fixed (byte* text = "TEXT\0"u8)
        fixed (byte* latinString = "STRING\0"u8)
        {
            GtkTargetEntry* entries = stackalloc GtkTargetEntry[7];
            entries[0] = new GtkTargetEntry { Target = (IntPtr)uriList, Flags = 0, Info = 1 };
            entries[1] = new GtkTargetEntry { Target = (IntPtr)html, Flags = 0, Info = 2 };
            entries[2] = new GtkTargetEntry { Target = (IntPtr)textUtf8, Flags = 0, Info = 3 };
            entries[3] = new GtkTargetEntry { Target = (IntPtr)utf8String, Flags = 0, Info = 4 };
            entries[4] = new GtkTargetEntry { Target = (IntPtr)textPlain, Flags = 0, Info = 5 };
            entries[5] = new GtkTargetEntry { Target = (IntPtr)text, Flags = 0, Info = 6 };
            entries[6] = new GtkTargetEntry { Target = (IntPtr)latinString, Flags = 0, Info = 7 };
            gtk_drag_dest_set(_drawingArea, 0, entries, 7, GtkDragDropLogic.Gtk3SupportedActions);
        }

        Connect(_drawingArea, "drag-motion"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, uint, IntPtr, int>)&OnDragMotionV3);
        Connect(_drawingArea, "drag-leave"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, IntPtr, void>)&OnDragLeaveV3);
        Connect(_drawingArea, "drag-drop"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, uint, IntPtr, int>)&OnDragDropV3);
        Connect(_drawingArea, "drag-data-received"u8, (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int, IntPtr, uint, uint, IntPtr, void>)&OnDragDataReceivedV3);
    }

    void ReleaseDragDrop(bool destroyNative)
    {
        _dropReadGenerationV4++;
        CancelPendingDropReadV4();
        _gtk3ActiveContext = IntPtr.Zero;
        _dragSession.ResetSilent();

        if (_dragDropWired && destroyNative && ApiVersion == GtkApiVersion.Gtk3
            && _drawingArea != IntPtr.Zero && gtk_drag_dest_unset != null)
        {
            gtk_drag_dest_unset(_drawingArea);
        }
        _dragDropWired = false;
    }

    void CancelPendingDropReadV4()
    {
        var pending = _pendingDropReadV4;
        _pendingDropReadV4 = null;
        pending?.Cancel();
    }

    #region GTK4 callbacks

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int OnDropAcceptV4(IntPtr target, IntPtr drop, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win) || win._closed || drop == IntPtr.Zero) return 0;
        try { return win.HandleDropAcceptV4(drop) ? 1 : 0; }
        catch (Exception ex) { win.ReportInputError(ex); return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static uint OnDragEnterV4(IntPtr target, IntPtr drop, double x, double y, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win) || win._closed || drop == IntPtr.Zero) return 0;
        try { return win.HandleDragEnterV4(target, drop, x, y); }
        catch (Exception ex) { win.ReportInputError(ex); return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static uint OnDragMotionV4(IntPtr target, IntPtr drop, double x, double y, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win) || win._closed || drop == IntPtr.Zero) return 0;
        try { return win.HandleDragMotionV4(target, drop, x, y); }
        catch (Exception ex) { win.ReportInputError(ex); return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnDragLeaveV4(IntPtr target, IntPtr drop, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win) || win._closed) return;
        try { win._dragSession.HandleLeave(win.Events as IWindowDragDropEvents); }
        catch (Exception ex) { win.ReportInputError(ex); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int OnDropV4(IntPtr target, IntPtr drop, double x, double y, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win) || win._closed || drop == IntPtr.Zero) return 0;
        try { return win.HandleDropV4(target, drop, x, y) ? 1 : 0; }
        catch (Exception ex) { win.ReportInputError(ex); return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnDropReadReadyV4(IntPtr sourceObject, IntPtr result, IntPtr userData)
    {
        if (userData == IntPtr.Zero) return;
        var handle = GCHandle.FromIntPtr(userData);
        if (handle.Target is not Gtk4PendingDropRead pending)
        {
            handle.Free();
            return;
        }
        try { pending.OnDropReadReady(result); }
        catch (Exception ex)
        {
            pending.AbortOnError();
            if (!pending.Window._closed) pending.Window.ReportInputError(ex);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnStreamReadBytesV4(IntPtr sourceObject, IntPtr result, IntPtr userData)
    {
        if (userData == IntPtr.Zero) return;
        var handle = GCHandle.FromIntPtr(userData);
        if (handle.Target is not Gtk4PendingDropRead pending)
        {
            handle.Free();
            return;
        }
        try { pending.OnStreamReadBytes(result); }
        catch (Exception ex)
        {
            pending.AbortOnError();
            if (!pending.Window._closed) pending.Window.ReportInputError(ex);
        }
    }

    bool HandleDropAcceptV4(IntPtr drop)
    {
        if (Events is not IWindowDragDropEvents) return false;
        var allowed = GtkDragDropLogic.FromGdkActions(gtk4: true, gdk_drop_get_actions(drop));
        if (allowed == DragDropEffects.None) return false;
        var mimes = ReadDropMimesV4(drop);
        return GtkDragDropLogic.ChoosePreferredMime(mimes) is not null;
    }

    uint HandleDragEnterV4(IntPtr target, IntPtr drop, double x, double y)
    {
        var listener = Events as IWindowDragDropEvents;
        var mimes = ReadDropMimesV4(drop);
        var allowed = GtkDragDropLogic.FromGdkActions(gtk4: true, gdk_drop_get_actions(drop));
        var pos = ToDrawingAreaPointV4(x, y);
        var mods = ReadDropModifiersV4(target);
        var chosen = _dragSession.HandleEnter(listener, mimes, pos, allowed, mods);
        return GtkDragDropLogic.ToSingleGdkAction(gtk4: true, chosen, allowed);
    }

    uint HandleDragMotionV4(IntPtr target, IntPtr drop, double x, double y)
    {
        var listener = Events as IWindowDragDropEvents;
        var mimes = _dragSession.IsEntered ? null : ReadDropMimesV4(drop);
        var allowed = GtkDragDropLogic.FromGdkActions(gtk4: true, gdk_drop_get_actions(drop));
        var pos = ToDrawingAreaPointV4(x, y);
        var mods = ReadDropModifiersV4(target);
        var chosen = _dragSession.HandleMotion(listener, mimes, pos, allowed, mods);
        return GtkDragDropLogic.ToSingleGdkAction(gtk4: true, chosen, allowed);
    }

    bool HandleDropV4(IntPtr target, IntPtr drop, double x, double y)
    {
        var listener = Events as IWindowDragDropEvents;
        var allowed = GtkDragDropLogic.FromGdkActions(gtk4: true, gdk_drop_get_actions(drop));
        var pos = ToDrawingAreaPointV4(x, y);
        var mods = ReadDropModifiersV4(target);
        if (!_dragSession.TryBeginDrop(listener, pos, allowed, mods, out string? preferredMime))
            return false;

        var readMimes = GtkDragDropLogic.GetPreferredReadMimes(_dragSession.OfferedMimes);
        if (readMimes.Count == 0 && !string.IsNullOrEmpty(preferredMime))
            readMimes = [preferredMime!];
        if (readMimes.Count == 0)
        {
            _dragSession.FailDrop(listener);
            return false;
        }

        CancelPendingDropReadV4();
        int gen = ++_dropReadGenerationV4;
        var pending = new Gtk4PendingDropRead(this, gen, drop, preferredMime);
        _pendingDropReadV4 = pending;
        if (!pending.BeginRead(readMimes))
        {
            if (ReferenceEquals(_pendingDropReadV4, pending)) _pendingDropReadV4 = null;
            _dragSession.FailDrop(listener);
            return false;
        }
        return true;
    }

    Point ToDrawingAreaPointV4(double x, double y)
    {
        var source = new Point((float)x, (float)y);
        if (gtk_widget_compute_point != null && _fixedOverlay != IntPtr.Zero && _drawingArea != IntPtr.Zero)
        {
            Point mapped;
            if (gtk_widget_compute_point(_fixedOverlay, _drawingArea, &source, &mapped) != 0)
                return mapped;
        }
        return source;
    }

    static KeyModifiers ReadDropModifiersV4(IntPtr controller)
    {
        if (controller == IntPtr.Zero || gtk_event_controller_get_current_event_state == null)
            return KeyModifiers.None;
        return GtkInput.Modifiers(gtk_event_controller_get_current_event_state(controller));
    }

    static IReadOnlyList<string> ReadDropMimesV4(IntPtr drop)
    {
        IntPtr rawFormats = gdk_drop_get_formats(drop);
        if (rawFormats == IntPtr.Zero) return Array.Empty<string>();

        IntPtr formats = rawFormats;
        bool shouldUnref = false;
        if (gdk_content_formats_ref != null && gdk_content_formats_unref != null && gdk_content_formats_union_serialize_mime_types != null)
        {
            IntPtr refd = gdk_content_formats_ref(rawFormats);
            if (refd != IntPtr.Zero)
            {
                formats = gdk_content_formats_union_serialize_mime_types(refd);
                shouldUnref = formats != IntPtr.Zero;
                if (formats == IntPtr.Zero) formats = rawFormats;
            }
        }

        try
        {
            nuint count = 0;
            byte** ptrs = gdk_content_formats_get_mime_types(formats, &count);
            if (ptrs == null) return Array.Empty<string>();

            var result = new List<string>();
            int limit = count > 0 ? (int)Math.Min(count, (nuint)MaxGtkOfferedTargets) : MaxGtkOfferedTargets;
            for (int i = 0; i < limit; i++)
            {
                if (ptrs[i] == null) break;
                string? mime = Marshal.PtrToStringUTF8((IntPtr)ptrs[i]);
                if (!string.IsNullOrWhiteSpace(mime))
                    result.Add(mime!);
            }
            return result;
        }
        finally
        {
            if (shouldUnref) gdk_content_formats_unref(formats);
        }
    }

    sealed class Gtk4PendingDropRead
    {
        readonly GtkWindow _window;
        readonly int _generation;
        readonly string? _fallbackMime;
        readonly MemoryStream _buffer = new();
        IntPtr _drop;
        IntPtr _stream;
        IntPtr _cancellable;
        string? _resolvedMime;
        GCHandle _selfHandle;
        bool _cancelled;
        bool _finished;
        bool _disposed;

        public Gtk4PendingDropRead(GtkWindow window, int generation, IntPtr drop, string? fallbackMime)
        {
            _window = window;
            _generation = generation;
            _fallbackMime = fallbackMime;
            _drop = g_object_ref(drop);
            _cancellable = g_cancellable_new != null ? g_cancellable_new() : IntPtr.Zero;
        }

        public GtkWindow Window => _window;

        bool IsStale => _cancelled || _window._closed || _window._dropReadGenerationV4 != _generation;

        public bool BeginRead(IReadOnlyList<string> mimeTypes)
        {
            if (_drop == IntPtr.Zero || mimeTypes.Count == 0)
            {
                CleanupNative(finishAction: 0, callFinish: false);
                return false;
            }

            _selfHandle = GCHandle.Alloc(this);
            IntPtr userData = GCHandle.ToIntPtr(_selfHandle);

            var allocated = new IntPtr[mimeTypes.Count];
            try
            {
                byte** mimeArray = stackalloc byte*[mimeTypes.Count + 1];
                for (int i = 0; i < mimeTypes.Count; i++)
                {
                    IntPtr ptr = Marshal.StringToCoTaskMemUTF8(mimeTypes[i]);
                    allocated[i] = ptr;
                    mimeArray[i] = (byte*)ptr;
                }
                mimeArray[mimeTypes.Count] = null;

                gdk_drop_read_async(
                    _drop,
                    mimeArray,
                    GPriorityDefault,
                    _cancellable,
                    (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnDropReadReadyV4,
                    userData);
                return true;
            }
            catch
            {
                CleanupNative(finishAction: 0, callFinish: false);
                return false;
            }
            finally
            {
                for (int i = 0; i < allocated.Length; i++)
                    if (allocated[i] != IntPtr.Zero) Marshal.ZeroFreeCoTaskMemUTF8(allocated[i]);
            }
        }

        public void Cancel()
        {
            _cancelled = true;
            if (_cancellable != IntPtr.Zero && g_cancellable_cancel != null)
                g_cancellable_cancel(_cancellable);
        }

        public void OnDropReadReady(IntPtr result)
        {
            byte* outMime = null;
            IntPtr error = IntPtr.Zero;
            IntPtr stream = gdk_drop_read_finish(_drop, result, &outMime, &error);
            if (error != IntPtr.Zero) g_error_free(error);

            if (stream == IntPtr.Zero || IsStale)
            {
                if (stream != IntPtr.Zero) g_object_unref(stream);
                FailAndRelease();
                return;
            }

            _stream = stream;
            _resolvedMime = outMime != null ? Marshal.PtrToStringUTF8((IntPtr)outMime) : _fallbackMime;
            ReadNextChunk();
        }

        public void OnStreamReadBytes(IntPtr result)
        {
            IntPtr error = IntPtr.Zero;
            IntPtr gbytes = g_input_stream_read_bytes_finish(_stream, result, &error);
            if (error != IntPtr.Zero) g_error_free(error);

            if (gbytes == IntPtr.Zero || IsStale)
            {
                if (gbytes != IntPtr.Zero) g_bytes_unref(gbytes);
                FailAndRelease();
                return;
            }

            nuint size = 0;
            IntPtr dataPtr = g_bytes_get_data(gbytes, &size);
            if (size == 0)
            {
                g_bytes_unref(gbytes);
                CompleteSuccessAndRelease();
                return;
            }

            if (dataPtr == IntPtr.Zero || size > (nuint)XdndData.MaxBytes || _buffer.Length + (long)size > XdndData.MaxBytes)
            {
                g_bytes_unref(gbytes);
                FailAndRelease();
                return;
            }

            var chunk = new byte[(int)size];
            Marshal.Copy(dataPtr, chunk, 0, chunk.Length);
            g_bytes_unref(gbytes);
            _buffer.Write(chunk, 0, chunk.Length);

            ReadNextChunk();
        }

        public void AbortOnError() => FailAndRelease();

        void ReadNextChunk()
        {
            g_input_stream_read_bytes_async(
                _stream,
                (nuint)Gtk4ReadChunkBytes,
                GPriorityDefault,
                _cancellable,
                (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&OnStreamReadBytesV4,
                GCHandle.ToIntPtr(_selfHandle));
        }

        void CompleteSuccessAndRelease()
        {
            if (ReferenceEquals(_window._pendingDropReadV4, this))
                _window._pendingDropReadV4 = null;

            uint finishAction = 0;
            if (!IsStale)
            {
                var payload = GtkDragDropLogic.DecodePayload(
                    _resolvedMime ?? _fallbackMime,
                    _buffer.ToArray(),
                    static p => new LinuxStorageFile(p),
                    static p => new LinuxStorageFolder(p));
                var effect = _window._dragSession.CompleteDrop(_window.Events as IWindowDragDropEvents, payload, out var allowed);
                finishAction = GtkDragDropLogic.ToSingleGdkAction(gtk4: true, effect, allowed);
            }
            CleanupNative(finishAction, callFinish: true);
        }

        void FailAndRelease()
        {
            if (ReferenceEquals(_window._pendingDropReadV4, this))
                _window._pendingDropReadV4 = null;

            if (!IsStale)
                _window._dragSession.FailDrop(_window.Events as IWindowDragDropEvents);

            CleanupNative(finishAction: 0, callFinish: true);
        }

        void CleanupNative(uint finishAction, bool callFinish)
        {
            if (_disposed) return;
            _disposed = true;

            if (callFinish && !_finished && _drop != IntPtr.Zero)
            {
                _finished = true;
                gdk_drop_finish(_drop, finishAction);
            }
            if (_stream != IntPtr.Zero)
            {
                g_object_unref(_stream);
                _stream = IntPtr.Zero;
            }
            if (_drop != IntPtr.Zero)
            {
                g_object_unref(_drop);
                _drop = IntPtr.Zero;
            }
            if (_cancellable != IntPtr.Zero)
            {
                g_object_unref(_cancellable);
                _cancellable = IntPtr.Zero;
            }
            if (_selfHandle.IsAllocated)
                _selfHandle.Free();
            _buffer.Dispose();
        }
    }

    #endregion

    #region GTK3 callbacks

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int OnDragMotionV3(IntPtr widget, IntPtr context, int x, int y, uint time, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win) || win._closed || context == IntPtr.Zero) return 0;
        try { return win.HandleDragMotionV3(context, x, y, time) ? 1 : 0; }
        catch (Exception ex) { win.ReportInputError(ex); return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnDragLeaveV3(IntPtr widget, IntPtr context, uint time, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win) || win._closed) return;
        try { win.HandleDragLeaveV3(context); }
        catch (Exception ex) { win.ReportInputError(ex); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int OnDragDropV3(IntPtr widget, IntPtr context, int x, int y, uint time, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win) || win._closed || context == IntPtr.Zero) return 0;
        try { return win.HandleDragDropV3(widget, context, x, y, time) ? 1 : 0; }
        catch (Exception ex) { win.ReportInputError(ex); return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnDragDataReceivedV3(IntPtr widget, IntPtr context, int x, int y, IntPtr selectionData, uint info, uint time, IntPtr area)
    {
        if (!s_byWidget.TryGetValue(area, out var win) || context == IntPtr.Zero) return;
        try { win.HandleDragDataReceivedV3(context, selectionData, time); }
        catch (Exception ex)
        {
            gtk_drag_finish(context, 0, 0, time);
            if (!win._closed)
            {
                win._dragSession.FailDrop(win.Events as IWindowDragDropEvents);
                win.ReportInputError(ex);
            }
        }
    }

    bool HandleDragMotionV3(IntPtr context, int x, int y, uint time)
    {
        var listener = Events as IWindowDragDropEvents;
        if (listener is null)
        {
            gdk_drag_status(context, 0, time);
            return false;
        }

        if (_gtk3ActiveContext != IntPtr.Zero && _gtk3ActiveContext != context)
            _dragSession.HandleLeave(listener);
        _gtk3ActiveContext = context;

        var mimes = _dragSession.IsEntered ? null : ReadContextTargetMimesV3(context);
        var allowed = GtkDragDropLogic.ResolveAllowedEffects(
            gtk4: false,
            gdk_drag_context_get_actions(context),
            gdk_drag_context_get_suggested_action(context));

        if (!_dragSession.IsEntered && (allowed == DragDropEffects.None || GtkDragDropLogic.ChoosePreferredMime(mimes) is null))
        {
            gdk_drag_status(context, 0, time);
            return false;
        }

        var chosen = _dragSession.HandleMotion(listener, mimes, new Point(x, y), allowed, ReadDropModifiersV3());
        uint gdkAction = GtkDragDropLogic.ToSingleGdkAction(gtk4: false, chosen, allowed);
        gdk_drag_status(context, gdkAction, time);
        // 返回 true 保持窗口处于活动拖放目标，避免在非落点空白区域移动时被 GTK3 提前触发 drag-leave。
        return true;
    }

    void HandleDragLeaveV3(IntPtr context)
    {
        if (_gtk3ActiveContext != IntPtr.Zero && context != IntPtr.Zero && _gtk3ActiveContext != context)
            return;

        // GTK3 在真正触发 drag-drop 之前总是先发 drag-leave；延迟到主循环下一轮，若紧接着收到 drag-drop 则自动取消。
        int token = _dragSession.ScheduleDeferredLeave();
        if (token == 0) return;

        _platform.Dispatcher.Post(() =>
        {
            if (_closed) return;
            _dragSession.FlushDeferredLeave(token, Events as IWindowDragDropEvents);
            if (!_dragSession.IsEntered && !_dragSession.IsDropPending)
                _gtk3ActiveContext = IntPtr.Zero;
        });
    }

    bool HandleDragDropV3(IntPtr widget, IntPtr context, int x, int y, uint time)
    {
        var listener = Events as IWindowDragDropEvents;
        var allowed = GtkDragDropLogic.ResolveAllowedEffects(
            gtk4: false,
            gdk_drag_context_get_actions(context),
            gdk_drag_context_get_suggested_action(context));

        if (!_dragSession.TryBeginDrop(listener, new Point(x, y), allowed, ReadDropModifiersV3(), out string? preferredMime))
        {
            _gtk3ActiveContext = IntPtr.Zero;
            gtk_drag_finish(context, 0, 0, time);
            return true;
        }

        IntPtr targetAtom = FindTargetAtomV3(widget, context, preferredMime);
        if (targetAtom == IntPtr.Zero)
        {
            _gtk3ActiveContext = IntPtr.Zero;
            _dragSession.FailDrop(listener);
            gtk_drag_finish(context, 0, 0, time);
            return true;
        }

        gtk_drag_get_data(widget, context, targetAtom, time);
        return true;
    }

    void HandleDragDataReceivedV3(IntPtr context, IntPtr selectionData, uint time)
    {
        if (_closed)
        {
            gtk_drag_finish(context, 0, 0, time);
            return;
        }
        if (!_dragSession.IsDropPending) return;

        _gtk3ActiveContext = IntPtr.Zero;
        DataTransfer? payload = null;

        if (selectionData != IntPtr.Zero)
        {
            int length = 0;
            IntPtr dataPtr = gtk_selection_data_get_data_with_length(selectionData, &length);
            if (dataPtr != IntPtr.Zero && length > 0 && length <= XdndData.MaxBytes)
            {
                var bytes = new byte[length];
                Marshal.Copy(dataPtr, bytes, 0, length);
                string? mime = ReadAtomNameV3(gtk_selection_data_get_target(selectionData)) ?? _dragSession.PreferredMime;
                payload = GtkDragDropLogic.DecodePayload(
                    mime,
                    bytes,
                    static p => new LinuxStorageFile(p),
                    static p => new LinuxStorageFolder(p));
            }
        }

        var effect = _dragSession.CompleteDrop(Events as IWindowDragDropEvents, payload, out var allowed);
        uint gdkAction = GtkDragDropLogic.ToSingleGdkAction(gtk4: false, effect, allowed);
        int success = gdkAction != 0 ? 1 : 0;
        int del = gdkAction == GtkDragDropLogic.Gtk3ActionMove ? 1 : 0;
        gtk_drag_finish(context, success, del, time);
    }

    static KeyModifiers ReadDropModifiersV3()
    {
        if (gtk_get_current_event_state == null) return KeyModifiers.None;
        uint state = 0;
        return gtk_get_current_event_state(&state) != 0 ? GtkInput.Modifiers(state) : KeyModifiers.None;
    }

    static IReadOnlyList<string> ReadContextTargetMimesV3(IntPtr context)
    {
        GList* node = gdk_drag_context_list_targets(context);
        if (node == null) return Array.Empty<string>();

        var result = new List<string>();
        int count = 0;
        for (; node != null && count < MaxGtkOfferedTargets; node = node->Next, count++)
        {
            if (ReadAtomNameV3(node->Data) is { Length: > 0 } name)
                result.Add(name);
        }
        return result;
    }

    static IntPtr FindTargetAtomV3(IntPtr widget, IntPtr context, string? preferredMime)
    {
        if (!string.IsNullOrEmpty(preferredMime))
        {
            GList* node = gdk_drag_context_list_targets(context);
            int count = 0;
            for (; node != null && count < MaxGtkOfferedTargets; node = node->Next, count++)
            {
                if (ReadAtomNameV3(node->Data) is { } name
                    && string.Equals(name, preferredMime, StringComparison.OrdinalIgnoreCase))
                {
                    return node->Data;
                }
            }
        }
        return gtk_drag_dest_find_target(widget, context, IntPtr.Zero);
    }

    static string? ReadAtomNameV3(IntPtr atom)
    {
        if (atom == IntPtr.Zero) return null;
        IntPtr ptr = gdk_atom_name(atom);
        if (ptr == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(ptr); }
        finally { g_free(ptr); }
    }

    #endregion
}
