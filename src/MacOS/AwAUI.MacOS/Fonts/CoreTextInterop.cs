using System;
using System.Runtime.InteropServices;

namespace AwAUI.MacOS.Fonts;

[StructLayout(LayoutKind.Sequential)]
internal struct CFRange
{
    public nint Location, Length;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CTPoint
{
    public double X, Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CTRect
{
    public double X, Y, Width, Height;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct CGPathElement
{
    public int Type;
    public CTPoint* Points;
}

/// <summary>
/// 字体查询与字形用到的 CoreFoundation / CoreText / CoreGraphics 入口。所有签名均为 blittable。
/// 名称含 Create / Copy 的函数返回 +1 引用，调用方负责 <see cref="Release"/>。
/// </summary>
internal static unsafe class CoreTextInterop
{
    const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const string CT = "/System/Library/Frameworks/CoreText.framework/CoreText";
    const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string LibObjC = "/usr/lib/libobjc.A.dylib";

    public const uint UIFontSystem = 2;          // kCTFontUIFontSystem
    public const uint ItalicTrait = 1 << 0;      // kCTFontTraitItalic
    public const uint ColorGlyphsTrait = 1 << 13;
    public const uint HorizontalOrientation = 1;
    const int NumberSInt32 = 3, NumberFloat64 = 6;

    [DllImport(CF)] static extern void CFRelease(IntPtr cf);
    [DllImport(CF)] static extern IntPtr CFRetain(IntPtr cf);
    [DllImport(CF)] static extern IntPtr CFStringCreateWithCharacters(IntPtr allocator, char* chars, nint length);
    [DllImport(CF)] static extern nint CFStringGetLength(IntPtr text);
    [DllImport(CF)] static extern void CFStringGetCharacters(IntPtr text, CFRange range, char* buffer);
    [DllImport(CF)] static extern byte CFURLGetFileSystemRepresentation(IntPtr url, byte resolveAgainstBase, byte* buffer, nint length);
    [DllImport(CF)] static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte* buffer, nint length, byte isDirectory);
    [DllImport(CF)] public static extern nint CFArrayGetCount(IntPtr array);
    [DllImport(CF)] public static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
    [DllImport(CF)] static extern IntPtr CFDictionaryCreate(IntPtr allocator, IntPtr* keys, IntPtr* values, nint count, IntPtr keyCallBacks, IntPtr valueCallBacks);
    [DllImport(CF)] public static extern IntPtr CFDictionaryGetValue(IntPtr dictionary, IntPtr key);
    [DllImport(CF)] static extern IntPtr CFNumberCreate(IntPtr allocator, nint type, void* value);
    [DllImport(CF)] static extern byte CFNumberGetValue(IntPtr number, nint type, void* value);

    [DllImport(CT)] public static extern IntPtr CTFontCreateUIFontForLanguage(uint uiType, double size, IntPtr language);
    [DllImport(CT)] public static extern IntPtr CTFontCreateWithFontDescriptor(IntPtr descriptor, double size, IntPtr matrix);
    [DllImport(CT)] public static extern IntPtr CTFontCreateCopyWithSymbolicTraits(IntPtr font, double size, IntPtr matrix, uint value, uint mask);
    [DllImport(CT)] public static extern IntPtr CTFontCreateForStringWithLanguage(IntPtr font, IntPtr text, CFRange range, IntPtr language);
    [DllImport(CT)] public static extern IntPtr CTFontCopyFontDescriptor(IntPtr font);
    [DllImport(CT)] public static extern IntPtr CTFontCopyAttribute(IntPtr font, IntPtr attribute);
    [DllImport(CT)] public static extern IntPtr CTFontCopyPostScriptName(IntPtr font);
    [DllImport(CT)] public static extern IntPtr CTFontCopyVariationAxes(IntPtr font);
    [DllImport(CT)] public static extern IntPtr CTFontCopyVariation(IntPtr font);
    [DllImport(CT)] public static extern nint CTFontGetGlyphCount(IntPtr font);
    [DllImport(CT)] public static extern uint CTFontGetUnitsPerEm(IntPtr font);
    [DllImport(CT)] public static extern uint CTFontGetSymbolicTraits(IntPtr font);
    [DllImport(CT)] public static extern IntPtr CTFontCreatePathForGlyph(IntPtr font, ushort glyph, IntPtr matrix);
    [DllImport(CT)] public static extern double CTFontGetAdvancesForGlyphs(IntPtr font, uint orientation, ushort* glyphs, IntPtr advances, nint count);
    [DllImport(CT)] public static extern CTRect CTFontGetBoundingRectsForGlyphs(IntPtr font, uint orientation, ushort* glyphs, CTRect* rects, nint count);
    [DllImport(CT)] public static extern void CTFontDrawGlyphs(IntPtr font, ushort* glyphs, CTPoint* positions, nint count, IntPtr context);
    [DllImport(CT)] public static extern IntPtr CTFontDescriptorCreateWithAttributes(IntPtr attributes);
    [DllImport(CT)] public static extern IntPtr CTFontDescriptorCreateCopyWithAttributes(IntPtr descriptor, IntPtr attributes);
    [DllImport(CT)] public static extern IntPtr CTFontDescriptorCreateMatchingFontDescriptors(IntPtr descriptor, IntPtr mandatoryAttributes);
    [DllImport(CT)] public static extern IntPtr CTFontDescriptorCopyAttribute(IntPtr descriptor, IntPtr attribute);
    [DllImport(CT)] public static extern IntPtr CTFontManagerCreateFontDescriptorsFromURL(IntPtr fileUrl);

    [DllImport(CG)] public static extern void CGPathApply(IntPtr path, void* info, delegate* unmanaged<void*, CGPathElement*, void> function);
    [DllImport(CG)] public static extern IntPtr CGColorSpaceCreateWithName(IntPtr name);
    [DllImport(CG)] public static extern IntPtr CGBitmapContextCreate(IntPtr data, nint width, nint height, nint bitsPerComponent, nint bytesPerRow, IntPtr colorSpace, uint bitmapInfo);

    [DllImport(LibObjC)] public static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(LibObjC)] public static extern void objc_autoreleasePoolPop(IntPtr pool);

    /// <summary>CoreText / CoreGraphics 导出的常量。只在第一次使用时装载框架。</summary>
    public static class Keys
    {
        public static readonly IntPtr Url = Constant(CT, "kCTFontURLAttribute");
        public static readonly IntPtr Name = Constant(CT, "kCTFontNameAttribute");
        public static readonly IntPtr FamilyName = Constant(CT, "kCTFontFamilyNameAttribute");
        public static readonly IntPtr Traits = Constant(CT, "kCTFontTraitsAttribute");
        public static readonly IntPtr WeightTrait = Constant(CT, "kCTFontWeightTrait");
        public static readonly IntPtr SymbolicTrait = Constant(CT, "kCTFontSymbolicTrait");
        public static readonly IntPtr Variation = Constant(CT, "kCTFontVariationAttribute");
        public static readonly IntPtr AxisIdentifier = Constant(CT, "kCTFontVariationAxisIdentifierKey");
        public static readonly IntPtr Srgb = Constant(CG, "kCGColorSpaceSRGB");
        public static readonly IntPtr DictionaryKeyCallBacks = Export(CF, "kCFTypeDictionaryKeyCallBacks");
        public static readonly IntPtr DictionaryValueCallBacks = Export(CF, "kCFTypeDictionaryValueCallBacks");

        static IntPtr Export(string library, string name) => NativeLibrary.GetExport(NativeLibrary.Load(library), name);
        static IntPtr Constant(string library, string name) => *(IntPtr*)Export(library, name);
    }

    public static void Release(IntPtr cf)
    {
        if (cf != IntPtr.Zero) CFRelease(cf);
    }

    public static IntPtr Retain(IntPtr cf) => CFRetain(cf);

    public static IntPtr CreateString(string text)
    {
        fixed (char* p = text) return CFStringCreateWithCharacters(IntPtr.Zero, p, text.Length);
    }

    /// <summary>读取并释放一个 +1 引用的 CFString；为空指针时返回 null。</summary>
    public static string? TakeString(IntPtr text)
    {
        if (text == IntPtr.Zero) return null;
        try
        {
            int length = (int)CFStringGetLength(text);
            var chars = new char[length];
            fixed (char* p = chars) CFStringGetCharacters(text, new CFRange { Location = 0, Length = length }, p);
            return new string(chars);
        }
        finally
        {
            CFRelease(text);
        }
    }

    /// <summary>读取并释放一个 +1 引用的文件 CFURL。</summary>
    public static string? TakeFilePath(IntPtr url)
    {
        if (url == IntPtr.Zero) return null;
        try
        {
            const int Max = 4096;
            byte* buffer = stackalloc byte[Max];
            return CFURLGetFileSystemRepresentation(url, 1, buffer, Max) != 0 ? Marshal.PtrToStringUTF8((IntPtr)buffer) : null;
        }
        finally
        {
            CFRelease(url);
        }
    }

    public static IntPtr CreateFileUrl(string path)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(path);
        fixed (byte* p = bytes) return CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, p, bytes.Length, 0);
    }

    public static IntPtr CreateNumber(int value) => CFNumberCreate(IntPtr.Zero, NumberSInt32, &value);

    public static double NumberValue(IntPtr number)
    {
        double value = 0;
        if (number != IntPtr.Zero) CFNumberGetValue(number, NumberFloat64, &value);
        return value;
    }

    /// <summary>键与值由字典持有，调用方仍要释放自己创建的那一份引用。</summary>
    public static IntPtr CreateDictionary(ReadOnlySpan<IntPtr> keys, ReadOnlySpan<IntPtr> values)
    {
        fixed (IntPtr* k = keys)
        fixed (IntPtr* v = values)
            return CFDictionaryCreate(IntPtr.Zero, k, v, keys.Length, Keys.DictionaryKeyCallBacks, Keys.DictionaryValueCallBacks);
    }
}
