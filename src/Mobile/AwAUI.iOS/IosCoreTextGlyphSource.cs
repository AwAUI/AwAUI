using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using CoreGraphics;
using CoreText;
using Foundation;

namespace AwAUI.iOS;

/// <summary>
/// 用 CoreText 绘制引擎不能解析的系统字型：苹方（iOS 18 起只有 'hvgl' 轮廓）与 Apple Color Emoji（'emjc' 位图）。
/// 字形 ID 来自同一个字体文件，创建时用字形数量确认 CoreText 打开的是同一个字型。
/// </summary>
internal sealed unsafe class IosCoreTextGlyphSource : PlatformGlyphSource
{
    const string CoreTextLibrary = "/System/Library/Frameworks/CoreText.framework/CoreText";
    const string CoreGraphicsLibrary = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string CoreFoundationLibrary = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const uint WeightAxisTag = 0x77676874; // 'wght'
    const uint HorizontalOrientation = 1;  // kCTFontOrientationHorizontal
    const int MaxCachedImages = 256;

    [StructLayout(LayoutKind.Sequential)]
    struct RawPoint { public double X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct RawPathElement
    {
        public int Type;
        public RawPoint* Points;
    }

    sealed class OutlineContext
    {
        public readonly GCHandle Handle;
        public PathBuilder? Sink;
        public Matrix3x2 Transform;

        public OutlineContext() => Handle = GCHandle.Alloc(this);
        ~OutlineContext()
        {
            if (Handle.IsAllocated) Handle.Free();
        }
    }

    [ThreadStatic]
    static OutlineContext? t_outlineContext;

    // 彩色位图按固定的几档字号绘制，其余字号由渲染器缩放；最大一档与系统 emoji 的位图尺寸相同
    static readonly int[] s_imageSizes = { 20, 32, 48, 64, 96, 160 };

    readonly CTFontDescriptor _descriptor;
    readonly CTFont _font;   // 字号等于 unitsPerEm，因此 CoreText 返回的坐标就是设计单位
    readonly bool _hasColorGlyphs;
    readonly int _glyphCount;
    ushort[]? _advances;     // 前进量 + 1；0 表示尚未查询。并发时重复查询无害

    readonly object _imageLock = new();
    readonly Dictionary<(ushort Glyph, int Size), GlyphImage?> _images = new();
    readonly Queue<(ushort Glyph, int Size)> _imageOrder = new();
    readonly CTFont?[] _imageFonts = new CTFont?[s_imageSizes.Length];

    [DllImport(CoreTextLibrary)]
    static extern double CTFontGetAdvancesForGlyphs(IntPtr font, uint orientation, ushort* glyphs, CGSize* advances, nint count);

    [DllImport(CoreTextLibrary)]
    static extern CGRect CTFontGetBoundingRectsForGlyphs(IntPtr font, uint orientation, ushort* glyphs, CGRect* rects, nint count);

    [DllImport(CoreTextLibrary)]
    static extern IntPtr CTFontCreatePathForGlyph(IntPtr font, ushort glyph, IntPtr matrix);

    [DllImport(CoreGraphicsLibrary)]
    static extern void CGPathApply(IntPtr path, void* info, delegate* unmanaged<void*, RawPathElement*, void> function);

    [DllImport(CoreFoundationLibrary)]
    static extern void CFRelease(IntPtr cf);

    IosCoreTextGlyphSource(CTFontDescriptor descriptor, CTFont font, int glyphCount, int weight)
    {
        _descriptor = descriptor;
        _font = font;
        _glyphCount = glyphCount;
        _hasColorGlyphs = (font.SymbolicTraits & CTFontSymbolicTraits.ColorGlyphs) != 0;
        Weight = weight;
    }

    /// <summary>按文件与 PostScript 名称打开字型；CoreText 不认识该字型，或打开的不是同一个字型时返回 null。</summary>
    public static IosCoreTextGlyphSource? TryCreate(string path, string postScriptName, int glyphCount, int weight)
    {
        using var pool = new NSAutoreleasePool();
        if (FindDescriptor(path, postScriptName) is not { } found) return null;

        using var tag = NSNumber.FromUInt32(WeightAxisTag);
        using var value = NSNumber.FromInt32(weight);
        using var variation = NSDictionary.FromObjectAndKey(value, tag);
        using var attributes = NSDictionary.FromObjectAndKey(variation, CTFontDescriptorAttributeKey.Variation);
        var descriptor = found.WithAttributes(attributes) ?? found;

        var font = new CTFont(descriptor, 1000);
        if (font.UnitsPerEmMetric != 1000)
        {
            var scaled = new CTFont(descriptor, font.UnitsPerEmMetric);
            font.Dispose();
            font = scaled;
        }
        if (font.GlyphCount != glyphCount)
        {
            font.Dispose();
            return null;
        }
        // CoreText 把取值限制在字体支持的范围内（苹方最高 600），并省略等于默认值的轴
        if (font.GetVariation()?.Dictionary?.ObjectForKey(tag) is NSNumber applied)
            weight = Math.Clamp((int)Math.Round(applied.DoubleValue), 1, 1000);
        return new IosCoreTextGlyphSource(descriptor, font, glyphCount, weight);
    }

    static CTFontDescriptor? FindDescriptor(string path, string postScriptName)
    {
        // 以 '.' 开头的系统私有名称不能按名称创建（会得到替代字体），只能从文件中枚举
        if (postScriptName[0] != '.')
        {
            var named = new CTFontDescriptor(postScriptName, 0);
            if (named.GetAttribute(CTFontDescriptorAttributeKey.Url) is NSUrl url && string.Equals(url.Path, path, StringComparison.Ordinal))
                return named;
            named.Dispose();
        }
        using var fileUrl = NSUrl.FromFilename(path);
        CTFontDescriptor? result = null;
        foreach (var candidate in CTFontManager.GetFonts(fileUrl))
        {
            if (result is null && candidate.GetAttribute(CTFontDescriptorAttributeKey.Name) is NSString name
                && string.Equals(name.ToString(), postScriptName, StringComparison.Ordinal))
                result = candidate;
            else
                candidate.Dispose();
        }
        return result;
    }

    public override int Weight { get; }

    public override bool GetOutline(ushort glyph, PathBuilder sink, in Matrix3x2 transform)
    {
        if (glyph >= _glyphCount) return false;
        // 直接经裸 C CoreText/CoreGraphics 提取字形路径并使用 [UnmanagedCallersOnly] 回调，
        // 避免每字形新建 NSAutoreleasePool、托管 CGPath 包装与闭包 Block 跳板（iOS 18+ 苹方 'hvgl' 热路径）。
        IntPtr path = CTFontCreatePathForGlyph(_font.Handle, glyph, IntPtr.Zero);
        GC.KeepAlive(_font);
        if (path == IntPtr.Zero) return true;   // 空格等没有轮廓的字形
        var ctx = t_outlineContext ??= new OutlineContext();
        ctx.Sink = sink;
        // CoreText 的 y 轴向上
        ctx.Transform = Matrix3x2.CreateScale(1, -1) * transform;
        try
        {
            CGPathApply(path, (void*)GCHandle.ToIntPtr(ctx.Handle), &ApplyElement);
        }
        finally
        {
            ctx.Sink = null;
            CFRelease(path);
        }
        return true;
    }

    [UnmanagedCallersOnly]
    static void ApplyElement(void* info, RawPathElement* element)
    {
        var ctx = (OutlineContext)GCHandle.FromIntPtr((IntPtr)info).Target!;
        var sink = ctx.Sink!;
        var p = element->Points;
        var m = ctx.Transform;
        switch (element->Type)
        {
            case 0: sink.MoveTo(Map(p[0], m)); break;
            case 1: sink.LineTo(Map(p[0], m)); break;
            case 2: sink.QuadTo(Map(p[0], m), Map(p[1], m)); break;
            case 3: sink.CubicTo(Map(p[0], m), Map(p[1], m), Map(p[2], m)); break;
            case 4: sink.Close(); break;
        }

        static Point Map(RawPoint p, in Matrix3x2 m)
        {
            var v = Vector2.Transform(new Vector2((float)p.X, (float)p.Y), m);
            return new Point(v.X, v.Y);
        }
    }

    public override bool TryGetGlyphBounds(ushort glyph, out Rect bounds)
    {
        bounds = default;
        if (glyph >= _glyphCount) return false;
        var r = GetBounds(_font, glyph);
        if (r.IsEmpty || r.IsNull()) return false;
        bounds = new Rect((float)r.X, -(float)(r.Y + r.Height), (float)r.Width, (float)r.Height);
        return true;
    }

    static CGRect GetBounds(CTFont font, ushort glyph)
    {
        var bounds = CTFontGetBoundingRectsForGlyphs(font.Handle, HorizontalOrientation, &glyph, null, 1);
        GC.KeepAlive(font);
        return bounds;
    }

    public override bool TryGetAdvance(ushort glyph, out int advance)
    {
        advance = 0;
        if (glyph >= _glyphCount) return false;
        var cache = Volatile.Read(ref _advances);
        if (cache is null) Volatile.Write(ref _advances, cache = new ushort[_glyphCount]);
        int cached = cache[glyph];
        if (cached == 0)
        {
            double width = CTFontGetAdvancesForGlyphs(_font.Handle, HorizontalOrientation, &glyph, null, 1);
            GC.KeepAlive(_font);
            cached = (int)Math.Clamp(Math.Round(width), 0, ushort.MaxValue - 1) + 1;
            cache[glyph] = (ushort)cached;
        }
        advance = cached - 1;
        return true;
    }

    public override GlyphImage? GetColorGlyph(ushort glyph, float size)
    {
        if (!_hasColorGlyphs || glyph >= _glyphCount) return null;
        int slot = 0;
        while (slot < s_imageSizes.Length - 1 && s_imageSizes[slot] < size) slot++;
        var key = (glyph, s_imageSizes[slot]);
        lock (_imageLock)
        {
            if (_images.TryGetValue(key, out var image)) return image;
            image = DrawColorGlyph(_imageFonts[slot] ??= new CTFont(_descriptor, s_imageSizes[slot]), glyph, s_imageSizes[slot]);
            // 淘汰的位图由终结器回收：本帧可能仍在使用
            if (_images.Count >= MaxCachedImages) _images.Remove(_imageOrder.Dequeue());
            _images[key] = image;
            _imageOrder.Enqueue(key);
            return image;
        }
    }

    static GlyphImage? DrawColorGlyph(CTFont font, ushort glyph, int size)
    {
        var bounds = GetBounds(font, glyph);
        if (bounds.IsEmpty || bounds.IsNull()) return null;
        int left = (int)Math.Floor(bounds.X), bottom = (int)Math.Floor(bounds.Y);
        int width = (int)Math.Ceiling(bounds.X + bounds.Width) - left, height = (int)Math.Ceiling(bounds.Y + bounds.Height) - bottom;
        if (width <= 0 || height <= 0 || width > size * 4 || height > size * 4) return null;

        using var pool = new NSAutoreleasePool();
        var bitmap = new Bitmap(new PixelSize(width, height), PixelFormat.Bgra8888);
        using (var colorSpace = CGColorSpace.CreateSrgb())
        using (var context = new CGBitmapContext(bitmap.Address, width, height, 8, bitmap.RowBytes, colorSpace,
            CGBitmapFlags.ByteOrder32Little | CGBitmapFlags.PremultipliedFirst))
        {
            font.DrawGlyphs(context, new[] { glyph }, new[] { new CGPoint(-left, -bottom) });
        }
        bitmap.Invalidate();
        return new GlyphImage(bitmap, new Point(left, -(bottom + height)), 1f, size);
    }
}
