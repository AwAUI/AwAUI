using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using static AwAUI.MacOS.Fonts.CoreTextInterop;

namespace AwAUI.MacOS.Fonts;

/// <summary>
/// 用 CoreText 绘制系统字型：引擎不能解析的（苹方的 'hvgl' 轮廓、'emjc' 位图），以及要按字重实例化的可变字体
/// （San Francisco、New York、SF Mono）——轮廓与步进取自同一个实例。
/// 字形 ID 来自同一个字体文件，创建时用字形数量确认 CoreText 打开的是同一个字型。
/// </summary>
internal sealed unsafe class MacCoreTextGlyphSource : PlatformGlyphSource
{
    const uint WeightAxis = 0x77676874;       // 'wght'
    const uint OpticalSizeAxis = 0x6F70737A;  // 'opsz'
    // 字型与字号无关，光学字号固定取正文档：系统字体的默认实例是为标题设计的，小字号下字距过紧
    const int TextOpticalSize = 17;
    const int MaxCachedImages = 256;

    // 彩色位图按固定的几档字号绘制，其余字号由渲染器缩放；最大一档与系统 emoji 的位图尺寸相同
    static readonly int[] s_imageSizes = { 20, 32, 48, 64, 96, 160 };

    readonly IntPtr _descriptor;
    readonly IntPtr _font;   // 字号等于 unitsPerEm，因此 CoreText 返回的坐标就是设计单位
    readonly bool _hasColorGlyphs;
    readonly int _glyphCount;
    int[]? _advances;        // 前进量 + 1；0 表示尚未查询。并发时重复查询无害

    readonly object _imageLock = new();
    readonly Dictionary<(ushort Glyph, int Size), GlyphImage?> _images = new();
    readonly Queue<(ushort Glyph, int Size)> _imageOrder = new();
    readonly IntPtr[] _imageFonts = new IntPtr[s_imageSizes.Length];

    MacCoreTextGlyphSource(IntPtr descriptor, IntPtr font, int glyphCount, int weight)
    {
        _descriptor = descriptor;
        _font = font;
        _glyphCount = glyphCount;
        _hasColorGlyphs = (CTFontGetSymbolicTraits(font) & ColorGlyphsTrait) != 0;
        Weight = weight;
    }

    ~MacCoreTextGlyphSource()
    {
        foreach (var font in _imageFonts) Release(font);
        Release(_font);
        Release(_descriptor);
    }

    /// <summary>
    /// 按文件与 PostScript 名称打开字型；CoreText 不认识该字型，或打开的不是同一个字型时返回 null。
    /// <paramref name="known"/> 非零时是该字型现成的描述符（仍归调用方所有）。
    /// </summary>
    public static MacCoreTextGlyphSource? TryCreate(string path, string postScriptName, int glyphCount, int weight, IntPtr known = default)
    {
        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            IntPtr descriptor = known != IntPtr.Zero ? Retain(known) : CreateDescriptor(path, postScriptName);
            if (descriptor == IntPtr.Zero) return null;
            IntPtr font = CTFontCreateWithFontDescriptor(descriptor, 1000, IntPtr.Zero);
            bool variable = font != IntPtr.Zero && MacSystemFontProvider.HasAxis(font, WeightAxis);
            if (variable)
            {
                IntPtr instanced = Instantiate(descriptor, weight, MacSystemFontProvider.HasAxis(font, OpticalSizeAxis));
                Release(descriptor);
                Release(font);
                descriptor = instanced;
                font = CTFontCreateWithFontDescriptor(descriptor, 1000, IntPtr.Zero);
            }
            if (font != IntPtr.Zero && CTFontGetUnitsPerEm(font) is var unitsPerEm && unitsPerEm != 1000)
            {
                Release(font);
                font = CTFontCreateWithFontDescriptor(descriptor, unitsPerEm, IntPtr.Zero);
            }
            if (font == IntPtr.Zero || CTFontGetGlyphCount(font) != glyphCount)
            {
                Release(font);
                Release(descriptor);
                return null;
            }
            // CoreText 把取值限制在字体支持的范围内，并省略等于默认值的轴
            if (variable) weight = AppliedWeight(font, weight);
            return new MacCoreTextGlyphSource(descriptor, font, glyphCount, weight);
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    static IntPtr CreateDescriptor(string path, string postScriptName)
    {
        // 私有系统字体（名称以 '.' 开头）不能按名称创建，统一从文件中枚举
        IntPtr url = CreateFileUrl(path);
        IntPtr descriptors = CTFontManagerCreateFontDescriptorsFromURL(url);
        Release(url);
        if (descriptors == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            nint count = CFArrayGetCount(descriptors);
            IntPtr found = IntPtr.Zero;
            for (nint i = 0; i < count && found == IntPtr.Zero; i++)
            {
                IntPtr candidate = CFArrayGetValueAtIndex(descriptors, i);
                if (string.Equals(TakeString(CTFontDescriptorCopyAttribute(candidate, Keys.Name)), postScriptName, StringComparison.Ordinal))
                    found = candidate;
            }
            // 默认实例在枚举里可能用命名实例的名称（name 表记 -Default，CoreText 报 -Regular）
            int dash = postScriptName.LastIndexOf('-');
            if (found == IntPtr.Zero && dash > 0)
                foreach (string suffix in new[] { "-Regular", "-Default" })
                {
                    string alternative = postScriptName.Substring(0, dash) + suffix;
                    for (nint i = 0; i < count && found == IntPtr.Zero; i++)
                    {
                        IntPtr candidate = CFArrayGetValueAtIndex(descriptors, i);
                        if (string.Equals(TakeString(CTFontDescriptorCopyAttribute(candidate, Keys.Name)), alternative, StringComparison.Ordinal))
                            found = candidate;
                    }
                }
            if (found == IntPtr.Zero && count == 1) found = CFArrayGetValueAtIndex(descriptors, 0);
            // 数组元素随数组释放：复制一份带走
            if (found == IntPtr.Zero) return IntPtr.Zero;
            IntPtr empty = CreateDictionary(default, default);
            IntPtr copy = CTFontDescriptorCreateCopyWithAttributes(found, empty);
            Release(empty);
            return copy;
        }
        finally
        {
            Release(descriptors);
        }
    }

    static IntPtr Instantiate(IntPtr descriptor, int weight, bool opticalSize)
    {
        Span<IntPtr> axes = stackalloc IntPtr[2];
        Span<IntPtr> values = stackalloc IntPtr[2];
        axes[0] = CreateNumber(unchecked((int)WeightAxis));
        values[0] = CreateNumber(weight);
        int count = 1;
        if (opticalSize)
        {
            axes[1] = CreateNumber(unchecked((int)OpticalSizeAxis));
            values[1] = CreateNumber(TextOpticalSize);
            count = 2;
        }
        IntPtr variation = CreateDictionary(axes.Slice(0, count), values.Slice(0, count));
        IntPtr attributes = CreateDictionary(new[] { Keys.Variation }, new[] { variation });
        IntPtr result = CTFontDescriptorCreateCopyWithAttributes(descriptor, attributes);
        Release(attributes);
        Release(variation);
        for (int i = 0; i < count; i++)
        {
            Release(axes[i]);
            Release(values[i]);
        }
        return result;
    }

    static int AppliedWeight(IntPtr font, int requested)
    {
        IntPtr variation = CTFontCopyVariation(font);
        if (variation == IntPtr.Zero) return requested;
        IntPtr tag = CreateNumber(unchecked((int)WeightAxis));
        IntPtr value = CFDictionaryGetValue(variation, tag);
        if (value != IntPtr.Zero) requested = Math.Clamp((int)Math.Round(NumberValue(value)), 1, 1000);
        Release(tag);
        Release(variation);
        return requested;
    }

    public override int Weight { get; }

    public override bool GetOutline(ushort glyph, PathBuilder sink, in Matrix3x2 transform)
    {
        if (glyph >= _glyphCount) return false;
        IntPtr path = CTFontCreatePathForGlyph(_font, glyph, IntPtr.Zero);
        GC.KeepAlive(this);
        if (path == IntPtr.Zero) return true;   // 空格等没有轮廓的字形
        // CoreText 的 y 轴向上
        var state = new OutlineState(sink, Matrix3x2.CreateScale(1, -1) * transform);
        var handle = GCHandle.Alloc(state);
        try
        {
            CGPathApply(path, (void*)GCHandle.ToIntPtr(handle), &ApplyElement);
        }
        finally
        {
            handle.Free();
            Release(path);
        }
        return true;
    }

    sealed record OutlineState(PathBuilder Sink, Matrix3x2 Transform);

    [UnmanagedCallersOnly]
    static void ApplyElement(void* info, CGPathElement* element)
    {
        var state = (OutlineState)GCHandle.FromIntPtr((IntPtr)info).Target!;
        var sink = state.Sink;
        var p = element->Points;
        var m = state.Transform;
        switch (element->Type)
        {
            case 0: sink.MoveTo(Map(p[0], m)); break;
            case 1: sink.LineTo(Map(p[0], m)); break;
            case 2: sink.QuadTo(Map(p[0], m), Map(p[1], m)); break;
            case 3: sink.CubicTo(Map(p[0], m), Map(p[1], m), Map(p[2], m)); break;
            case 4: sink.Close(); break;
        }

        static Point Map(CTPoint p, in Matrix3x2 m)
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
        GC.KeepAlive(this);
        if (!(r.Width > 0 || r.Height > 0)) return false;
        bounds = new Rect((float)r.X, -(float)(r.Y + r.Height), (float)r.Width, (float)r.Height);
        return true;
    }

    static CTRect GetBounds(IntPtr font, ushort glyph) =>
        CTFontGetBoundingRectsForGlyphs(font, HorizontalOrientation, &glyph, null, 1);

    public override bool TryGetAdvance(ushort glyph, out int advance)
    {
        advance = 0;
        if (glyph >= _glyphCount) return false;
        var cache = Volatile.Read(ref _advances);
        if (cache is null) Volatile.Write(ref _advances, cache = new int[_glyphCount]);
        int cached = cache[glyph];
        if (cached == 0)
        {
            double width = CTFontGetAdvancesForGlyphs(_font, HorizontalOrientation, &glyph, IntPtr.Zero, 1);
            GC.KeepAlive(this);
            cache[glyph] = cached = (int)Math.Clamp(Math.Round(width), 0, ushort.MaxValue) + 1;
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
            if (_imageFonts[slot] == IntPtr.Zero)
                _imageFonts[slot] = CTFontCreateWithFontDescriptor(_descriptor, s_imageSizes[slot], IntPtr.Zero);
            image = DrawColorGlyph(_imageFonts[slot], glyph, s_imageSizes[slot]);
            // 淘汰的位图由终结器回收：本帧可能仍在使用
            if (_images.Count >= MaxCachedImages) _images.Remove(_imageOrder.Dequeue());
            _images[key] = image;
            _imageOrder.Enqueue(key);
            return image;
        }
    }

    static GlyphImage? DrawColorGlyph(IntPtr font, ushort glyph, int size)
    {
        if (font == IntPtr.Zero) return null;
        var bounds = GetBounds(font, glyph);
        if (!(bounds.Width > 0 && bounds.Height > 0)) return null;
        int left = (int)Math.Floor(bounds.X), bottom = (int)Math.Floor(bounds.Y);
        int width = (int)Math.Ceiling(bounds.X + bounds.Width) - left, height = (int)Math.Ceiling(bounds.Y + bounds.Height) - bottom;
        if (width <= 0 || height <= 0 || width > size * 4 || height > size * 4) return null;

        IntPtr pool = objc_autoreleasePoolPush();
        var bitmap = new Bitmap(new PixelSize(width, height), PixelFormat.Bgra8888);
        IntPtr colorSpace = CGColorSpaceCreateWithName(Keys.Srgb);
        // kCGBitmapByteOrder32Little | kCGImageAlphaPremultipliedFirst
        IntPtr context = CGBitmapContextCreate(bitmap.Address, width, height, 8, bitmap.RowBytes, colorSpace, (2u << 12) | 2u);
        if (context != IntPtr.Zero)
        {
            var position = new CTPoint { X = -left, Y = -bottom };
            CTFontDrawGlyphs(font, &glyph, &position, 1, context);
        }
        Release(context);
        Release(colorSpace);
        objc_autoreleasePoolPop(pool);
        if (context == IntPtr.Zero)
        {
            bitmap.Dispose();
            return null;
        }
        bitmap.Invalidate();
        return new GlyphImage(bitmap, new Point(left, -(bottom + height)), 1f, size);
    }
}
