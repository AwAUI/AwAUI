using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AwAUI.MacOS.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct NSPoint { public double X, Y; public NSPoint(double x, double y) { X = x; Y = y; } }

[StructLayout(LayoutKind.Sequential)]
internal struct NSSize { public double Width, Height; public NSSize(double w, double h) { Width = w; Height = h; } }

[StructLayout(LayoutKind.Sequential)]
internal struct NSRect
{
    public NSPoint Origin;
    public NSSize Size;
    public NSRect(double x, double y, double w, double h) { Origin = new NSPoint(x, y); Size = new NSSize(w, h); }
}

[StructLayout(LayoutKind.Sequential)]
internal struct NSRange { public ulong Location, Length; }

/// <summary>
/// Objective-C 运行时的裸互操作。所有签名只用 blittable 类型（design/11），
/// 同一份代码可用于受支持的现代 .NET 运行时并且 NativeAOT 友好。
/// objc_msgSend 按调用约定声明多个重载，入口点相同。
/// </summary>
internal static unsafe class ObjC
{
    const string Lib = "/usr/lib/libobjc.A.dylib";

    [DllImport(Lib)] static extern IntPtr objc_getClass(byte* name);
    [DllImport(Lib)] static extern IntPtr sel_registerName(byte* name);
    [DllImport(Lib)] static extern IntPtr objc_allocateClassPair(IntPtr superclass, byte* name, UIntPtr extraBytes);
    [DllImport(Lib)] static extern void objc_registerClassPair(IntPtr cls);
    [DllImport(Lib)] static extern byte class_addMethod(IntPtr cls, IntPtr sel, IntPtr imp, byte* types);
    [DllImport(Lib)] static extern IntPtr objc_getProtocol(byte* name);
    [DllImport(Lib)] static extern byte class_addProtocol(IntPtr cls, IntPtr protocol);
    [DllImport(Lib)] public static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(Lib)] public static extern void objc_autoreleasePoolPop(IntPtr pool);

    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, IntPtr b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, IntPtr b, IntPtr c, IntPtr d);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a, IntPtr b, IntPtr c, IntPtr d);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, long a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, long b);
    /// <summary>-(void)xxx:(NSInteger)a（如 setState:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SendVoidLong(IntPtr self, IntPtr sel, long a);
    /// <summary>-(void)xxx:(NSUInteger)a（如 setKeyEquivalentModifierMask:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SendVoidULong(IntPtr self, IntPtr sel, ulong a);
    /// <summary>-(void)xxx:(NSRect)r yyy:(id)o（如 setDraggingFrame:contents:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SendVoidRectObj(IntPtr self, IntPtr sel, NSRect a, IntPtr b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SendBool(IntPtr self, IntPtr sel, byte a);
    /// <summary>-(id)xxx:(id)a yyy:(BOOL)b（如 NSURL fileURLWithPath:isDirectory:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, byte b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void Send(IntPtr self, IntPtr sel, IntPtr a, IntPtr b, byte c);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SendRectBool(IntPtr self, IntPtr sel, NSRect a, byte b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SendDoubleArg(IntPtr self, IntPtr sel, double a);
    /// <summary>-(id)xxx:(double)a（如 numberWithDouble:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr SendDouble(IntPtr self, IntPtr sel, double a);
    /// <summary>-(id)xxx:(CGFloat)r yyy:(CGFloat)g zzz:(CGFloat)b www:(CGFloat)a（如 NSColor colorWithSRGBRed:green:blue:alpha:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr SendRGBA(IntPtr self, IntPtr sel, double r, double g, double b, double a);
    /// <summary>-(void)xxx:(id)a（如 setAccessibilityValue:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a);
    /// <summary>-(void)xxx:(id)a yyy:(id)b（如 setObject:forKey:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a, IntPtr b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void Send(IntPtr self, IntPtr sel, NSSize a);
    /// <summary>-(id)xxx:(NSSize)s（如 initWithSize:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr SendSize(IntPtr self, IntPtr sel, NSSize a);
    /// <summary>-(void)xxx:(NSPoint)p（如 setFrameOrigin:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void Send(IntPtr self, IntPtr sel, NSPoint a);
    /// <summary>-(id)xxx:(id)a yyy:(NSSize)b（如 initWithCGImage:size:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, NSSize b);
    /// <summary>-(id)xxx:(id)a yyy:(NSPoint)b（如 initWithImage:hotSpot:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, NSPoint b);
    /// <summary>-(id)xxx:(NSInteger)a yyy:(id)b（如 representationUsingType:properties:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, long a, IntPtr b);
    /// <summary>-(void)xxx:(id)a yyy:(id)b zzz:(id)c www:(id)d vvv:(id)e uuu:(id)f（如 beginForDirectory:file:types:modelessDelegate:didEndSelector:contextInfo:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")]
    public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a, IntPtr b, IntPtr c, IntPtr d, IntPtr e, IntPtr f);
    /// <summary>-(void)xxx:(id)a yyy:(id)b zzz:(id)c www:(id)d vvv:(id)e uuu:(id)f ttt:(id)g（如 beginSheetForDirectory:file:types:modalForWindow:modalDelegate:didEndSelector:contextInfo:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")]
    public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a, IntPtr b, IntPtr c, IntPtr d, IntPtr e, IntPtr f, IntPtr g);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, NSRect rect);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, NSRect rect, ulong style, ulong backing, byte defer);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, NSRect rect, ulong options, IntPtr owner, IntPtr userInfo);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, char* chars, ulong length);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void Send(IntPtr self, IntPtr sel, char* buffer, NSRange range);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr sel, IntPtr a, NSRange b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern byte SendByte(IntPtr self, IntPtr sel, IntPtr a, IntPtr b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a, NSRange b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern void SendVoid(IntPtr self, IntPtr sel, IntPtr a, NSRange b, NSRange c);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern NSRange SendRange(IntPtr self, IntPtr sel);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern NSPoint SendPoint(IntPtr self, IntPtr sel);
    /// <summary>-(NSPoint)xxx:(id)a（如 NSTouch locationInView:）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern NSPoint SendPoint(IntPtr self, IntPtr sel, IntPtr a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern NSPoint SendPoint(IntPtr self, IntPtr sel, NSPoint p, IntPtr view);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern double SendDouble(IntPtr self, IntPtr sel);
    /// <summary>-(float)xxx（如 NSEvent pressure）。float 与 double 的返回 ABI 不同，不能混用 SendDouble。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern float SendFloat(IntPtr self, IntPtr sel);
    /// <summary>-(short)xxx（如 NSEvent subtype；NSEventSubtype 是 short 枚举）。</summary>
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern short SendShort(IntPtr self, IntPtr sel);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern ulong SendULong(IntPtr self, IntPtr sel);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern byte SendByte(IntPtr self, IntPtr sel);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern byte SendByte(IntPtr self, IntPtr sel, IntPtr a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")]
    public static extern IntPtr SendEvent(IntPtr self, IntPtr sel, ulong type, NSPoint location, ulong flags, double timestamp,
        long windowNumber, IntPtr context, short subtype, long data1, long data2);

    // 返回大于 16 字节结构体的消息：arm64 走 objc_msgSend，x86_64 走 objc_msgSend_stret
    [DllImport(Lib, EntryPoint = "objc_msgSend")] static extern NSRect SendRectArm64(IntPtr self, IntPtr sel);
    [DllImport(Lib, EntryPoint = "objc_msgSend_stret")] static extern void SendRectX64(out NSRect result, IntPtr self, IntPtr sel);

    public static NSRect SendRect(IntPtr self, IntPtr sel)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) return SendRectArm64(self, sel);
        SendRectX64(out var r, self, sel);
        return r;
    }

    [DllImport(Lib, EntryPoint = "objc_msgSend")] static extern NSRect SendRectArm64(IntPtr self, IntPtr sel, NSRect a, IntPtr b);
    [DllImport(Lib, EntryPoint = "objc_msgSend_stret")] static extern void SendRectX64(out NSRect result, IntPtr self, IntPtr sel, NSRect a, IntPtr b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] static extern NSRect SendRectArm64(IntPtr self, IntPtr sel, NSRect a);
    [DllImport(Lib, EntryPoint = "objc_msgSend_stret")] static extern void SendRectX64(out NSRect result, IntPtr self, IntPtr sel, NSRect a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] static extern NSRect SendRectArm64(IntPtr self, IntPtr sel, NSRange a, IntPtr b);
    [DllImport(Lib, EntryPoint = "objc_msgSend_stret")] static extern void SendRectX64(out NSRect result, IntPtr self, IntPtr sel, NSRange a, IntPtr b);

    /// <summary>-(NSRect)xxx:(NSRect)r yyy:(id)o（如 convertRect:toView:）。</summary>
    public static NSRect SendRect(IntPtr self, IntPtr sel, NSRect a, IntPtr b)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) return SendRectArm64(self, sel, a, b);
        SendRectX64(out var r, self, sel, a, b);
        return r;
    }

    /// <summary>-(NSRect)xxx:(NSRect)r（如 convertRectToScreen:）。</summary>
    public static NSRect SendRect(IntPtr self, IntPtr sel, NSRect a)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) return SendRectArm64(self, sel, a);
        SendRectX64(out var r, self, sel, a);
        return r;
    }

    /// <summary>-(NSRect)xxx:(NSRange)r yyy:(NSRangePointer)p（如 firstRectForCharacterRange:actualRange:，测试探针用）。</summary>
    public static NSRect SendRect(IntPtr self, IntPtr sel, NSRange a, IntPtr b)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) return SendRectArm64(self, sel, a, b);
        SendRectX64(out var r, self, sel, a, b);
        return r;
    }

    const int MaxReferenceCacheEntries = 2048;
    static readonly Dictionary<string, IntPtr> Selectors = new(StringComparer.Ordinal);
    static readonly Dictionary<string, IntPtr> Classes = new(StringComparer.Ordinal);

    // 双层无锁只读快照：
    // 1. 按引用查找（ReferenceComparer）：不哈希字符、不加锁。注意 NativeAOT 下冻结字符串字面量的
    //    string.IsInterned 返回 null，但字面量引用本身进程内恒定，因此不能用 IsInterned 过滤，改用容量上限防动态字符串膨胀。
    // 2. 按内容查找（Ordinal）：即使传入动态构造的新字符串且引用表已满，已注册过的选择器也无需加锁。
    static Dictionary<string, IntPtr> s_selectorsByReference = new(ReferenceComparer.Instance);
    static Dictionary<string, IntPtr> s_selectorsByValue = new(StringComparer.Ordinal);
    static Dictionary<string, IntPtr> s_classesByReference = new(ReferenceComparer.Instance);
    static Dictionary<string, IntPtr> s_classesByValue = new(StringComparer.Ordinal);

    public static IntPtr Sel(string name)
    {
        if (Volatile.Read(ref s_selectorsByReference).TryGetValue(name, out var cached)) return cached;
        if (Volatile.Read(ref s_selectorsByValue).TryGetValue(name, out cached))
        {
            TryPublishReference(ref s_selectorsByReference, Selectors, name, cached);
            return cached;
        }
        lock (Selectors)
        {
            if (!Selectors.TryGetValue(name, out var s))
            {
                fixed (byte* p = Utf8(name)) s = sel_registerName(p);
                Selectors[name] = s;
                var nextVal = new Dictionary<string, IntPtr>(s_selectorsByValue, StringComparer.Ordinal) { [name] = s };
                Volatile.Write(ref s_selectorsByValue, nextVal);
            }
            if (s_selectorsByReference.Count < MaxReferenceCacheEntries && !s_selectorsByReference.ContainsKey(name))
            {
                var nextRef = new Dictionary<string, IntPtr>(s_selectorsByReference, ReferenceComparer.Instance) { [name] = s };
                Volatile.Write(ref s_selectorsByReference, nextRef);
            }
            return s;
        }
    }

    static void TryPublishReference(ref Dictionary<string, IntPtr> snapshot, object sync, string key, IntPtr value)
    {
        if (Volatile.Read(ref snapshot).Count >= MaxReferenceCacheEntries) return;
        lock (sync)
        {
            if (snapshot.Count < MaxReferenceCacheEntries && !snapshot.ContainsKey(key))
            {
                var next = new Dictionary<string, IntPtr>(snapshot, ReferenceComparer.Instance) { [key] = value };
                Volatile.Write(ref snapshot, next);
            }
        }
    }

    sealed class ReferenceComparer : IEqualityComparer<string>
    {
        public static readonly ReferenceComparer Instance = new();
        public bool Equals(string? x, string? y) => ReferenceEquals(x, y);
        public int GetHashCode(string obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    public static IntPtr Class(string name)
    {
        var c = TryClass(name);
        if (c == IntPtr.Zero) throw new InvalidOperationException($"Objective-C class '{name}' not found.");
        return c;
    }

    /// <summary>查找类；不存在（所在框架未加载或系统版本太旧）时返回 <see cref="IntPtr.Zero"/>，不抛异常。</summary>
    public static IntPtr TryClass(string name)
    {
        if (Volatile.Read(ref s_classesByReference).TryGetValue(name, out var cached)) return cached;
        if (Volatile.Read(ref s_classesByValue).TryGetValue(name, out cached))
        {
            TryPublishReference(ref s_classesByReference, Classes, name, cached);
            return cached;
        }
        lock (Classes)
        {
            if (Classes.TryGetValue(name, out var c))
            {
                if (s_classesByReference.Count < MaxReferenceCacheEntries && !s_classesByReference.ContainsKey(name))
                {
                    var nextRef = new Dictionary<string, IntPtr>(s_classesByReference, ReferenceComparer.Instance) { [name] = c };
                    Volatile.Write(ref s_classesByReference, nextRef);
                }
                return c;
            }
            fixed (byte* p = Utf8(name)) c = objc_getClass(p);
            if (c != IntPtr.Zero)
            {
                Classes[name] = c;
                var nextVal = new Dictionary<string, IntPtr>(s_classesByValue, StringComparer.Ordinal) { [name] = c };
                Volatile.Write(ref s_classesByValue, nextVal);
                if (s_classesByReference.Count < MaxReferenceCacheEntries)
                {
                    var nextRef = new Dictionary<string, IntPtr>(s_classesByReference, ReferenceComparer.Instance) { [name] = c };
                    Volatile.Write(ref s_classesByReference, nextRef);
                }
            }
            return c;
        }
    }

    public static IntPtr Retain(IntPtr obj) => obj == IntPtr.Zero ? obj : Send(obj, Sel("retain"));

    /// <summary>在运行时注册一个新的 Objective-C 类。</summary>
    public static IntPtr DefineClass(string name, string superclass, IEnumerable<(string Selector, IntPtr Imp, string Types)> methods)
        => DefineClass(name, superclass, methods, null);

    /// <summary>注册新类并声明遵循的协议（协议不存在时忽略）。</summary>
    public static IntPtr DefineClass(string name, string superclass, IEnumerable<(string Selector, IntPtr Imp, string Types)> methods,
        IEnumerable<string>? protocols)
    {
        IntPtr cls;
        fixed (byte* n = Utf8(name)) cls = objc_allocateClassPair(Class(superclass), n, UIntPtr.Zero);
        if (cls == IntPtr.Zero)
        {
            // 同名类已存在（例如同一进程内重复初始化）
            return Class(name);
        }
        foreach (var (selector, imp, types) in methods)
            fixed (byte* t = Utf8(types)) class_addMethod(cls, Sel(selector), imp, t);
        if (protocols is not null)
        {
            foreach (var protocol in protocols)
            {
                IntPtr p;
                fixed (byte* pn = Utf8(protocol)) p = objc_getProtocol(pn);
                if (p != IntPtr.Zero) class_addProtocol(cls, p);
            }
        }
        objc_registerClassPair(cls);
        lock (Classes) Classes[name] = cls;
        return cls;
    }

    public static IntPtr NewString(string s)
    {
        fixed (char* p = s)
            return Send(Send(Class("NSString"), Sel("alloc")), Sel("initWithCharacters:length:"), p, (ulong)s.Length);
    }

    public static string? GetString(IntPtr nsString) => GetString(nsString, int.MaxValue);

    /// <summary>读取 NSString，最多 <paramref name="maxLength"/> 个 UTF-16 码元（不切开代理对）。</summary>
    public static string? GetString(IntPtr nsString, int maxLength)
    {
        if (nsString == IntPtr.Zero) return null;
        ulong full = SendULong(nsString, Sel("length"));
        int len = (int)Math.Min(full, (ulong)Math.Max(0, maxLength));
        if (len == 0) return string.Empty;
        var buffer = new char[len];
        fixed (char* p = buffer) Send(nsString, Sel("getCharacters:range:"), p, new NSRange { Location = 0, Length = (ulong)len });
        if ((ulong)len < full && char.IsHighSurrogate(buffer[len - 1])) len--;
        return new string(buffer, 0, len);
    }

    public static void Release(IntPtr obj)
    {
        if (obj != IntPtr.Zero) Send(obj, Sel("release"));
    }

    /// <summary>把 +1 引用交给当前自动释放池（用于回调返回 id 时遵循 Cocoa 的内存管理约定）。</summary>
    public static IntPtr Autorelease(IntPtr obj) => obj == IntPtr.Zero ? obj : Send(obj, Sel("autorelease"));

    /// <summary>创建自动释放的 NSString。</summary>
    public static IntPtr NewAutoreleasedString(string s) => Autorelease(NewString(s));

    /// <summary>[NSNumber numberWithDouble:]（自动释放）。</summary>
    public static IntPtr NewNumber(double value) => SendDouble(Class("NSNumber"), Sel("numberWithDouble:"), value);

    /// <summary>[NSNumber numberWithInteger:]（自动释放）。</summary>
    public static IntPtr NewInteger(long value) => Send(Class("NSNumber"), Sel("numberWithInteger:"), value);

    /// <summary>[NSValue valueWithRect:]（自动释放）；兼容旧式 AXFrame 属性值。</summary>
    public static IntPtr NewRectValue(NSRect rect) => Send(Class("NSValue"), Sel("valueWithRect:"), rect);

    /// <summary>创建可变的 autoreleased NSArray。</summary>
    public static IntPtr NewMutableArray() => Send(Class("NSMutableArray"), Sel("array"));

    /// <summary>[array addObject:item]。</summary>
    public static void ArrayAdd(IntPtr array, IntPtr item)
    {
        if (array != IntPtr.Zero && item != IntPtr.Zero) Send(array, Sel("addObject:"), item);
    }

    /// <summary>创建可变的 autoreleased NSDictionary。</summary>
    public static IntPtr NewMutableDictionary() => Send(Class("NSMutableDictionary"), Sel("dictionary"));

    /// <summary>[dict setObject:value forKey:key]。</summary>
    public static void DictionarySet(IntPtr dict, IntPtr value, IntPtr key)
    {
        if (dict != IntPtr.Zero && value != IntPtr.Zero && key != IntPtr.Zero)
            SendVoid(dict, Sel("setObject:forKey:"), value, key);
    }

    /// <summary>在已注册的类上添加方法（无障碍桥在运行时给 AwAUIView 补充 NSAccessibility 方法）。</summary>
    public static bool AddMethod(IntPtr cls, string selector, IntPtr imp, string types)
    {
        if (cls == IntPtr.Zero || imp == IntPtr.Zero) return false;
        fixed (byte* s = Utf8(selector))
        fixed (byte* t = Utf8(types))
            return class_addMethod(cls, sel_registerName(s), imp, t) != 0;
    }

    // ---------------------------------------------------------------- NSAccessibility

    /// <summary>AppKit 框架路径（NSAccessibility 的 C 函数与通知常量都在这里）。</summary>
    public const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";

    [DllImport(AppKit, EntryPoint = "NSAccessibilityPostNotification")]
    static extern void PostAccessibilityNotificationNative(IntPtr element, IntPtr notification);

    [DllImport(AppKit, EntryPoint = "NSAccessibilityPostNotificationWithUserInfo")]
    static extern void PostAccessibilityNotificationWithUserInfoNative(IntPtr element, IntPtr notification, IntPtr userInfo);

    /// <summary>投递 NSAccessibility 通知；入口不可用时返回 false（不抛异常）。</summary>
    public static bool PostAccessibilityNotification(IntPtr element, IntPtr notification)
    {
        if (element == IntPtr.Zero || notification == IntPtr.Zero) return false;
        try
        {
            PostAccessibilityNotificationNative(element, notification);
            return true;
        }
        catch (EntryPointNotFoundException) { return false; }
        catch (DllNotFoundException) { return false; }
    }

    /// <summary>投递带 userInfo 的 NSAccessibility 通知（播报）；入口不可用时返回 false。</summary>
    public static bool PostAccessibilityNotificationWithUserInfo(IntPtr element, IntPtr notification, IntPtr userInfo)
    {
        if (element == IntPtr.Zero || notification == IntPtr.Zero) return false;
        try
        {
            PostAccessibilityNotificationWithUserInfoNative(element, notification, userInfo);
            return true;
        }
        catch (EntryPointNotFoundException) { return false; }
        catch (DllNotFoundException) { return false; }
    }

    static byte[] Utf8(string s)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(s) + 1];
        Encoding.UTF8.GetBytes(s, 0, s.Length, bytes, 0);
        return bytes;
    }
}

/// <summary>CoreGraphics 与 libSystem 的少量函数。</summary>
internal static unsafe class CG
{
    const string Lib = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string LibSystem = "/usr/lib/libSystem.dylib";

    [DllImport(Lib)] public static extern IntPtr CGColorSpaceCreateWithName(IntPtr name);
    [DllImport(Lib)] public static extern IntPtr CGColorSpaceCreateDeviceRGB();
    [DllImport(Lib)] public static extern void CGColorSpaceRelease(IntPtr cs);
    [DllImport(Lib)] public static extern IntPtr CGDataProviderCreateWithData(IntPtr info, IntPtr data, UIntPtr size, IntPtr release);
    [DllImport(Lib)] public static extern void CGDataProviderRelease(IntPtr provider);
    [DllImport(Lib)]
    public static extern IntPtr CGImageCreate(UIntPtr width, UIntPtr height, UIntPtr bitsPerComponent, UIntPtr bitsPerPixel,
        UIntPtr bytesPerRow, IntPtr space, uint bitmapInfo, IntPtr provider, IntPtr decode, byte shouldInterpolate, int intent);
    [DllImport(Lib)] public static extern IntPtr CGImageCreateWithImageInRect(IntPtr image, NSRect rect);
    [DllImport(Lib)] public static extern void CGImageRelease(IntPtr image);
    [DllImport(Lib)] public static extern void CGContextDrawImage(IntPtr ctx, NSRect rect, IntPtr image);
    [DllImport(Lib)] public static extern void CGContextSetInterpolationQuality(IntPtr ctx, int quality);
    [DllImport(Lib)] public static extern void CGContextSetBlendMode(IntPtr ctx, int mode);
    [DllImport(Lib)] public static extern IntPtr CGWindowListCreateImage(NSRect screenBounds, uint listOption, uint windowId, uint imageOption);
    [DllImport(Lib)] public static extern UIntPtr CGImageGetWidth(IntPtr image);
    [DllImport(Lib)] public static extern UIntPtr CGImageGetHeight(IntPtr image);
    [DllImport(Lib)]
    public static extern IntPtr CGBitmapContextCreate(IntPtr data, UIntPtr width, UIntPtr height, UIntPtr bitsPerComponent, UIntPtr bytesPerRow,
        IntPtr space, uint bitmapInfo);
    [DllImport(Lib)] public static extern void CGContextRelease(IntPtr ctx);

    [DllImport(LibSystem)] static extern IntPtr dlopen(byte* path, int mode);
    [DllImport(LibSystem)] static extern IntPtr dlsym(IntPtr handle, byte* symbol);

    public const uint AlphaPremultipliedLast = 1;
    public const int BlendModeCopy = 17;

    /// <summary>加载系统框架（例如 AppKit）。只有已加载框架中的 Objective-C 类才能被 objc_getClass 找到。</summary>
    public static void LoadFramework(string path)
    {
        var p = Encoding.UTF8.GetBytes(path + "\0");
        fixed (byte* b = p)
            if (dlopen(b, 1 | 8 /* RTLD_LAZY | RTLD_GLOBAL */) == IntPtr.Zero)
                throw new DllNotFoundException($"Could not load {path}.");
    }

    /// <summary>读取框架导出的常量（例如 kCGColorSpaceSRGB 是一个 CFStringRef 全局变量）。</summary>
    public static IntPtr GetConstant(string framework, string symbol)
    {
        var fw = Encoding.UTF8.GetBytes(framework + "\0");
        var sym = Encoding.UTF8.GetBytes(symbol + "\0");
        fixed (byte* f = fw)
        fixed (byte* s = sym)
        {
            var handle = dlopen(f, 1);
            if (handle == IntPtr.Zero) return IntPtr.Zero;
            var addr = dlsym(handle, s);
            return addr == IntPtr.Zero ? IntPtr.Zero : *(IntPtr*)addr;
        }
    }
}
