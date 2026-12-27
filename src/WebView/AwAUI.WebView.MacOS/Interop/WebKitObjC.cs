using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AwAUI.Graphics;

namespace AwAUI.WebView.MacOS.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct NSPoint { public double X, Y; }

[StructLayout(LayoutKind.Sequential)]
internal struct NSSize { public double Width, Height; }

[StructLayout(LayoutKind.Sequential)]
internal struct NSRange
{
    public nuint Location, Length;
    public NSRange(nuint location, nuint length) { Location = location; Length = length; }
}

[StructLayout(LayoutKind.Sequential)]
internal struct NSRect
{
    public NSPoint Origin;
    public NSSize Size;
    public NSRect(double x, double y, double w, double h)
    {
        Origin = new NSPoint { X = x, Y = y };
        Size = new NSSize { Width = w, Height = h };
    }
}

/// <summary>
/// WebKit.framework 的裸 Objective-C 运行时互操作（design/31 §4.2，延续 D13 策略）：
/// 全部采用 blittable 签名，不依赖 net-macos workload，兼容 netstandard2.0 与 NativeAOT。
/// </summary>
internal static unsafe class WebKitObjC
{
    const string LibObjC = "/usr/lib/libobjc.A.dylib";
    const string LibSystem = "/usr/lib/libSystem.B.dylib";
    const string LibCoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const int RTLD_LAZY = 0x1;
    const int RTLD_GLOBAL = 0x8;
    const uint kCGImageAlphaPremultipliedFirst = 2;
    const uint kCGBitmapByteOrder32Little = 2u << 12;
    const int kCGBlendModeCopy = 17;

    static readonly IntPtr s_rtldDefault = new(-2);
    static readonly ConcurrentDictionary<string, IntPtr> s_classes = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, IntPtr> s_sels = new(StringComparer.Ordinal);
    static readonly List<Delegate> s_pinnedDelegates = new();
    static readonly object s_initGate = new();
    static int s_webKitLoaded;
    static IntPtr s_webKitHandle;
    static IntPtr s_nsConcreteGlobalBlock;
    static IntPtr s_dispatchMainQueue;
    static IntPtr s_evalBlockDescriptor;

#if !NET8_0_OR_GREATER
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void DispatchFunction(IntPtr context);
    static readonly DispatchFunction s_dispatchTrampoline = OnDispatchMain;
#endif
    static IntPtr s_dispatchTrampolinePtr;

    [DllImport(LibSystem, EntryPoint = "dlopen")] static extern IntPtr DlOpen(byte* path, int mode);
    [DllImport(LibSystem, EntryPoint = "dlsym")] static extern IntPtr DlSym(IntPtr handle, byte* symbol);
    [DllImport(LibSystem)] static extern void dispatch_async_f(IntPtr queue, IntPtr context, IntPtr work);

    [DllImport(LibCoreGraphics)] static extern IntPtr CGColorSpaceCreateDeviceRGB();
    [DllImport(LibCoreGraphics)] static extern IntPtr CGColorSpaceCreateWithName(IntPtr name);
    [DllImport(LibCoreGraphics)] static extern void CGContextSetBlendMode(IntPtr context, int mode);
    [DllImport(LibCoreGraphics)] public static extern IntPtr CGColorCreateGenericRGB(double r, double g, double b, double a);
    [DllImport(LibCoreGraphics)] public static extern void CGColorRelease(IntPtr color);
    [DllImport(LibCoreGraphics)] public static extern IntPtr CGImageRetain(IntPtr image);
    [DllImport(LibCoreGraphics)] public static extern void CGImageRelease(IntPtr image);
    [DllImport(LibCoreGraphics)] static extern UIntPtr CGImageGetWidth(IntPtr image);
    [DllImport(LibCoreGraphics)] static extern UIntPtr CGImageGetHeight(IntPtr image);
    [DllImport(LibCoreGraphics)] static extern IntPtr CGBitmapContextCreate(IntPtr data, UIntPtr width, UIntPtr height, UIntPtr bitsPerComponent, UIntPtr bytesPerRow, IntPtr space, uint bitmapInfo);
    [DllImport(LibCoreGraphics)] static extern void CGContextDrawImage(IntPtr context, NSRect rect, IntPtr image);
    [DllImport(LibCoreGraphics)] static extern void CGContextRelease(IntPtr context);

    [DllImport(LibObjC)] static extern IntPtr objc_getClass(byte* name);
    [DllImport(LibObjC)] static extern IntPtr sel_registerName(byte* name);
    [DllImport(LibObjC)] static extern IntPtr objc_allocateClassPair(IntPtr superclass, byte* name, UIntPtr extraBytes);
    [DllImport(LibObjC)] static extern void objc_registerClassPair(IntPtr cls);
    [DllImport(LibObjC)] static extern byte class_addMethod(IntPtr cls, IntPtr sel, IntPtr imp, byte* types);
    [DllImport(LibObjC)] public static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(LibObjC)] public static extern void objc_autoreleasePoolPop(IntPtr pool);

    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, IntPtr b);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, long b, byte c);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, NSRect rect, IntPtr config);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, byte* utf8);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr SendAt(IntPtr self, IntPtr sel, nuint index);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr SendBytes(IntPtr self, IntPtr sel, byte* bytes, nuint length);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern nint SendRead(IntPtr self, IntPtr sel, byte* buffer, nuint maxLength);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr SendHttpResponse(IntPtr self, IntPtr sel, IntPtr url, long statusCode, IntPtr httpVersion, IntPtr headers);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr SendBoolObj(IntPtr self, IntPtr sel, byte value);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr SendRgba(IntPtr self, IntPtr sel, double r, double g, double b, double a);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a, IntPtr b);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a, IntPtr b, nuint options, IntPtr context);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoidBool(IntPtr self, IntPtr sel, byte value);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoidDouble(IntPtr self, IntPtr sel, double value);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoidULong(IntPtr self, IntPtr sel, ulong value);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern byte SendByte(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern byte SendByte(IntPtr self, IntPtr sel, IntPtr a);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern byte* SendUtf8(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern nuint SendNUInt(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern long SendLong(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] static extern IntPtr SendChars(IntPtr self, IntPtr sel, char* chars, nuint length);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] static extern void SendGetChars(IntPtr self, IntPtr sel, char* buffer, NSRange range);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a, IntPtr b, IntPtr c, IntPtr d, IntPtr e);

    public static bool EnsureWebKitLoaded()
    {
        if (Volatile.Read(ref s_webKitLoaded) != 0) return true;
        lock (s_initGate)
        {
            if (Volatile.Read(ref s_webKitLoaded) != 0) return true;
            IntPtr handle = s_webKitHandle;
            if (handle == IntPtr.Zero)
            {
                var path = Encoding.UTF8.GetBytes("/System/Library/Frameworks/WebKit.framework/WebKit\0");
                fixed (byte* p = path)
                    handle = DlOpen(p, RTLD_LAZY | RTLD_GLOBAL);
                if (handle == IntPtr.Zero) return false;
                s_webKitHandle = handle;
            }

            if (s_nsConcreteGlobalBlock == IntPtr.Zero)
            {
                var sym = Encoding.UTF8.GetBytes("_NSConcreteGlobalBlock\0");
                fixed (byte* p = sym)
                    s_nsConcreteGlobalBlock = DlSym(s_rtldDefault, p);
            }
            if (s_dispatchMainQueue == IntPtr.Zero)
            {
                var qSym = Encoding.UTF8.GetBytes("_dispatch_main_q\0");
                fixed (byte* p = qSym)
                    s_dispatchMainQueue = DlSym(s_rtldDefault, p);
            }
            if (s_dispatchTrampolinePtr == IntPtr.Zero)
            {
#if NET8_0_OR_GREATER
                s_dispatchTrampolinePtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&OnDispatchMain;
#else
                s_dispatchTrampolinePtr = Marshal.GetFunctionPointerForDelegate(s_dispatchTrampoline);
#endif
            }
            if (Class("WKWebView") == IntPtr.Zero) return false;
            Volatile.Write(ref s_webKitLoaded, 1);
            return true;
        }
    }

    /// <summary>投递回调到 macOS GCD 主队列执行（确保 WKURLSchemeTask / AppKit 调用线程安全）。</summary>
    public static void DispatchMainAsync(Action action)
    {
        if (action is null) return;
        if (s_dispatchMainQueue == IntPtr.Zero || s_dispatchTrampolinePtr == IntPtr.Zero)
        {
            action();
            return;
        }
        var handle = GCHandle.Alloc(action, GCHandleType.Normal);
        dispatch_async_f(s_dispatchMainQueue, GCHandle.ToIntPtr(handle), s_dispatchTrampolinePtr);
    }

#if NET8_0_OR_GREATER
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
#endif
    static void OnDispatchMain(IntPtr context)
    {
        try
        {
            var handle = GCHandle.FromIntPtr(context);
            var action = (Action)handle.Target!;
            handle.Free();
            action();
        }
        catch { }
    }

    /// <summary>
    /// 取出 NSImage 背后的 CGImage 并 +1 引用（NSImage 仅可在主线程安全访问；CGImage 不可变，可交给任意线程栅格化）。
    /// 调用方负责 <see cref="CGImageRelease"/>。
    /// </summary>
    public static IntPtr CopyCGImage(IntPtr nsImage)
    {
        if (nsImage == IntPtr.Zero) return IntPtr.Zero;
        IntPtr cgImage = Send(nsImage, Sel("CGImageForProposedRect:context:hints:"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return cgImage == IntPtr.Zero ? IntPtr.Zero : CGImageRetain(cgImage);
    }

    /// <summary>
    /// 将 CGImage 栅格化为 <see cref="Bitmap"/>（BGRA8888 预乘、sRGB；线程安全，可在线程池执行）。
    /// 选用 Apple 原生字节序（32Little + PremultipliedFirst）与 AwAUI Metal 图层一致的 sRGB 色彩空间：
    /// WebKit 快照本身即 sRGB/BGRA 时 CoreGraphics 走 memcpy 快路径，既省去逐像素通道重排与色彩匹配，
    /// 也避免旧实现（DeviceRGB）冻结快照与实时页面之间的色偏。GPU 后端直接以 Bgra8Unorm 上传。
    /// </summary>
    public static Bitmap? ConvertCGImageToBitmap(IntPtr cgImage)
    {
        if (cgImage == IntPtr.Zero) return null;
        int w = (int)(ulong)CGImageGetWidth(cgImage);
        int h = (int)(ulong)CGImageGetHeight(cgImage);
        if (w <= 0 || h <= 0) return null;

        IntPtr space = SnapshotColorSpace;
        if (space == IntPtr.Zero) return null;

        var bitmap = new Bitmap(new PixelSize(w, h), PixelFormat.Bgra8888);
        IntPtr ctx = CGBitmapContextCreate(
            bitmap.Address,
            (UIntPtr)(uint)w,
            (UIntPtr)(uint)h,
            (UIntPtr)8u,
            (UIntPtr)(uint)bitmap.RowBytes,
            space,
            kCGImageAlphaPremultipliedFirst | kCGBitmapByteOrder32Little);
        if (ctx == IntPtr.Zero)
        {
            bitmap.Dispose();
            return null;
        }
        try
        {
            CGContextSetBlendMode(ctx, kCGBlendModeCopy);
            CGContextDrawImage(ctx, new NSRect(0, 0, w, h), cgImage);
        }
        finally
        {
            CGContextRelease(ctx);
        }
        bitmap.Invalidate();
        return bitmap;
    }

    static IntPtr s_snapshotColorSpace;

    /// <summary>进程级缓存的 sRGB 色彩空间（不可用时回退 DeviceRGB），与 AwAUI macOS Metal 图层保持一致。</summary>
    static IntPtr SnapshotColorSpace
    {
        get
        {
            if (s_snapshotColorSpace != IntPtr.Zero) return s_snapshotColorSpace;
            lock (s_initGate)
            {
                if (s_snapshotColorSpace != IntPtr.Zero) return s_snapshotColorSpace;
                IntPtr space = IntPtr.Zero;
                var sym = Encoding.UTF8.GetBytes("kCGColorSpaceSRGB\0");
                IntPtr namePtr;
                fixed (byte* p = sym) namePtr = DlSym(s_rtldDefault, p);
                if (namePtr != IntPtr.Zero)
                {
                    IntPtr name = Marshal.ReadIntPtr(namePtr);
                    if (name != IntPtr.Zero) space = CGColorSpaceCreateWithName(name);
                }
                if (space == IntPtr.Zero) space = CGColorSpaceCreateDeviceRGB();
                s_snapshotColorSpace = space;
                return space;
            }
        }
    }

    public static IntPtr Class(string name) =>
        s_classes.GetOrAdd(name, static n =>
        {
            var bytes = Encoding.UTF8.GetBytes(n + "\0");
            fixed (byte* p = bytes) return objc_getClass(p);
        });

    public static IntPtr Sel(string name) =>
        s_sels.GetOrAdd(name, static n =>
        {
            var bytes = Encoding.UTF8.GetBytes(n + "\0");
            fixed (byte* p = bytes) return sel_registerName(p);
        });

    public static IntPtr Retain(IntPtr obj) => obj == IntPtr.Zero ? IntPtr.Zero : Send(obj, Sel("retain"));

    public static void Release(IntPtr obj)
    {
        if (obj != IntPtr.Zero) SendVoid(obj, Sel("release"));
    }

    /// <summary>
    /// 创建 autoreleased NSString：直接以 UTF-16 码元构造（NSString 原生存储），
    /// 不产生任何托管中间分配（旧实现为 <c>text + "\0"</c> 拼接 + UTF-8 编码两次整串拷贝），
    /// 也不会被内嵌 NUL 截断。
    /// </summary>
    public static IntPtr ToNSString(string? text)
    {
        text ??= string.Empty;
        fixed (char* p = text)
            return SendChars(Class("NSString"), Sel("stringWithCharacters:length:"), p, (nuint)text.Length);
    }

    /// <summary>
    /// 读取 NSString：按 UTF-16 长度一次性 <c>getCharacters:range:</c> 拷入新字符串，
    /// 省去 UTF8String 的原生转码缓冲、逐字节 strlen 扫描与 UTF-8 解码三步。
    /// </summary>
    public static string FromNSString(IntPtr nsString)
    {
        if (nsString == IntPtr.Zero) return string.Empty;
        nuint len = SendNUInt(nsString, Sel("length"));
        if (len == 0) return string.Empty;
        if (len > int.MaxValue) throw new OutOfMemoryException("NSString is too large to marshal.");
        return string.Create((int)len, nsString, static (span, ns) =>
        {
            fixed (char* dst = span)
                SendGetChars(ns, Sel("getCharacters:range:"), dst, new NSRange(0, (nuint)span.Length));
        });
    }

    public static IntPtr ToNSUrl(Uri uri)
    {
        IntPtr str = ToNSString(uri.AbsoluteUri);
        return Send(Class("NSURL"), Sel("URLWithString:"), str);
    }

    public static IntPtr CreateNSError(string domain, long code)
    {
        IntPtr cls = Class("NSError");
        if (cls == IntPtr.Zero) return IntPtr.Zero;
        return Send(cls, Sel("errorWithDomain:code:userInfo:"), ToNSString(domain), new IntPtr(code), IntPtr.Zero);
    }

    public static void PinDelegate(Delegate d)
    {
        lock (s_pinnedDelegates) s_pinnedDelegates.Add(d);
    }

    public static IntPtr RegisterClass(string className, string superClassName, (string Selector, string TypeEncoding, IntPtr Imp)[] methods)
    {
        IntPtr existing = Class(className);
        if (existing != IntPtr.Zero) return existing;

        IntPtr super = Class(superClassName);
        var nameBytes = Encoding.UTF8.GetBytes(className + "\0");
        IntPtr cls;
        fixed (byte* p = nameBytes)
            cls = objc_allocateClassPair(super, p, UIntPtr.Zero);
        if (cls == IntPtr.Zero) return IntPtr.Zero;

        for (int i = 0; i < methods.Length; i++)
        {
            var types = Encoding.UTF8.GetBytes(methods[i].TypeEncoding + "\0");
            fixed (byte* pt = types)
                class_addMethod(cls, Sel(methods[i].Selector), methods[i].Imp, pt);
        }
        objc_registerClassPair(cls);
        s_classes[className] = cls;
        return cls;
    }

    // ------------------------------------------------------------ 最小 ObjC Block ABI（GlobalBlock 包装）

    [StructLayout(LayoutKind.Sequential)]
    struct BlockDescriptor
    {
        public ulong Reserved;
        public ulong Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ContextBlockLiteral
    {
        public IntPtr Isa;
        public int Flags;
        public int Reserved;
        public IntPtr Invoke;
        public IntPtr Descriptor;
        public IntPtr ContextHandle;
    }

    const int BLOCK_IS_GLOBAL = 1 << 28;

    /// <summary>
    /// 分配一枚带托管上下文的 Objective-C GlobalBlock（libclosure 对 GlobalBlock 的 copy/release 均为 no-op，
    /// 不会提前释放内存；回调触发后由托管侧调用 <see cref="FreeContextBlock"/> 释放块内存与 GCHandle）。
    /// </summary>
    public static IntPtr AllocContextBlock(IntPtr invokePtr, object context)
    {
        if (s_nsConcreteGlobalBlock == IntPtr.Zero || invokePtr == IntPtr.Zero)
            throw new InvalidOperationException("Objective-C block runtime symbol _NSConcreteGlobalBlock is unavailable.");
        EnsureEvalDescriptor();
        var handle = GCHandle.Alloc(context, GCHandleType.Normal);
        var ptr = (ContextBlockLiteral*)Marshal.AllocHGlobal(sizeof(ContextBlockLiteral));
        ptr->Isa = s_nsConcreteGlobalBlock;
        ptr->Flags = BLOCK_IS_GLOBAL;
        ptr->Reserved = 0;
        ptr->Invoke = invokePtr;
        ptr->Descriptor = s_evalBlockDescriptor;
        ptr->ContextHandle = GCHandle.ToIntPtr(handle);
        return (IntPtr)ptr;
    }

    public static T TakeContextAndFreeBlock<T>(IntPtr blockPtr) where T : class
    {
        var ptr = (ContextBlockLiteral*)blockPtr;
        var handle = GCHandle.FromIntPtr(ptr->ContextHandle);
        var target = (T)handle.Target!;
        handle.Free();
        ptr->ContextHandle = IntPtr.Zero;
        // 延迟到下一个主队列轮次释放：WebKit 在调用完 block->invoke 后会紧接着执行 Block_release(block)
        // 读取 block->flags（BLOCK_IS_GLOBAL 为 no-op），立即释放会导致 use-after-free。
        IntPtr toFree = blockPtr;
        DispatchMainAsync(() => Marshal.FreeHGlobal(toFree));
        return target;
    }

    /// <summary>调用 Objective-C 传入的 void(^)(NSInteger) 决策块（如 navigationAction decisionHandler）。</summary>
    public static void InvokeLongDecisionBlock(IntPtr blockPtr, long value)
    {
        if (blockPtr == IntPtr.Zero) return;
        // Block_layout 偏移：isa(ptr) + flags(4) + reserved(4) + invoke(ptr)
        IntPtr invokePtr = Marshal.ReadIntPtr(blockPtr, IntPtr.Size + 8);
        if (invokePtr == IntPtr.Zero) return;
        var fn = (delegate* unmanaged[Cdecl]<IntPtr, long, void>)invokePtr;
        fn(blockPtr, value);
    }

    static void EnsureEvalDescriptor()
    {
        if (s_evalBlockDescriptor != IntPtr.Zero) return;
        lock (s_initGate)
        {
            if (s_evalBlockDescriptor != IntPtr.Zero) return;
            var desc = (BlockDescriptor*)Marshal.AllocHGlobal(sizeof(BlockDescriptor));
            desc->Reserved = 0;
            desc->Size = (ulong)sizeof(ContextBlockLiteral);
            s_evalBlockDescriptor = (IntPtr)desc;
        }
    }
}
