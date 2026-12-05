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

    [DllImport(LibSystem, EntryPoint = "dlopen")] static extern IntPtr DlOpen(byte* path, int mode);
    [DllImport(LibObjC)] static extern IntPtr objc_getClass(byte* name);
    [DllImport(LibObjC)] static extern IntPtr sel_registerName(byte* name);
    [DllImport(LibObjC)] public static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(LibObjC)] public static extern void objc_autoreleasePoolPop(IntPtr pool);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, IntPtr b);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, CGRect rect);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, byte* utf8);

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

    public static bool EnsureFrameworksLoaded()
    {
        if (s_avFoundationHandle != IntPtr.Zero) return true;
        lock (s_initGate)
        {
            if (s_avFoundationHandle != IntPtr.Zero) return true;
            var cmPath = Encoding.UTF8.GetBytes("/System/Library/Frameworks/CoreMedia.framework/CoreMedia\0");
            fixed (byte* p = cmPath) s_coreMediaHandle = DlOpen(p, RTLD_LAZY | RTLD_GLOBAL);

            var avPath = Encoding.UTF8.GetBytes("/System/Library/Frameworks/AVFoundation.framework/AVFoundation\0");
            fixed (byte* p = avPath) s_avFoundationHandle = DlOpen(p, RTLD_LAZY | RTLD_GLOBAL);

            return s_avFoundationHandle != IntPtr.Zero && Class("AVPlayer") != IntPtr.Zero;
        }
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
