using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace AwAUI.Media.MacOS.Interop;

/// <summary>CoreMedia <c>CMTime</c> 原生 ABI 结构体（24 字节，x64 与 arm64 对齐一致）。</summary>
[StructLayout(LayoutKind.Sequential)]
public struct CMTime : IEquatable<CMTime>
{
    public const uint FlagValid = 1u << 0;
    public const uint FlagHasBeenRounded = 1u << 1;
    public const uint FlagPositiveInfinity = 1u << 2;
    public const uint FlagNegativeInfinity = 1u << 3;
    public const uint FlagIndefinite = 1u << 4;

    public long Value;
    public int Timescale;
    public uint Flags;
    public long Epoch;

    public bool IsValid => (Flags & FlagValid) != 0;
    public bool IsIndefinite => (Flags & FlagIndefinite) != 0;
    public bool IsNumeric => IsValid && (Flags & (FlagPositiveInfinity | FlagNegativeInfinity | FlagIndefinite)) == 0;

    public static CMTime Zero => new() { Value = 0, Timescale = 600, Flags = FlagValid, Epoch = 0 };

    public bool Equals(CMTime other) =>
        Value == other.Value && Timescale == other.Timescale && Flags == other.Flags && Epoch == other.Epoch;

    public override bool Equals(object? obj) => obj is CMTime other && Equals(other);
    public override int GetHashCode() => unchecked((Value.GetHashCode() * 397) ^ Timescale ^ (int)Flags);
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGPoint { public double X, Y; }

[StructLayout(LayoutKind.Sequential)]
internal struct CGSize { public double Width, Height; }

[StructLayout(LayoutKind.Sequential)]
internal struct CGRect
{
    public CGPoint Origin;
    public CGSize Size;

    public CGRect(double x, double y, double w, double h)
    {
        Origin = new CGPoint { X = x, Y = y };
        Size = new CGSize { Width = w, Height = h };
    }
}

/// <summary>macOS AVFoundation 纯逻辑换算（不依赖 Darwin 动态库，跨平台可单元测试）。</summary>
public static class MacMediaInteropMath
{
    public const int DefaultTimescale = 600;

    public const string GravityResizeAspect = "AVLayerVideoGravityResizeAspect";
    public const string GravityResizeAspectFill = "AVLayerVideoGravityResizeAspectFill";
    public const string GravityResize = "AVLayerVideoGravityResize";

    /// <summary>CoreVideo <c>kCVPixelFormatType_32BGRA</c>（'BGRA' = 0x42475241）。</summary>
    public const uint CVPixelFormatType32BGRA = 0x42475241u;

    /// <summary>CoreVideo <c>kCVPixelBufferLock_ReadOnly</c>。</summary>
    public const ulong CVPixelBufferLockReadOnly = 1UL;

    public static CMTime FromTimeSpan(TimeSpan time, int timescale = DefaultTimescale)
    {
        if (timescale <= 0) timescale = DefaultTimescale;
        double seconds = time <= TimeSpan.Zero ? 0.0 : time.TotalSeconds;
        long val = (long)Math.Round(seconds * timescale);
        return new CMTime
        {
            Value = val,
            Timescale = timescale,
            Flags = CMTime.FlagValid,
            Epoch = 0,
        };
    }

    public static TimeSpan ToTimeSpan(CMTime time)
    {
        if (!time.IsNumeric || time.Timescale <= 0) return TimeSpan.Zero;
        double seconds = (double)time.Value / time.Timescale;
        if (seconds <= 0.0 || double.IsNaN(seconds) || double.IsInfinity(seconds)) return TimeSpan.Zero;
        return TimeSpan.FromSeconds(seconds);
    }

    public static string ToVideoGravity(VideoStretch stretch) => stretch switch
    {
        VideoStretch.UniformToFill => GravityResizeAspectFill,
        VideoStretch.Fill => GravityResize,
        _ => GravityResizeAspect,
    };
}

/// <summary>
/// AVFoundation.framework 与 CoreMedia.framework 的裸 Objective-C 运行时互操作（D13 / D60）。
/// 全部采用 blittable 签名，兼容 netstandard2.0 与 NativeAOT。
/// </summary>
internal static unsafe class AVFoundationObjC
{
    const string LibObjC = "/usr/lib/libobjc.A.dylib";
    const string LibSystem = "/usr/lib/libSystem.B.dylib";
    const int RTLD_LAZY = 0x1;
    const int RTLD_GLOBAL = 0x8;

    static readonly ConcurrentDictionary<string, IntPtr> s_classes = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, IntPtr> s_sels = new(StringComparer.Ordinal);
    static readonly object s_initGate = new();
    static IntPtr s_avFoundationHandle;
    static IntPtr s_coreMediaHandle;
    static IntPtr s_coreVideoHandle;

    static delegate* unmanaged[Cdecl]<IntPtr, ulong, int> s_cvLockBaseAddress;
    static delegate* unmanaged[Cdecl]<IntPtr, ulong, int> s_cvUnlockBaseAddress;
    static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> s_cvGetBaseAddress;
    static delegate* unmanaged[Cdecl]<IntPtr, nuint> s_cvGetWidth;
    static delegate* unmanaged[Cdecl]<IntPtr, nuint> s_cvGetHeight;
    static delegate* unmanaged[Cdecl]<IntPtr, nuint> s_cvGetBytesPerRow;
    static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> s_cvGetIOSurface;
    static delegate* unmanaged[Cdecl]<IntPtr, void> s_cvRelease;
    static IntPtr s_kCVPixelBufferPixelFormatTypeKey;
    static IntPtr s_kCVPixelBufferIOSurfacePropertiesKey;

    [DllImport(LibSystem, EntryPoint = "dlopen")] static extern IntPtr DlOpen(byte* path, int mode);
    [DllImport(LibSystem, EntryPoint = "dlsym")] static extern IntPtr DlSym(IntPtr handle, byte* symbol);
    [DllImport(LibObjC)] static extern IntPtr objc_getClass(byte* name);
    [DllImport(LibObjC)] static extern IntPtr sel_registerName(byte* name);
    [DllImport(LibObjC)] public static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(LibObjC)] public static extern void objc_autoreleasePoolPop(IntPtr pool);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, IntPtr b);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, CGRect rect);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, byte* utf8);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr SendUInt(IntPtr self, IntPtr sel, uint value);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern byte SendByteCMTime(IntPtr self, IntPtr sel, CMTime time);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr SendCMTimeOutCMTime(IntPtr self, IntPtr sel, CMTime time, CMTime* outTime);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoidBool(IntPtr self, IntPtr sel, byte value);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoidFloat(IntPtr self, IntPtr sel, float value);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoidCMTime(IntPtr self, IntPtr sel, CMTime time);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern long SendLong(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern byte SendByte(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern CGSize SendCGSize(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] static extern CMTime SendCMTimeArm64(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend_stret")] static extern void SendCMTimeX64(out CMTime result, IntPtr self, IntPtr sel);

    public static CMTime SendCMTime(IntPtr self, IntPtr sel)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            SendCMTimeX64(out var res, self, sel);
            return res;
        }
        return SendCMTimeArm64(self, sel);
    }

    static IntPtr LoadSym(IntPtr handle, string symbol)
    {
        if (handle == IntPtr.Zero) return IntPtr.Zero;
        var bytes = Encoding.UTF8.GetBytes(symbol + "\0");
        fixed (byte* p = bytes) return DlSym(handle, p);
    }

    public static bool EnsureFrameworksLoaded()
    {
        if (s_avFoundationHandle != IntPtr.Zero) return true;
        lock (s_initGate)
        {
            if (s_avFoundationHandle != IntPtr.Zero) return true;
            var cmPath = Encoding.UTF8.GetBytes("/System/Library/Frameworks/CoreMedia.framework/CoreMedia\0");
            fixed (byte* p = cmPath) s_coreMediaHandle = DlOpen(p, RTLD_LAZY | RTLD_GLOBAL);

            var cvPath = Encoding.UTF8.GetBytes("/System/Library/Frameworks/CoreVideo.framework/CoreVideo\0");
            fixed (byte* p = cvPath) s_coreVideoHandle = DlOpen(p, RTLD_LAZY | RTLD_GLOBAL);

            var avPath = Encoding.UTF8.GetBytes("/System/Library/Frameworks/AVFoundation.framework/AVFoundation\0");
            fixed (byte* p = avPath) s_avFoundationHandle = DlOpen(p, RTLD_LAZY | RTLD_GLOBAL);

            if (s_coreVideoHandle != IntPtr.Zero)
            {
                s_cvLockBaseAddress = (delegate* unmanaged[Cdecl]<IntPtr, ulong, int>)LoadSym(s_coreVideoHandle, "CVPixelBufferLockBaseAddress");
                s_cvUnlockBaseAddress = (delegate* unmanaged[Cdecl]<IntPtr, ulong, int>)LoadSym(s_coreVideoHandle, "CVPixelBufferUnlockBaseAddress");
                s_cvGetBaseAddress = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)LoadSym(s_coreVideoHandle, "CVPixelBufferGetBaseAddress");
                s_cvGetWidth = (delegate* unmanaged[Cdecl]<IntPtr, nuint>)LoadSym(s_coreVideoHandle, "CVPixelBufferGetWidth");
                s_cvGetHeight = (delegate* unmanaged[Cdecl]<IntPtr, nuint>)LoadSym(s_coreVideoHandle, "CVPixelBufferGetHeight");
                s_cvGetBytesPerRow = (delegate* unmanaged[Cdecl]<IntPtr, nuint>)LoadSym(s_coreVideoHandle, "CVPixelBufferGetBytesPerRow");
                s_cvGetIOSurface = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)LoadSym(s_coreVideoHandle, "CVPixelBufferGetIOSurface");
                s_cvRelease = (delegate* unmanaged[Cdecl]<IntPtr, void>)LoadSym(s_coreVideoHandle, "CVPixelBufferRelease");

                IntPtr fmtKeySym = LoadSym(s_coreVideoHandle, "kCVPixelBufferPixelFormatTypeKey");
                if (fmtKeySym != IntPtr.Zero) s_kCVPixelBufferPixelFormatTypeKey = *(IntPtr*)fmtKeySym;
                IntPtr ioKeySym = LoadSym(s_coreVideoHandle, "kCVPixelBufferIOSurfacePropertiesKey");
                if (ioKeySym != IntPtr.Zero) s_kCVPixelBufferIOSurfacePropertiesKey = *(IntPtr*)ioKeySym;
            }

            return s_avFoundationHandle != IntPtr.Zero && Class("AVPlayer") != IntPtr.Zero;
        }
    }

    public static bool HasCoreVideo =>
        s_cvLockBaseAddress != null && s_cvUnlockBaseAddress != null && s_cvGetBaseAddress != null
        && s_cvGetWidth != null && s_cvGetHeight != null && s_cvGetBytesPerRow != null && s_cvRelease != null;

    public static IntPtr PixelBufferPixelFormatTypeKey =>
        s_kCVPixelBufferPixelFormatTypeKey != IntPtr.Zero ? s_kCVPixelBufferPixelFormatTypeKey : ToNSString("PixelFormatType");

    public static IntPtr PixelBufferIOSurfacePropertiesKey =>
        s_kCVPixelBufferIOSurfacePropertiesKey != IntPtr.Zero ? s_kCVPixelBufferIOSurfacePropertiesKey : ToNSString("IOSurfaceProperties");

    public static int CVPixelBufferLockBaseAddress(IntPtr pixelBuffer, ulong lockFlags) =>
        s_cvLockBaseAddress != null ? s_cvLockBaseAddress(pixelBuffer, lockFlags) : -1;

    public static int CVPixelBufferUnlockBaseAddress(IntPtr pixelBuffer, ulong lockFlags) =>
        s_cvUnlockBaseAddress != null ? s_cvUnlockBaseAddress(pixelBuffer, lockFlags) : -1;

    public static IntPtr CVPixelBufferGetBaseAddress(IntPtr pixelBuffer) =>
        s_cvGetBaseAddress != null ? s_cvGetBaseAddress(pixelBuffer) : IntPtr.Zero;

    public static int CVPixelBufferGetWidth(IntPtr pixelBuffer) =>
        s_cvGetWidth != null ? (int)s_cvGetWidth(pixelBuffer) : 0;

    public static int CVPixelBufferGetHeight(IntPtr pixelBuffer) =>
        s_cvGetHeight != null ? (int)s_cvGetHeight(pixelBuffer) : 0;

    public static int CVPixelBufferGetBytesPerRow(IntPtr pixelBuffer) =>
        s_cvGetBytesPerRow != null ? (int)s_cvGetBytesPerRow(pixelBuffer) : 0;

    public static IntPtr CVPixelBufferGetIOSurface(IntPtr pixelBuffer) =>
        s_cvGetIOSurface != null ? s_cvGetIOSurface(pixelBuffer) : IntPtr.Zero;

    public static void CVPixelBufferRelease(IntPtr pixelBuffer)
    {
        if (pixelBuffer != IntPtr.Zero && s_cvRelease != null) s_cvRelease(pixelBuffer);
    }

    public static IntPtr Class(string name) =>
        s_classes.GetOrAdd(name, static n =>
        {
#if NET8_0_OR_GREATER
            int maxBytes = Encoding.UTF8.GetMaxByteCount(n.Length) + 1;
            if (maxBytes <= 256)
            {
                Span<byte> buf = stackalloc byte[maxBytes];
                int written = Encoding.UTF8.GetBytes(n.AsSpan(), buf);
                buf[written] = 0;
                fixed (byte* p = buf) return objc_getClass(p);
            }
#endif
            var bytes = Encoding.UTF8.GetBytes(n + "\0");
            fixed (byte* p = bytes) return objc_getClass(p);
        });

    public static IntPtr Sel(string name) =>
        s_sels.GetOrAdd(name, static n =>
        {
#if NET8_0_OR_GREATER
            int maxBytes = Encoding.UTF8.GetMaxByteCount(n.Length) + 1;
            if (maxBytes <= 256)
            {
                Span<byte> buf = stackalloc byte[maxBytes];
                int written = Encoding.UTF8.GetBytes(n.AsSpan(), buf);
                buf[written] = 0;
                fixed (byte* p = buf) return sel_registerName(p);
            }
#endif
            var bytes = Encoding.UTF8.GetBytes(n + "\0");
            fixed (byte* p = bytes) return sel_registerName(p);
        });

    public static IntPtr ToNSString(string value)
    {
        IntPtr cls = Class("NSString");
        IntPtr sel = Sel("stringWithUTF8String:");
#if NET8_0_OR_GREATER
        int maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length) + 1;
        if (maxBytes <= 512)
        {
            Span<byte> buf = stackalloc byte[maxBytes];
            int written = Encoding.UTF8.GetBytes(value.AsSpan(), buf);
            buf[written] = 0;
            fixed (byte* p = buf) return Send(cls, sel, p);
        }
#endif
        var bytes = Encoding.UTF8.GetBytes(value + "\0");
        fixed (byte* p = bytes)
            return Send(cls, sel, p);
    }

    public static IntPtr ToNSURL(string uriString, bool isFilePath)
    {
        IntPtr nsStr = ToNSString(uriString);
        return isFilePath
            ? Send(Class("NSURL"), Sel("fileURLWithPath:"), nsStr)
            : Send(Class("NSURL"), Sel("URLWithString:"), nsStr);
    }

    public static void Retain(IntPtr obj)
    {
        if (obj != IntPtr.Zero) Send(obj, Sel("retain"));
    }

    public static void Release(IntPtr obj)
    {
        if (obj != IntPtr.Zero) SendVoid(obj, Sel("release"));
    }
}
