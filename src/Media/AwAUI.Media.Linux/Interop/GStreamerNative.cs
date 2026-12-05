using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AwAUI.Media.Linux.Interop;

/// <summary>GStreamer 1.0 常量、时间与标志位纯逻辑换算（不依赖 Linux 共享库，跨平台可单元测试）。</summary>
public static class LinuxMediaInteropMath
{
    public const int GstStateVoidPending = 0;
    public const int GstStateNull = 1;
    public const int GstStateReady = 2;
    public const int GstStatePaused = 3;
    public const int GstStatePlaying = 4;

    public const int GstFormatTime = 3;

    public const uint GstSeekFlagFlush = 1u << 0;
    public const uint GstSeekFlagAccurate = 1u << 1;
    public const uint GstSeekFlagKeyUnit = 1u << 2;

    public const int GstSeekTypeNone = 0;
    public const int GstSeekTypeSet = 1;

    public const uint GstMessageEos = 1u << 0;
    public const uint GstMessageError = 1u << 1;
    public const uint GstMessageBuffering = 1u << 5;
    public const uint GstMessageStateChanged = 1u << 6;
    public const uint GstMessageDurationChanged = 1u << 19;
    public const uint GstMessageAsyncDone = 1u << 21;

    public const uint GstPlayFlagVideo = 1u << 0;
    public const uint GstPlayFlagAudio = 1u << 1;
    public const uint GstPlayFlagText = 1u << 2;
    public const uint GstPlayFlagSoftVolume = 1u << 4;

    /// <summary>按媒体类型构造 playbin 的 <c>flags</c> 位掩码（纯音频显式关闭视频渲染管线）。</summary>
    public static uint ComputePlaybinFlags(MediaKind kind) => kind == MediaKind.Video
        ? (GstPlayFlagVideo | GstPlayFlagAudio | GstPlayFlagSoftVolume)
        : (GstPlayFlagAudio | GstPlayFlagSoftVolume);

    /// <summary>将 <see cref="TimeSpan"/> 转为 GStreamer 纳秒时间戳（1 tick = 100 ns）。</summary>
    public static long ToNanoseconds(TimeSpan time) => time <= TimeSpan.Zero ? 0L : checked(time.Ticks * 100L);

    public static TimeSpan FromNanoseconds(long ns) => ns <= 0 ? TimeSpan.Zero : TimeSpan.FromTicks(ns / 100L);

    public static MediaPlaybackState FromGstState(int gstState) => gstState switch
    {
        GstStatePlaying => MediaPlaybackState.Playing,
        GstStatePaused => MediaPlaybackState.Paused,
        GstStateReady => MediaPlaybackState.Stopped,
        _ => MediaPlaybackState.Idle,
    };
}

/// <summary>GStreamer 1.0 底层调用抽象（默认走 <c>dlopen</c> 系统库，单元测试可注入替身）。</summary>
public abstract class GstMediaApi
{
    public abstract bool EnsureInitialized(out string? error);
    public abstract IntPtr CreateElement(string factoryName, string? instanceName);
    public abstract void SetObjectStringProperty(IntPtr obj, string propertyName, string value);
    public abstract void SetObjectDoubleProperty(IntPtr obj, string propertyName, double value);
    public abstract void SetObjectBooleanProperty(IntPtr obj, string propertyName, bool value);
    public abstract void SetObjectUIntProperty(IntPtr obj, string propertyName, uint value);
    public abstract void SetObjectProperty(IntPtr obj, string propertyName, IntPtr valueObj);
    public abstract IntPtr GetObjectProperty(IntPtr obj, string propertyName);
    public abstract int SetState(IntPtr element, int gstState);
    public abstract bool Seek(IntPtr element, double rate, long positionNs);
    public abstract bool QueryPosition(IntPtr element, out long positionNs);
    public abstract bool QueryDuration(IntPtr element, out long durationNs);
    public abstract IntPtr GetBus(IntPtr element);
    public abstract bool TryPopBusMessage(IntPtr bus, uint mask, out uint messageType, out int bufferingPercent);
    public abstract void SetVideoOverlayWindowHandle(IntPtr overlay, nuint windowHandle);
    public abstract void UnrefObject(IntPtr obj);
}

[StructLayout(LayoutKind.Sequential)]
internal struct GValue
{
    public nuint GType;
    public ulong Data0;
    public ulong Data1;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GParamSpecLayout
{
    public IntPtr TypeClass;
    public IntPtr Name;
    public uint Flags;
    public nuint ValueType;
    public nuint OwnerType;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GstMiniObjectLayout
{
    public nuint Type;
    public int RefCount;
    public int LockState;
    public uint Flags;
    public IntPtr Copy;
    public IntPtr Dispose;
    public IntPtr Free;
    public uint PrivUInt;
    public IntPtr PrivPointer;
}

/// <summary>基于 <c>dlopen</c> 动态加载系统 GStreamer 1.0（<c>libgstreamer-1.0.so.0</c> / <c>libgstvideo-1.0.so.0</c> / <c>libgobject-2.0.so.0</c>）的零依赖实现。</summary>
internal sealed unsafe class NativeGstMediaApi : GstMediaApi
{
    const int RTLD_LAZY = 0x1;
    const int RTLD_GLOBAL = 0x100;

    // GType fundamental constants (gtype.h)
    const nuint G_TYPE_BOOLEAN = 5 << 2;
    const nuint G_TYPE_UINT = 7 << 2;
    const nuint G_TYPE_DOUBLE = 15 << 2;
    const nuint G_TYPE_STRING = 16 << 2;
    const nuint G_TYPE_OBJECT = 20 << 2;

    static readonly object s_gate = new();
    bool _initialized;
    string? _initError;

    IntPtr _libGst;
    IntPtr _libGstVideo;
    IntPtr _libGObject;

    delegate* unmanaged[Cdecl]<int*, IntPtr*, IntPtr*, int> _gstInitCheck;
    delegate* unmanaged[Cdecl]<byte*, byte*, IntPtr> _gstElementFactoryMake;
    delegate* unmanaged[Cdecl]<IntPtr, int, int> _gstElementSetState;
    delegate* unmanaged[Cdecl]<IntPtr, double, int, uint, int, long, int, long, int> _gstElementSeek;
    delegate* unmanaged[Cdecl]<IntPtr, int, long*, int> _gstElementQueryPosition;
    delegate* unmanaged[Cdecl]<IntPtr, int, long*, int> _gstElementQueryDuration;
    delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _gstElementGetBus;
    delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr> _gstBusPopFiltered;
    delegate* unmanaged[Cdecl]<IntPtr, int*, void> _gstMessageParseBuffering;
    delegate* unmanaged[Cdecl]<IntPtr, void> _gstMiniObjectUnref;
    delegate* unmanaged[Cdecl]<IntPtr, void> _gstObjectUnref;
    delegate* unmanaged[Cdecl]<IntPtr, nuint, void> _gstVideoOverlaySetWindowHandle;

    delegate* unmanaged[Cdecl]<GValue*, nuint, GValue*> _gValueInit;
    delegate* unmanaged[Cdecl]<GValue*, void> _gValueUnset;
    delegate* unmanaged[Cdecl]<GValue*, byte*, void> _gValueSetString;
    delegate* unmanaged[Cdecl]<GValue*, double, void> _gValueSetDouble;
    delegate* unmanaged[Cdecl]<GValue*, int, void> _gValueSetBoolean;
    delegate* unmanaged[Cdecl]<GValue*, uint, void> _gValueSetUInt;
    delegate* unmanaged[Cdecl]<GValue*, IntPtr, void> _gValueSetObject;
    delegate* unmanaged[Cdecl]<GValue*, IntPtr> _gValueDupObject;
    delegate* unmanaged[Cdecl]<GValue*, uint, void> _gValueSetFlags;
    delegate* unmanaged[Cdecl]<IntPtr, byte*, GParamSpecLayout*> _gObjectClassFindProperty;
    delegate* unmanaged[Cdecl]<IntPtr, byte*, GValue*, void> _gObjectSetProperty;
    delegate* unmanaged[Cdecl]<IntPtr, byte*, GValue*, void> _gObjectGetProperty;
    delegate* unmanaged[Cdecl]<IntPtr, void> _gObjectUnref;

#if NETSTANDARD2_0
    [DllImport("libdl.so.2", EntryPoint = "dlopen")] static extern IntPtr DlOpen2(byte* path, int flags);
    [DllImport("libdl.so.2", EntryPoint = "dlsym")] static extern IntPtr DlSym2(IntPtr handle, byte* symbol);
#endif

    static IntPtr TryDlOpen(string name)
    {
#if NET8_0_OR_GREATER
        return NativeLibrary.TryLoad(name, out IntPtr handle) ? handle : IntPtr.Zero;
#else
        var bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = bytes)
        {
            try { return DlOpen2(p, RTLD_LAZY | RTLD_GLOBAL); }
            catch { return IntPtr.Zero; }
        }
#endif
    }

    static IntPtr Sym(IntPtr lib, string name)
    {
        if (lib == IntPtr.Zero) return IntPtr.Zero;
#if NET8_0_OR_GREATER
        return NativeLibrary.TryGetExport(lib, name, out IntPtr sym) ? sym : IntPtr.Zero;
#else
        var bytes = Encoding.UTF8.GetBytes(name + "\0");
        fixed (byte* p = bytes) return DlSym2(lib, p);
#endif
    }

    public override bool EnsureInitialized(out string? error)
    {
        if (_initialized)
        {
            error = _initError;
            return _initError is null;
        }
        lock (s_gate)
        {
            if (_initialized)
            {
                error = _initError;
                return _initError is null;
            }
            _initialized = true;

            _libGObject = TryDlOpen("libgobject-2.0.so.0");
            _libGst = TryDlOpen("libgstreamer-1.0.so.0");
            _libGstVideo = TryDlOpen("libgstvideo-1.0.so.0");

            if (_libGObject == IntPtr.Zero || _libGst == IntPtr.Zero)
            {
                _initError = "System GStreamer 1.0 libraries (libgstreamer-1.0.so.0 / libgobject-2.0.so.0) were not found.";
                error = _initError;
                return false;
            }

            _gstInitCheck = (delegate* unmanaged[Cdecl]<int*, IntPtr*, IntPtr*, int>)Sym(_libGst, "gst_init_check");
            _gstElementFactoryMake = (delegate* unmanaged[Cdecl]<byte*, byte*, IntPtr>)Sym(_libGst, "gst_element_factory_make");
            _gstElementSetState = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)Sym(_libGst, "gst_element_set_state");
            _gstElementSeek = (delegate* unmanaged[Cdecl]<IntPtr, double, int, uint, int, long, int, long, int>)Sym(_libGst, "gst_element_seek");
            _gstElementQueryPosition = (delegate* unmanaged[Cdecl]<IntPtr, int, long*, int>)Sym(_libGst, "gst_element_query_position");
            _gstElementQueryDuration = (delegate* unmanaged[Cdecl]<IntPtr, int, long*, int>)Sym(_libGst, "gst_element_query_duration");
            _gstElementGetBus = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(_libGst, "gst_element_get_bus");
            _gstBusPopFiltered = (delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr>)Sym(_libGst, "gst_bus_pop_filtered");
            _gstMessageParseBuffering = (delegate* unmanaged[Cdecl]<IntPtr, int*, void>)Sym(_libGst, "gst_message_parse_buffering");
            _gstMiniObjectUnref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(_libGst, "gst_mini_object_unref");
            _gstObjectUnref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(_libGst, "gst_object_unref");
            if (_libGstVideo != IntPtr.Zero)
                _gstVideoOverlaySetWindowHandle = (delegate* unmanaged[Cdecl]<IntPtr, nuint, void>)Sym(_libGstVideo, "gst_video_overlay_set_window_handle");

            _gValueInit = (delegate* unmanaged[Cdecl]<GValue*, nuint, GValue*>)Sym(_libGObject, "g_value_init");
            _gValueUnset = (delegate* unmanaged[Cdecl]<GValue*, void>)Sym(_libGObject, "g_value_unset");
            _gValueSetString = (delegate* unmanaged[Cdecl]<GValue*, byte*, void>)Sym(_libGObject, "g_value_set_string");
            _gValueSetDouble = (delegate* unmanaged[Cdecl]<GValue*, double, void>)Sym(_libGObject, "g_value_set_double");
            _gValueSetBoolean = (delegate* unmanaged[Cdecl]<GValue*, int, void>)Sym(_libGObject, "g_value_set_boolean");
            _gValueSetUInt = (delegate* unmanaged[Cdecl]<GValue*, uint, void>)Sym(_libGObject, "g_value_set_uint");
            _gValueSetObject = (delegate* unmanaged[Cdecl]<GValue*, IntPtr, void>)Sym(_libGObject, "g_value_set_object");
            _gValueDupObject = (delegate* unmanaged[Cdecl]<GValue*, IntPtr>)Sym(_libGObject, "g_value_dup_object");
            _gValueSetFlags = (delegate* unmanaged[Cdecl]<GValue*, uint, void>)Sym(_libGObject, "g_value_set_flags");
            _gObjectClassFindProperty = (delegate* unmanaged[Cdecl]<IntPtr, byte*, GParamSpecLayout*>)Sym(_libGObject, "g_object_class_find_property");
            _gObjectSetProperty = (delegate* unmanaged[Cdecl]<IntPtr, byte*, GValue*, void>)Sym(_libGObject, "g_object_set_property");
            _gObjectGetProperty = (delegate* unmanaged[Cdecl]<IntPtr, byte*, GValue*, void>)Sym(_libGObject, "g_object_get_property");
            _gObjectUnref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(_libGObject, "g_object_unref");

            if (_gstInitCheck == null || _gstElementFactoryMake == null || _gstElementSetState == null || _gObjectSetProperty == null)
            {
                _initError = "Required GStreamer 1.0 exports are missing.";
                error = _initError;
                return false;
            }

            int argc = 0;
            IntPtr argv = IntPtr.Zero;
            IntPtr gerr = IntPtr.Zero;
            if (_gstInitCheck(&argc, &argv, &gerr) == 0)
            {
                _initError = "gst_init_check failed.";
                error = _initError;
                return false;
            }

            error = null;
            return true;
        }
    }

    public override IntPtr CreateElement(string factoryName, string? instanceName)
    {
        if (_gstElementFactoryMake == null) return IntPtr.Zero;
        var f = Encoding.UTF8.GetBytes(factoryName + "\0");
        if (instanceName is null)
        {
            fixed (byte* pf = f) return _gstElementFactoryMake(pf, null);
        }
        var n = Encoding.UTF8.GetBytes(instanceName + "\0");
        fixed (byte* pf = f)
        fixed (byte* pn = n)
            return _gstElementFactoryMake(pf, pn);
    }

    public override void SetObjectStringProperty(IntPtr obj, string propertyName, string value)
    {
        if (obj == IntPtr.Zero || _gObjectSetProperty == null) return;
        GValue v = default;
        _gValueInit(&v, G_TYPE_STRING);
        var valBytes = Encoding.UTF8.GetBytes(value + "\0");
        var nameBytes = Encoding.UTF8.GetBytes(propertyName + "\0");
        fixed (byte* pv = valBytes)
        fixed (byte* pn = nameBytes)
        {
            _gValueSetString(&v, pv);
            _gObjectSetProperty(obj, pn, &v);
        }
        _gValueUnset(&v);
    }

    public override void SetObjectDoubleProperty(IntPtr obj, string propertyName, double value)
    {
        if (obj == IntPtr.Zero || _gObjectSetProperty == null) return;
        GValue v = default;
        _gValueInit(&v, G_TYPE_DOUBLE);
        _gValueSetDouble(&v, value);
        SetPropertyUtf8(obj, propertyName, &v);
        _gValueUnset(&v);
    }

    public override void SetObjectBooleanProperty(IntPtr obj, string propertyName, bool value)
    {
        if (obj == IntPtr.Zero || _gObjectSetProperty == null) return;
        GValue v = default;
        _gValueInit(&v, G_TYPE_BOOLEAN);
        _gValueSetBoolean(&v, value ? 1 : 0);
        SetPropertyUtf8(obj, propertyName, &v);
        _gValueUnset(&v);
    }

    void SetPropertyUtf8(IntPtr obj, string propertyName, GValue* value)
    {
#if NET8_0_OR_GREATER
        int maxBytes = Encoding.UTF8.GetMaxByteCount(propertyName.Length) + 1;
        if (maxBytes <= 128)
        {
            Span<byte> buf = stackalloc byte[maxBytes];
            int n = Encoding.UTF8.GetBytes(propertyName.AsSpan(), buf);
            buf[n] = 0;
            fixed (byte* pn = buf) _gObjectSetProperty(obj, pn, value);
            return;
        }
#endif
        var nameBytes = Encoding.UTF8.GetBytes(propertyName + "\0");
        fixed (byte* pn = nameBytes) _gObjectSetProperty(obj, pn, value);
    }

    public override void SetObjectUIntProperty(IntPtr obj, string propertyName, uint value)
    {
        if (obj == IntPtr.Zero || _gObjectSetProperty == null) return;
        var nameBytes = Encoding.UTF8.GetBytes(propertyName + "\0");
        fixed (byte* pn = nameBytes)
        {
            // 若属性为 GFlags（如 playbin 的 GstPlayFlags），通过 GParamSpec 获取精确 GType，避免类型不匹配警告
            if (_gObjectClassFindProperty != null && _gValueSetFlags != null)
            {
                IntPtr klass = *(IntPtr*)obj;
                GParamSpecLayout* pspec = klass != IntPtr.Zero ? _gObjectClassFindProperty(klass, pn) : null;
                if (pspec != null && pspec->ValueType != G_TYPE_UINT && pspec->ValueType != 0)
                {
                    GValue fv = default;
                    _gValueInit(&fv, pspec->ValueType);
                    _gValueSetFlags(&fv, value);
                    _gObjectSetProperty(obj, pn, &fv);
                    _gValueUnset(&fv);
                    return;
                }
            }
            GValue v = default;
            _gValueInit(&v, G_TYPE_UINT);
            _gValueSetUInt(&v, value);
            _gObjectSetProperty(obj, pn, &v);
            _gValueUnset(&v);
        }
    }

    public override void SetObjectProperty(IntPtr obj, string propertyName, IntPtr valueObj)
    {
        if (obj == IntPtr.Zero || _gObjectSetProperty == null) return;
        GValue v = default;
        _gValueInit(&v, G_TYPE_OBJECT);
        _gValueSetObject(&v, valueObj);
        var nameBytes = Encoding.UTF8.GetBytes(propertyName + "\0");
        fixed (byte* pn = nameBytes) _gObjectSetProperty(obj, pn, &v);
        _gValueUnset(&v);
    }

    public override IntPtr GetObjectProperty(IntPtr obj, string propertyName)
    {
        if (obj == IntPtr.Zero || _gObjectGetProperty == null || _gValueDupObject == null) return IntPtr.Zero;
        GValue v = default;
        _gValueInit(&v, G_TYPE_OBJECT);
        var nameBytes = Encoding.UTF8.GetBytes(propertyName + "\0");
        fixed (byte* pn = nameBytes) _gObjectGetProperty(obj, pn, &v);
        // 使用 g_value_dup_object 持有强引用，避免随后的 g_value_unset 提前释放返回对象
        IntPtr result = _gValueDupObject(&v);
        _gValueUnset(&v);
        return result;
    }

    public override int SetState(IntPtr element, int gstState) =>
        element != IntPtr.Zero && _gstElementSetState != null ? _gstElementSetState(element, gstState) : 0;

    public override bool Seek(IntPtr element, double rate, long positionNs)
    {
        if (element == IntPtr.Zero || _gstElementSeek == null) return false;
        uint flags = LinuxMediaInteropMath.GstSeekFlagFlush | LinuxMediaInteropMath.GstSeekFlagKeyUnit;
        return _gstElementSeek(
            element,
            rate,
            LinuxMediaInteropMath.GstFormatTime,
            flags,
            LinuxMediaInteropMath.GstSeekTypeSet,
            positionNs,
            LinuxMediaInteropMath.GstSeekTypeNone,
            -1) != 0;
    }

    public override bool QueryPosition(IntPtr element, out long positionNs)
    {
        long cur = 0;
        bool ok = element != IntPtr.Zero && _gstElementQueryPosition != null
            && _gstElementQueryPosition(element, LinuxMediaInteropMath.GstFormatTime, &cur) != 0;
        positionNs = cur;
        return ok;
    }

    public override bool QueryDuration(IntPtr element, out long durationNs)
    {
        long dur = 0;
        bool ok = element != IntPtr.Zero && _gstElementQueryDuration != null
            && _gstElementQueryDuration(element, LinuxMediaInteropMath.GstFormatTime, &dur) != 0;
        durationNs = dur;
        return ok;
    }

    public override IntPtr GetBus(IntPtr element) =>
        element != IntPtr.Zero && _gstElementGetBus != null ? _gstElementGetBus(element) : IntPtr.Zero;

    public override bool TryPopBusMessage(IntPtr bus, uint mask, out uint messageType, out int bufferingPercent)
    {
        messageType = 0;
        bufferingPercent = 100;
        if (bus == IntPtr.Zero || _gstBusPopFiltered == null) return false;
        IntPtr msg = _gstBusPopFiltered(bus, mask);
        if (msg == IntPtr.Zero) return false;
        try
        {
            // GstMessage 布局：GstMiniObject mini_object 之后紧跟 GstMessageType type (uint32)
            messageType = *(uint*)((byte*)msg + sizeof(GstMiniObjectLayout));
            if (messageType == LinuxMediaInteropMath.GstMessageBuffering && _gstMessageParseBuffering != null)
            {
                int pct = 100;
                _gstMessageParseBuffering(msg, &pct);
                bufferingPercent = pct;
            }
            return true;
        }
        finally
        {
            if (_gstMiniObjectUnref != null) _gstMiniObjectUnref(msg);
        }
    }

    public override void SetVideoOverlayWindowHandle(IntPtr overlay, nuint windowHandle)
    {
        if (overlay != IntPtr.Zero && _gstVideoOverlaySetWindowHandle != null)
            _gstVideoOverlaySetWindowHandle(overlay, windowHandle);
    }

    public override void UnrefObject(IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        if (_gObjectUnref != null) _gObjectUnref(obj);
        else if (_gstObjectUnref != null) _gstObjectUnref(obj);
    }
}

internal static class X11ChildWindowNative
{
    [DllImport("libX11.so.6")]
    public static extern ulong XCreateSimpleWindow(
        IntPtr display, ulong parent, int x, int y, uint width, uint height, uint borderWidth, ulong border, ulong background);

    [DllImport("libX11.so.6")]
    public static extern int XDestroyWindow(IntPtr display, ulong window);

    [DllImport("libX11.so.6")]
    public static extern int XFlush(IntPtr display);
}
