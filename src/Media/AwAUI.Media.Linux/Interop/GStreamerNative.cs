using System;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Graphics;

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

    public const uint GstMapRead = 1u << 0;

    /// <summary>自绘合成模式使用的 GStreamer <c>appsink</c> 视频输出支路描述（统一转为 BGRA 帧）。</summary>
    public const string CompositedAppSinkPipeline =
        "videoconvert ! video/x-raw,format=BGRA ! appsink name=awaui_sink drop=true max-buffers=2 sync=true";

    public const string CompositedAppSinkElementName = "awaui_sink";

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

    /// <summary>创建自绘合成模式的 <c>videoconvert ! appsink</c> 视频输出 Bin 及内部 <c>appsink</c> 元素。</summary>
    public virtual bool CreateCompositedVideoSink(out IntPtr sinkBin, out IntPtr appSink)
    {
        sinkBin = IntPtr.Zero;
        appSink = IntPtr.Zero;
        return false;
    }

    /// <summary>以零阻塞方式从 <c>appsink</c> 拉取最新 BGRA 视频帧并写入帧池位图。</summary>
    public virtual bool TryPullVideoFrame(IntPtr appSink, bool preroll, MediaBitmapFramePool pool, out Bitmap? frame)
    {
        frame = null;
        return false;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct GstMapInfoLayout
{
    public IntPtr Memory;
    public uint Flags;
    public IntPtr Data;
    public nuint Size;
    public nuint MaxSize;
    public IntPtr UserData0;
    public IntPtr UserData1;
    public IntPtr UserData2;
    public IntPtr UserData3;
    public IntPtr Reserved0;
    public IntPtr Reserved1;
    public IntPtr Reserved2;
    public IntPtr Reserved3;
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
    IntPtr _libGstApp;
    IntPtr _libGObject;

    delegate* unmanaged[Cdecl]<int*, IntPtr*, IntPtr*, int> _gstInitCheck;
    delegate* unmanaged[Cdecl]<byte*, byte*, IntPtr> _gstElementFactoryMake;
    delegate* unmanaged[Cdecl]<byte*, int, IntPtr*, IntPtr> _gstParseBinFromDescription;
    delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr> _gstBinGetByName;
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
    delegate* unmanaged[Cdecl]<IntPtr, ulong, IntPtr> _gstAppSinkTryPullSample;
    delegate* unmanaged[Cdecl]<IntPtr, ulong, IntPtr> _gstAppSinkTryPullPreroll;
    delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _gstSampleGetBuffer;
    delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _gstSampleGetCaps;
    delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr> _gstCapsGetStructure;
    delegate* unmanaged[Cdecl]<IntPtr, byte*, int*, int> _gstStructureGetInt;
    delegate* unmanaged[Cdecl]<IntPtr, GstMapInfoLayout*, uint, int> _gstBufferMap;
    delegate* unmanaged[Cdecl]<IntPtr, GstMapInfoLayout*, void> _gstBufferUnmap;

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

    static IntPtr TryDlOpen(string name)
    {
        return NativeLibrary.TryLoad(name, out IntPtr handle) ? handle : IntPtr.Zero;
    }

    static IntPtr Sym(IntPtr lib, string name)
    {
        if (lib == IntPtr.Zero) return IntPtr.Zero;
        return NativeLibrary.TryGetExport(lib, name, out IntPtr sym) ? sym : IntPtr.Zero;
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
            _libGstApp = TryDlOpen("libgstapp-1.0.so.0");

            if (_libGObject == IntPtr.Zero || _libGst == IntPtr.Zero)
            {
                _initError = "System GStreamer 1.0 libraries (libgstreamer-1.0.so.0 / libgobject-2.0.so.0) were not found.";
                error = _initError;
                return false;
            }

            _gstInitCheck = (delegate* unmanaged[Cdecl]<int*, IntPtr*, IntPtr*, int>)Sym(_libGst, "gst_init_check");
            _gstElementFactoryMake = (delegate* unmanaged[Cdecl]<byte*, byte*, IntPtr>)Sym(_libGst, "gst_element_factory_make");
            _gstParseBinFromDescription = (delegate* unmanaged[Cdecl]<byte*, int, IntPtr*, IntPtr>)Sym(_libGst, "gst_parse_bin_from_description");
            _gstBinGetByName = (delegate* unmanaged[Cdecl]<IntPtr, byte*, IntPtr>)Sym(_libGst, "gst_bin_get_by_name");
            _gstElementSetState = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)Sym(_libGst, "gst_element_set_state");
            _gstElementSeek = (delegate* unmanaged[Cdecl]<IntPtr, double, int, uint, int, long, int, long, int>)Sym(_libGst, "gst_element_seek");
            _gstElementQueryPosition = (delegate* unmanaged[Cdecl]<IntPtr, int, long*, int>)Sym(_libGst, "gst_element_query_position");
            _gstElementQueryDuration = (delegate* unmanaged[Cdecl]<IntPtr, int, long*, int>)Sym(_libGst, "gst_element_query_duration");
            _gstElementGetBus = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(_libGst, "gst_element_get_bus");
            _gstBusPopFiltered = (delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr>)Sym(_libGst, "gst_bus_pop_filtered");
            _gstMessageParseBuffering = (delegate* unmanaged[Cdecl]<IntPtr, int*, void>)Sym(_libGst, "gst_message_parse_buffering");
            _gstMiniObjectUnref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(_libGst, "gst_mini_object_unref");
            _gstObjectUnref = (delegate* unmanaged[Cdecl]<IntPtr, void>)Sym(_libGst, "gst_object_unref");
            _gstSampleGetBuffer = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(_libGst, "gst_sample_get_buffer");
            _gstSampleGetCaps = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Sym(_libGst, "gst_sample_get_caps");
            _gstCapsGetStructure = (delegate* unmanaged[Cdecl]<IntPtr, uint, IntPtr>)Sym(_libGst, "gst_caps_get_structure");
            _gstStructureGetInt = (delegate* unmanaged[Cdecl]<IntPtr, byte*, int*, int>)Sym(_libGst, "gst_structure_get_int");
            _gstBufferMap = (delegate* unmanaged[Cdecl]<IntPtr, GstMapInfoLayout*, uint, int>)Sym(_libGst, "gst_buffer_map");
            _gstBufferUnmap = (delegate* unmanaged[Cdecl]<IntPtr, GstMapInfoLayout*, void>)Sym(_libGst, "gst_buffer_unmap");
            if (_libGstVideo != IntPtr.Zero)
                _gstVideoOverlaySetWindowHandle = (delegate* unmanaged[Cdecl]<IntPtr, nuint, void>)Sym(_libGstVideo, "gst_video_overlay_set_window_handle");
            if (_libGstApp != IntPtr.Zero)
            {
                _gstAppSinkTryPullSample = (delegate* unmanaged[Cdecl]<IntPtr, ulong, IntPtr>)Sym(_libGstApp, "gst_app_sink_try_pull_sample");
                _gstAppSinkTryPullPreroll = (delegate* unmanaged[Cdecl]<IntPtr, ulong, IntPtr>)Sym(_libGstApp, "gst_app_sink_try_pull_preroll");
            }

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

    public override bool CreateCompositedVideoSink(out IntPtr sinkBin, out IntPtr appSink)
    {
        sinkBin = IntPtr.Zero;
        appSink = IntPtr.Zero;
        if (_gstParseBinFromDescription == null || _gstBinGetByName == null
            || _gstAppSinkTryPullSample == null || _gstSampleGetBuffer == null
            || _gstSampleGetCaps == null || _gstCapsGetStructure == null
            || _gstStructureGetInt == null || _gstBufferMap == null || _gstBufferUnmap == null)
            return false;

        var desc = Encoding.UTF8.GetBytes(LinuxMediaInteropMath.CompositedAppSinkPipeline + "\0");
        IntPtr err = IntPtr.Zero;
        IntPtr bin;
        fixed (byte* pDesc = desc)
            bin = _gstParseBinFromDescription(pDesc, 1, &err);
        if (bin == IntPtr.Zero) return false;

        var name = Encoding.UTF8.GetBytes(LinuxMediaInteropMath.CompositedAppSinkElementName + "\0");
        IntPtr sink;
        fixed (byte* pName = name)
            sink = _gstBinGetByName(bin, pName);
        if (sink == IntPtr.Zero)
        {
            UnrefObject(bin);
            return false;
        }

        sinkBin = bin;
        appSink = sink;
        return true;
    }

    static readonly byte[] s_widthKey = Encoding.UTF8.GetBytes("width\0");
    static readonly byte[] s_heightKey = Encoding.UTF8.GetBytes("height\0");

    public override bool TryPullVideoFrame(IntPtr appSink, bool preroll, MediaBitmapFramePool pool, out Bitmap? frame)
    {
        frame = null;
        if (appSink == IntPtr.Zero || pool is null || _gstMiniObjectUnref == null) return false;

        IntPtr sample = preroll
            ? (_gstAppSinkTryPullPreroll != null ? _gstAppSinkTryPullPreroll(appSink, 0) : IntPtr.Zero)
            : (_gstAppSinkTryPullSample != null ? _gstAppSinkTryPullSample(appSink, 0) : IntPtr.Zero);
        if (sample == IntPtr.Zero) return false;

        try
        {
            IntPtr caps = _gstSampleGetCaps(sample);
            IntPtr buf = _gstSampleGetBuffer(sample);
            if (caps == IntPtr.Zero || buf == IntPtr.Zero) return false;

            IntPtr structure = _gstCapsGetStructure(caps, 0);
            if (structure == IntPtr.Zero) return false;

            int width = 0, height = 0;
            fixed (byte* pW = s_widthKey)
            fixed (byte* pH = s_heightKey)
            {
                if (_gstStructureGetInt(structure, pW, &width) == 0 || _gstStructureGetInt(structure, pH, &height) == 0)
                    return false;
            }
            if (width <= 0 || height <= 0) return false;

            GstMapInfoLayout map = default;
            if (_gstBufferMap(buf, &map, LinuxMediaInteropMath.GstMapRead) == 0) return false;
            try
            {
                if (map.Data == IntPtr.Zero) return false;
                int minRowBytes = checked(width * 4);
                nuint minTotal = (nuint)minRowBytes * (nuint)height;
                if (map.Size < minTotal) return false;

                int rowBytes = minRowBytes;
                if (map.Size > minTotal && (map.Size % (nuint)height) == 0)
                {
                    nuint inferred = map.Size / (nuint)height;
                    if (inferred <= int.MaxValue && (int)inferred >= minRowBytes)
                        rowBytes = (int)inferred;
                }

                var bmp = pool.Rent(width, height, PixelFormat.Bgra8888);
                MediaBitmapFramePool.CopyOpaque32BitRows(map.Data, rowBytes, bmp);
                frame = bmp;
                return true;
            }
            finally
            {
                _gstBufferUnmap(buf, &map);
            }
        }
        finally
        {
            _gstMiniObjectUnref(sample);
        }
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
