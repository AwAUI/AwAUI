using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Graphics;

namespace AwAUI.WebView.MacOS.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct NSPoint { public double X, Y; }

[StructLayout(LayoutKind.Sequential)]
internal struct NSSize { public double Width, Height; }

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
    const uint kCGImageAlphaPremultipliedLast = 1;

    static readonly IntPtr s_rtldDefault = new(-2);
    static readonly ConcurrentDictionary<string, IntPtr> s_classes = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, IntPtr> s_sels = new(StringComparer.Ordinal);
    static readonly List<Delegate> s_pinnedDelegates = new();
    static readonly object s_initGate = new();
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
    [DllImport(LibCoreGraphics)] static extern void CGColorSpaceRelease(IntPtr space);
    [DllImport(LibCoreGraphics)] public static extern IntPtr CGColorCreateGenericRGB(double r, double g, double b, double a);
    [DllImport(LibCoreGraphics)] public static extern void CGColorRelease(IntPtr color);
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
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr SendBytes(IntPtr self, IntPtr sel, byte* bytes, nuint length);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr SendHttpResponse(IntPtr self, IntPtr sel, IntPtr url, long statusCode, IntPtr httpVersion, IntPtr headers);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr SendBoolObj(IntPtr self, IntPtr sel, byte value);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a, IntPtr b);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoidBool(IntPtr self, IntPtr sel, byte value);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoidDouble(IntPtr self, IntPtr sel, double value);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoidULong(IntPtr self, IntPtr sel, ulong value);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern byte SendByte(IntPtr self, IntPtr sel);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern byte SendByte(IntPtr self, IntPtr sel, IntPtr a);
    [DllImport(LibObjC, EntryPoint = "objc_msgSend")] public static extern byte* SendUtf8(IntPtr self, IntPtr sel);

    public static bool EnsureWebKitLoaded()
    {
        if (s_webKitHandle != IntPtr.Zero) return true;
        lock (s_initGate)
        {
            if (s_webKitHandle != IntPtr.Zero) return true;
            var path = Encoding.UTF8.GetBytes("/System/Library/Frameworks/WebKit.framework/WebKit\0");
            fixed (byte* p = path)
                s_webKitHandle = DlOpen(p, RTLD_LAZY | RTLD_GLOBAL);
            if (s_webKitHandle == IntPtr.Zero) return false;

            var sym = Encoding.UTF8.GetBytes("_NSConcreteGlobalBlock\0");
            fixed (byte* p = sym)
                s_nsConcreteGlobalBlock = DlSym(s_rtldDefault, p);
            var qSym = Encoding.UTF8.GetBytes("_dispatch_main_q\0");
            fixed (byte* p = qSym)
                s_dispatchMainQueue = DlSym(s_rtldDefault, p);
#if NET8_0_OR_GREATER
            s_dispatchTrampolinePtr = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&OnDispatchMain;
#else
            s_dispatchTrampolinePtr = Marshal.GetFunctionPointerForDelegate(s_dispatchTrampoline);
#endif
            return Class("WKWebView") != IntPtr.Zero;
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

    /// <summary>将 AppKit <c>NSImage*</c> 栅格化为 <see cref="Bitmap"/>（RGBA8888 预乘，零中间数组拷贝）。</summary>
    public static Bitmap? ConvertNSImageToBitmap(IntPtr nsImage)
    {
        if (nsImage == IntPtr.Zero) return null;
        IntPtr cgImage = Send(nsImage, Sel("CGImageForProposedRect:context:hints:"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (cgImage == IntPtr.Zero) return null;

        int w = (int)(ulong)CGImageGetWidth(cgImage);
        int h = (int)(ulong)CGImageGetHeight(cgImage);
        if (w <= 0 || h <= 0) return null;

        var bitmap = new Bitmap(new PixelSize(w, h), PixelFormat.Rgba8888);
        IntPtr space = CGColorSpaceCreateDeviceRGB();
        if (space == IntPtr.Zero)
        {
            bitmap.Dispose();
            return null;
        }
        try
        {
            IntPtr ctx = CGBitmapContextCreate(
                bitmap.Address,
                (UIntPtr)(uint)w,
                (UIntPtr)(uint)h,
                (UIntPtr)8u,
                (UIntPtr)(uint)bitmap.RowBytes,
                space,
                kCGImageAlphaPremultipliedLast);
            if (ctx == IntPtr.Zero)
            {
                bitmap.Dispose();
                return null;
            }
            try
            {
                CGContextDrawImage(ctx, new NSRect(0, 0, w, h), cgImage);
            }
            finally
            {
                CGContextRelease(ctx);
            }
            bitmap.Invalidate();
            return bitmap;
        }
        finally
        {
            CGColorSpaceRelease(space);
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

    public static IntPtr ToNSString(string? text)
    {
        var utf8 = Encoding.UTF8.GetBytes((text ?? string.Empty) + "\0");
        fixed (byte* p = utf8)
            return Send(Class("NSString"), Sel("stringWithUTF8String:"), p);
    }

    public static string FromNSString(IntPtr nsString)
    {
        if (nsString == IntPtr.Zero) return string.Empty;
        byte* ptr = SendUtf8(nsString, Sel("UTF8String"));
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

    public static IntPtr ToNSUrl(Uri uri)
    {
        IntPtr str = ToNSString(uri.AbsoluteUri);
        return Send(Class("NSURL"), Sel("URLWithString:"), str);
    }

    public static IntPtr ToNSData(byte[] bytes)
    {
        if (bytes.Length == 0) return Send(Class("NSData"), Sel("data"));
        fixed (byte* p = bytes)
            return SendBytes(Class("NSData"), Sel("dataWithBytes:length:"), p, (nuint)bytes.Length);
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
