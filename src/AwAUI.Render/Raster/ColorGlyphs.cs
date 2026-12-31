using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Numerics;
using System.Threading;
using AwAUI.ColorFonts;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Text;

namespace AwAUI.Render.Raster;

/// <summary>COLR v0 彩色字形的一个图层。</summary>
internal readonly struct ColorGlyphLayer
{
    public ColorGlyphLayer(ushort glyphId, ushort paletteIndex, Color? color)
    {
        GlyphId = glyphId;
        PaletteIndex = paletteIndex;
        Color = color;
    }

    public ushort GlyphId { get; }
    public ushort PaletteIndex { get; }
    public Color? Color { get; }
    public bool IsForeground => PaletteIndex == 0xFFFF;
}

internal enum BitmapGlyphKind : byte
{
    Sbix = 0,
    Cbdt = 1,
}

/// <summary>sbix / CBDT 位图彩色字形数据。</summary>
internal readonly struct BitmapGlyphData
{
    public BitmapGlyphData(ReadOnlyMemory<byte> imageBytes, uint formatTag, int ppem, float originX, float originY,
        int width, int height, BitmapGlyphKind kind)
    {
        ImageBytes = imageBytes;
        FormatTag = formatTag;
        Ppem = ppem;
        OriginX = originX;
        OriginY = originY;
        Width = width;
        Height = height;
        Kind = kind;
    }

    public ReadOnlyMemory<byte> ImageBytes { get; }
    public uint FormatTag { get; }
    public int Ppem { get; }
    public float OriginX { get; }
    public float OriginY { get; }
    public int Width { get; }
    public int Height { get; }
    public BitmapGlyphKind Kind { get; }
}

/// <summary>
/// 每个 <see cref="FontFace"/> 缓存一次的 OpenType 彩色字形表（COLR v0 + v1 / CPAL / sbix / CBLC+CBDT）与解码后的位图缓存。
/// <para>
/// 同一字形有多种来源时按 FreeType / Skia 的优先级取用：COLR v1 绘制图 → COLR v0 图层 → 位图（sbix / CBDT）→ 普通轮廓。
/// COLR v1 字形由 <see cref="ColrPaintRasterizer"/> 光栅化成位图并缓存，之后与位图字形走同一条绘制路径。
/// </para>
/// </summary>
internal sealed class ColorGlyphTables
{
    const uint TagColr = 0x434F4C52; // 'COLR'
    const uint TagCpal = 0x4350414C; // 'CPAL'
    const uint TagSbix = 0x73626978; // 'sbix'
    const uint TagCblc = 0x43424C43; // 'CBLC'
    const uint TagCbdt = 0x43424454; // 'CBDT'
    const uint TagPng  = 0x706E6720; // 'png '
    const uint TagBgra = 0x62677261; // 'bgra'
    const uint TagDupe = 0x64757065; // 'dupe'

    static readonly ConditionalWeakTable<FontFace, ColorGlyphTables> s_cache = new();

    readonly ColrTable? _colr;
    readonly CpalTable? _cpal;
    readonly SbixReader? _sbix;
    readonly CbdtReader? _cbdt;
    static readonly Dictionary<(ushort Glyph, int SizeBits), ResolvedBitmapGlyph> s_emptyResolved = new();
    readonly object _bitmapLock = new();
    readonly Dictionary<(ushort Glyph, int Ppem, BitmapGlyphKind Kind), Bitmap?> _bitmaps = new();
    readonly Queue<(ushort Glyph, int Ppem, BitmapGlyphKind Kind)> _bitmapOrder = new();
    // 写时复制只读快照：读路径单次 Volatile.Read + Dictionary.TryGetValue 无锁命中，
    // 且避免引入 ConcurrentDictionary<..., struct>（会经 ConcurrentDictionaryTypeProps 间接拉入 DateTimeFormat）。
    Dictionary<(ushort Glyph, int SizeBits), ResolvedBitmapGlyph> _resolvedBitmaps = s_emptyResolved;
    const int MaxCachedBitmapsPerFace = 256;

    readonly struct ResolvedBitmapGlyph
    {
        public readonly Bitmap? Bitmap;
        public readonly float OriginX;
        public readonly float TopStrikeY;
        public readonly float Ppem;
        public readonly bool Found;

        public ResolvedBitmapGlyph(Bitmap? bitmap, float originX, float topStrikeY, float ppem, bool found)
        {
            Bitmap = bitmap;
            OriginX = originX;
            TopStrikeY = topStrikeY;
            Ppem = ppem;
            Found = found;
        }
    }

    ColorGlyphTables(FontFace face)
    {
        var cpalMem = face.GetTable(TagCpal);
        if (!cpalMem.IsEmpty) _cpal = CpalTable.TryParse(cpalMem);

        var colrMem = face.GetTable(TagColr);
        if (!colrMem.IsEmpty) _colr = ColrTable.TryParse(colrMem);

        var sbixMem = face.GetTable(TagSbix);
        if (!sbixMem.IsEmpty) _sbix = SbixReader.TryParse(sbixMem, face.GlyphCount);

        var cblcMem = face.GetTable(TagCblc);
        var cbdtMem = face.GetTable(TagCbdt);
        if (!cblcMem.IsEmpty && !cbdtMem.IsEmpty) _cbdt = CbdtReader.TryParse(cblcMem, cbdtMem);
    }

    public static ColorGlyphTables Get(FontFace face) =>
        s_cache.GetValue(face, static f => new ColorGlyphTables(f));

    public bool HasOpenTypeColorTables => _colr is not null || _sbix is not null || _cbdt is not null;

    public bool TryGetColrLayers(ushort glyph, out ColorGlyphLayer[] layers, int paletteIndex = 0)
    {
        if (_colr is null || !_colr.TryGetV0LayerRange(glyph, out int first, out int count))
        {
            layers = Array.Empty<ColorGlyphLayer>();
            return false;
        }
        layers = new ColorGlyphLayer[count];
        for (int i = 0; i < count; i++)
        {
            _colr.GetV0Layer(first + i, out ushort layerGid, out ushort palIdx);
            Color? color = null;
            if (palIdx != 0xFFFF && _cpal is not null && _cpal.TryGetColor(paletteIndex, palIdx, out var c))
                color = c;
            layers[i] = new ColorGlyphLayer(layerGid, palIdx, color);
        }
        return true;
    }

    /// <summary>解析后的 'COLR' 表（测试与诊断用）。</summary>
    internal ColrTable? Colr => _colr;

    /// <summary>
    /// 字形是否由 COLR v1 绘制图定义（且根绘制表有效）。为 true 时调用方不再查 v0 图层与位图：
    /// 即使光栅化后没有可见内容，也按 v1 字形处理（什么都不画）。
    /// </summary>
    public bool IsColrV1Glyph(ushort glyph) => _colr is { V1GlyphCount: > 0 } colr && colr.GetV1Glyph(glyph) is not null;

    // ---------------------------------------------------------------- COLR v1 位图缓存

    readonly record struct ColrV1Key(ushort Glyph, int SizeBucket, byte SubpixelX, bool Oblique, int Palette, uint Foreground, FontVariation Variation)
    {
        public override string ToString() => nameof(ColrV1Key);
    }

    sealed class ColrV1Entry
    {
        public ColrV1Entry(Bitmap? bitmap, Rect deviceRect)
        {
            Bitmap = bitmap;
            DeviceRect = deviceRect;
        }

        public Bitmap? Bitmap { get; }
        public Rect DeviceRect { get; }
        public long Bytes => Bitmap is null ? 64 : 64 + (long)Bitmap.Width * Bitmap.Height * 4;
    }

    readonly Dictionary<ColrV1Key, ColrV1Entry> _colrV1 = new();
    readonly Queue<ColrV1Key> _colrV1Order = new();
    long _colrV1Bytes;

    /// <summary>每个字型缓存的 COLR v1 位图总字节数上限（先进先出淘汰；被淘汰的位图由终结器回收，本帧仍在使用的不受影响）。</summary>
    internal const long MaxColrV1BytesPerFace = 16L << 20;

    [ThreadStatic] static ColrPaintRasterizer? t_colrRasterizer;

    /// <summary>COLR v1 光栅化次数（测试与诊断用：命中缓存时不增加）。</summary>
    internal int ColrV1Rasterizations;

    /// <summary>
    /// 取 COLR v1 字形在设备字号 <paramref name="deviceSize"/>、子像素 x 偏移 <paramref name="subpixelX"/>（1/4 px）下的位图（缓存）。
    /// <paramref name="deviceRect"/> 是位图在设备像素中的目标矩形，相对字形原点所在的整像素位置。
    /// 字形不是 v1 字形时返回 false；是 v1 字形但没有可见内容时返回 true 且 <paramref name="bitmap"/> 为 null。
    /// 前景色（调色板索引 0xFFFF）取 <paramref name="paint"/> 的纯色（alpha 视为 1，整体不透明度由调用方在绘制时乘上）；
    /// 非纯色画刷时用黑色。只有绘制图引用了前景色时前景色才进入缓存键。
    /// </summary>
    public bool TryGetColrV1Bitmap(FontFace face, in FontVariation variation, ushort glyph, float deviceSize, int subpixelX, bool oblique,
        in PaintData paint, out Bitmap? bitmap, out Rect deviceRect)
    {
        bitmap = null;
        deviceRect = default;
        if (_colr is not { V1GlyphCount: > 0 } colr || colr.GetV1Glyph(glyph) is not { } g) return false;
        int upem = face.Metrics.UnitsPerEm;
        int sizeBucket = (int)Math.Min(1 << 24, deviceSize * GlyphKey.SizeScale + 0.5f);
        if (upem <= 0 || sizeBucket <= 0 || !float.IsFinite(deviceSize)) return true;

        var fg = paint.IsSolid ? paint.Color.WithAlpha(1f) : Color.Black;
        uint fgKey = g.UsesForeground ? PackRgb(fg) : 0u;
        var key = new ColrV1Key(glyph, sizeBucket, (byte)subpixelX, oblique, 0, fgKey, variation);
        ColrV1Entry? entry;
        lock (_bitmapLock)
        {
            _colrV1.TryGetValue(key, out entry);
        }
        if (entry is null)
        {
            float scale = sizeBucket / (float)GlyphKey.SizeScale / upem;
            // 设计单位（y 向上）→ 设备像素（y 向下）：缩放、合成倾斜（与字形掩码的 GlyphMatrix 一致）、子像素平移
            var m = Matrix3x2.CreateScale(scale, -scale);
            if (oblique) m *= new Matrix3x2(1, 0, -GlyphRun.SyntheticObliqueSkew, 1, 0, 0);
            m *= Matrix3x2.CreateTranslation(subpixelX / (float)GlyphKey.SubpixelSteps, 0);
            var rasterizer = t_colrRasterizer ??= new ColrPaintRasterizer();
            var bmp = rasterizer.Render(face, variation, g, _cpal, 0, fg, m, out var rect);
            entry = new ColrV1Entry(bmp, rect);
            lock (_bitmapLock)
            {
                ColrV1Rasterizations++;
                if (_colrV1.TryGetValue(key, out var raced))
                {
                    entry = raced;   // 另一个线程（并行分带）先完成
                }
                else
                {
                    while (_colrV1Order.Count > 0 && _colrV1Bytes + entry.Bytes > MaxColrV1BytesPerFace)
                    {
                        var evict = _colrV1Order.Dequeue();
                        if (_colrV1.Remove(evict, out var old)) _colrV1Bytes -= old.Bytes;
                    }
                    _colrV1[key] = entry;
                    _colrV1Order.Enqueue(key);
                    _colrV1Bytes += entry.Bytes;
                }
            }
        }
        bitmap = entry.Bitmap is { IsDisposed: false } b ? b : null;
        deviceRect = entry.DeviceRect;
        return true;
    }

    /// <summary>缓存路径（均匀缩放 + 平移）下 COLR v1 位图的绘制命令：设备矩形换回局部坐标；1:1 时最近邻，被缩小过时线性。</summary>
    internal static DrawImageCmd ColrV1ImageCommand(Bitmap bmp, Rect deviceRect, int ix, int iy, in GlyphRunPlan plan, float opacity)
    {
        float s = plan.Scale;
        var dst = new Rect((ix + deviceRect.X - plan.TranslateX) / s, (iy + deviceRect.Y - plan.TranslateY) / s,
            deviceRect.Width / s, deviceRect.Height / s);
        bool exact = deviceRect.Width == bmp.Width && deviceRect.Height == bmp.Height;
        return new DrawImageCmd(-1, new Rect(0, 0, bmp.Width, bmp.Height), dst, exact ? ImageSampling.Nearest : ImageSampling.Linear, opacity);
    }

    /// <summary>
    /// 回退路径（旋转、非均匀缩放、超大字号）下 COLR v1 位图的绘制命令：位图按近似设备字号 <paramref name="deviceSize"/> 光栅化，
    /// 目标矩形换算到字形串的局部坐标后在当前变换下线性采样。不透明度为 0 时返回 false。
    /// </summary>
    internal static bool ColrV1FallbackImageCommand(Bitmap bmp, Rect deviceRect, GlyphRun run, Point origin, int index, float deviceSize,
        in PaintData paint, out DrawImageCmd cmd)
    {
        cmd = default;
        float opacity = paint.IsSolid ? paint.Color.A : 1f;
        if (opacity <= 0f || !(deviceSize > 0)) return false;
        float k = run.Size / deviceSize;
        var pos = run.Positions[index];
        var dst = new Rect(origin.X + pos.X + deviceRect.X * k, origin.Y + pos.Y + deviceRect.Y * k, deviceRect.Width * k, deviceRect.Height * k);
        cmd = new DrawImageCmd(-1, new Rect(0, 0, bmp.Width, bmp.Height), dst, ImageSampling.Linear, opacity);
        return true;
    }

    static uint PackRgb(Color c) =>
        0xFF000000u | ((uint)ScalarKernels.ToByte(c.R) << 16) | ((uint)ScalarKernels.ToByte(c.G) << 8) | ScalarKernels.ToByte(c.B);

    public bool TryGetBitmapGlyph(FontFace face, ushort glyph, float logicalSize, float deviceSize, out Bitmap? bitmap, out Rect logicalDstRelativeToOrigin)
    {
        bitmap = null;
        logicalDstRelativeToOrigin = default;

        // 1. 先检查 FontFace.GetColorGlyph（自定义 FontFace，或由平台字形源绘制的系统 emoji）
        var custom = face.GetColorGlyph(glyph, deviceSize);
        if (custom is not null && !custom.Bitmap.IsDisposed)
        {
            bitmap = custom.Bitmap;
            float k = custom.EmSize > 0 ? logicalSize / custom.EmSize : 1f;
            logicalDstRelativeToOrigin = new Rect(
                custom.Origin.X * k,
                custom.Origin.Y * k,
                bitmap.Width * custom.Scale * k,
                bitmap.Height * custom.Scale * k);
            return true;
        }

        // 2. 无锁快路径：同字形 + 精确设备字号直接命中，跳过 sbix/CBDT strike 扫描与全局 _bitmapLock 争抢
        if ((_sbix is null && _cbdt is null) || !float.IsFinite(deviceSize) || deviceSize <= 0f) return false;
        var resolvedKey = (glyph, BitConverter.SingleToInt32Bits(deviceSize));
        var resolvedSnap = Volatile.Read(ref _resolvedBitmaps);
        if (resolvedSnap.TryGetValue(resolvedKey, out var cached))
        {
            if (!cached.Found) return false;
            if (cached.Bitmap is not null && !cached.Bitmap.IsDisposed)
            {
                bitmap = cached.Bitmap;
                float s = logicalSize / cached.Ppem;
                logicalDstRelativeToOrigin = new Rect(
                    cached.OriginX * s,
                    cached.TopStrikeY * s,
                    bitmap.Width * s,
                    bitmap.Height * s);
                return true;
            }
            lock (_bitmapLock)
            {
                var cur = _resolvedBitmaps;
                if (cur.ContainsKey(resolvedKey))
                {
                    if (cur.Count <= 1)
                        Volatile.Write(ref _resolvedBitmaps, s_emptyResolved);
                    else
                    {
                        var next = new Dictionary<(ushort Glyph, int SizeBits), ResolvedBitmapGlyph>(cur);
                        next.Remove(resolvedKey);
                        Volatile.Write(ref _resolvedBitmaps, next);
                    }
                }
            }
        }

        // 3. 检查 sbix / CBDT
        BitmapGlyphData data = default;
        bool found = (_sbix is not null && _sbix.TryGetGlyph(glyph, deviceSize, out data))
                  || (_cbdt is not null && _cbdt.TryGetGlyph(glyph, deviceSize, out data));
        if (!found)
        {
            lock (_bitmapLock)
            {
                var cur = _resolvedBitmaps;
                if (cur.Count < MaxCachedBitmapsPerFace && !cur.ContainsKey(resolvedKey))
                {
                    var next = new Dictionary<(ushort Glyph, int SizeBits), ResolvedBitmapGlyph>(cur.Count + 1);
                    foreach (var kv in cur) next[kv.Key] = kv.Value;
                    next[resolvedKey] = new ResolvedBitmapGlyph(null, 0, 0, 0, found: false);
                    Volatile.Write(ref _resolvedBitmaps, next);
                }
            }
            return false;
        }

        var key = (glyph, data.Ppem, data.Kind);
        float topStrikeY = data.Kind == BitmapGlyphKind.Sbix ? -(data.OriginY) : -data.OriginY;
        float ppem = data.Ppem > 0 ? data.Ppem : 1f;
        lock (_bitmapLock)
        {
            bool evicted = false;
            if (!_bitmaps.TryGetValue(key, out bitmap) || (bitmap is not null && bitmap.IsDisposed))
            {
                bitmap = DecodeBitmapGlyph(data);
                if (!_bitmaps.ContainsKey(key) && _bitmaps.Count >= MaxCachedBitmapsPerFace && _bitmapOrder.Count > 0)
                {
                    var evict = _bitmapOrder.Dequeue();
                    _bitmaps.Remove(evict);
                    evicted = true;
                }
                _bitmaps[key] = bitmap;
                _bitmapOrder.Enqueue(key);
            }
            if (evicted)
                Volatile.Write(ref _resolvedBitmaps, s_emptyResolved);

            if (bitmap is null || bitmap.IsDisposed) return false;

            topStrikeY = data.Kind == BitmapGlyphKind.Sbix
                ? -(data.OriginY + bitmap.Height)
                : -data.OriginY;
            ppem = data.Ppem > 0 ? data.Ppem : Math.Max(1, Math.Max(bitmap.Width, bitmap.Height));

            var cur = _resolvedBitmaps;
            var next = cur.Count >= MaxCachedBitmapsPerFace
                ? new Dictionary<(ushort Glyph, int SizeBits), ResolvedBitmapGlyph>(1)
                : new Dictionary<(ushort Glyph, int SizeBits), ResolvedBitmapGlyph>(cur.Count + 1);
            if (cur.Count < MaxCachedBitmapsPerFace)
            {
                foreach (var kv in cur) next[kv.Key] = kv.Value;
            }
            next[resolvedKey] = new ResolvedBitmapGlyph(bitmap, data.OriginX, topStrikeY, ppem, found: true);
            Volatile.Write(ref _resolvedBitmaps, next);
        }
        float scale = logicalSize / ppem;
        logicalDstRelativeToOrigin = new Rect(
            data.OriginX * scale,
            topStrikeY * scale,
            bitmap.Width * scale,
            bitmap.Height * scale);
        return true;
    }

    public static void ResolveLayerPaint(in ColorGlyphLayer layer, in PaintData basePaint, object? baseBrush,
        out PaintData layerPaint, out object? layerBrush)
    {
        if (layer.IsForeground)
        {
            layerPaint = basePaint;
            layerBrush = baseBrush;
            return;
        }
        var c = layer.Color ?? Color.Black;
        if (basePaint.IsSolid && basePaint.Color.A < 1f)
            c = new Color(c.R, c.G, c.B, c.A * basePaint.Color.A);
        layerPaint = new PaintData(c, -1, basePaint.BlendMode);
        layerBrush = null;
    }

    static Bitmap? DecodeBitmapGlyph(in BitmapGlyphData data)
    {
        var span = data.ImageBytes.Span;
        if (data.FormatTag == TagPng || MinimalPngDecoder.CanDecode(span))
            return MinimalPngDecoder.TryDecode(span);

        if (data.FormatTag == TagBgra && data.Width > 0 && data.Height > 0)
        {
            int expected = data.Width * data.Height * 4;
            if (span.Length >= expected)
            {
                var bmp = new Bitmap(new PixelSize(data.Width, data.Height), PixelFormat.Bgra8888);
                int stride = data.Width * 4;
                for (int y = 0; y < data.Height; y++)
                    span.Slice(y * stride, stride).CopyTo(bmp.GetRow(y));
                bmp.Invalidate();
                return bmp;
            }
        }
        return null;
    }

    static ushort ReadU16(ReadOnlySpan<byte> s, int o) => (ushort)((s[o] << 8) | s[o + 1]);
    static short ReadI16(ReadOnlySpan<byte> s, int o) => (short)((s[o] << 8) | s[o + 1]);
    static uint ReadU32(ReadOnlySpan<byte> s, int o) => (uint)((s[o] << 24) | (s[o + 1] << 16) | (s[o + 2] << 8) | s[o + 3]);
    static int ReadOffset32(ReadOnlySpan<byte> s, int o) => (int)ReadU32(s, o);

    sealed class SbixReader
    {
        readonly ReadOnlyMemory<byte> _data;
        readonly int _numGlyphs;
        readonly int[] _strikeOffsets;
        readonly int[] _strikePpems;

        SbixReader(ReadOnlyMemory<byte> data, int numGlyphs, int[] strikeOffsets, int[] strikePpems)
        {
            _data = data;
            _numGlyphs = numGlyphs;
            _strikeOffsets = strikeOffsets;
            _strikePpems = strikePpems;
        }

        public static SbixReader? TryParse(ReadOnlyMemory<byte> data, int numGlyphs)
        {
            var s = data.Span;
            if (s.Length < 8 || numGlyphs <= 0) return null;
            int version = ReadU16(s, 0);
            if (version != 1) return null;
            uint numStrikesU = ReadU32(s, 4);
            if (numStrikesU > 4096 || 8 + (long)numStrikesU * 4 > s.Length) return null;
            int numStrikes = (int)numStrikesU;
            var offsets = new int[numStrikes];
            var ppems = new int[numStrikes];
            for (int i = 0; i < numStrikes; i++)
            {
                int off = ReadOffset32(s, 8 + i * 4);
                if (off < 0 || off + 4 + (long)(numGlyphs + 1) * 4 > s.Length) return null;
                offsets[i] = off;
                ppems[i] = ReadU16(s, off);
            }
            return new SbixReader(data, numGlyphs, offsets, ppems);
        }

        public bool TryGetGlyph(ushort glyph, float size, out BitmapGlyphData bitmap)
        {
            bitmap = default;
            if (glyph >= _numGlyphs || _strikeOffsets.Length == 0) return false;

            int bestIdx = -1, bestPpem = int.MaxValue;
            int maxIdx = 0, maxPpem = _strikePpems[0];
            for (int i = 0; i < _strikePpems.Length; i++)
            {
                int p = _strikePpems[i];
                if (p > maxPpem) { maxPpem = p; maxIdx = i; }
                if (p >= size && p < bestPpem) { bestPpem = p; bestIdx = i; }
            }
            int strikeIdx = bestIdx >= 0 ? bestIdx : maxIdx;
            int strikeOff = _strikeOffsets[strikeIdx];
            int ppem = _strikePpems[strikeIdx];

            var s = _data.Span;
            ushort curGlyph = glyph;
            for (int hop = 0; hop < 4; hop++)
            {
                if (curGlyph >= _numGlyphs) return false;
                int offPos = strikeOff + 4 + curGlyph * 4;
                uint gStart = ReadU32(s, offPos);
                uint gEnd = ReadU32(s, offPos + 4);
                if (gEnd <= gStart || strikeOff + (long)gEnd > s.Length) return false;
                int len = (int)(gEnd - gStart);
                if (len < 8) return false;

                int gPos = strikeOff + (int)gStart;
                short originX = ReadI16(s, gPos);
                short originY = ReadI16(s, gPos + 2);
                uint tag = ReadU32(s, gPos + 4);
                if (tag == TagDupe)
                {
                    if (len < 10) return false;
                    curGlyph = ReadU16(s, gPos + 8);
                    continue;
                }
                var bytes = _data.Slice(gPos + 8, len - 8);
                bitmap = new BitmapGlyphData(bytes, tag, ppem, originX, originY, 0, 0, BitmapGlyphKind.Sbix);
                return true;
            }
            return false;
        }
    }

    sealed class CbdtReader
    {
        readonly ReadOnlyMemory<byte> _cblc;
        readonly ReadOnlyMemory<byte> _cbdt;
        readonly StrikeInfo[] _strikes;

        readonly struct StrikeInfo
        {
            public StrikeInfo(int indexSubTableArrayOffset, int numberOfIndexSubTables, int startGlyph, int endGlyph, int ppemY)
            {
                IndexSubTableArrayOffset = indexSubTableArrayOffset;
                NumberOfIndexSubTables = numberOfIndexSubTables;
                StartGlyph = startGlyph;
                EndGlyph = endGlyph;
                PpemY = ppemY;
            }
            public int IndexSubTableArrayOffset { get; }
            public int NumberOfIndexSubTables { get; }
            public int StartGlyph { get; }
            public int EndGlyph { get; }
            public int PpemY { get; }
        }

        CbdtReader(ReadOnlyMemory<byte> cblc, ReadOnlyMemory<byte> cbdt, StrikeInfo[] strikes)
        {
            _cblc = cblc;
            _cbdt = cbdt;
            _strikes = strikes;
        }

        public static CbdtReader? TryParse(ReadOnlyMemory<byte> cblc, ReadOnlyMemory<byte> cbdt)
        {
            var lc = cblc.Span;
            var dt = cbdt.Span;
            if (lc.Length < 8 || dt.Length < 4) return null;
            uint numSizesU = ReadU32(lc, 4);
            if (numSizesU > 4096 || 8 + (long)numSizesU * 48 > lc.Length) return null;
            int numSizes = (int)numSizesU;
            var strikes = new StrikeInfo[numSizes];
            for (int i = 0; i < numSizes; i++)
            {
                int p = 8 + i * 48;
                int arrOff = ReadOffset32(lc, p);
                if (arrOff < 0) return null;
                int numSub = (int)Math.Min(int.MaxValue, ReadU32(lc, p + 8));
                int startGlyph = ReadU16(lc, p + 40);
                int endGlyph = ReadU16(lc, p + 42);
                int ppemY = lc[p + 45];
                strikes[i] = new StrikeInfo(arrOff, numSub, startGlyph, endGlyph, ppemY);
            }
            return new CbdtReader(cblc, cbdt, strikes);
        }

        public bool TryGetGlyph(ushort glyph, float size, out BitmapGlyphData bitmap)
        {
            bitmap = default;
            if (_strikes.Length == 0) return false;

            int bestIdx = -1, bestPpem = int.MaxValue;
            int maxIdx = 0, maxPpem = _strikes[0].PpemY;
            for (int i = 0; i < _strikes.Length; i++)
            {
                int p = _strikes[i].PpemY;
                if (p > maxPpem) { maxPpem = p; maxIdx = i; }
                if (p >= size && p < bestPpem) { bestPpem = p; bestIdx = i; }
            }
            var strike = _strikes[bestIdx >= 0 ? bestIdx : maxIdx];
            if (glyph < strike.StartGlyph || glyph > strike.EndGlyph) return false;

            var lc = _cblc.Span;
            int arrBase = strike.IndexSubTableArrayOffset;
            for (int i = 0; i < strike.NumberOfIndexSubTables; i++)
            {
                int ep = arrBase + i * 8;
                if (ep + 8 > lc.Length) break;
                ushort first = ReadU16(lc, ep);
                ushort last = ReadU16(lc, ep + 2);
                if (glyph < first || glyph > last) continue;

                int subOff = arrBase + ReadOffset32(lc, ep + 4);
                if (subOff < 0 || subOff + 8 > lc.Length) return false;
                ushort indexFormat = ReadU16(lc, subOff);
                ushort imageFormat = ReadU16(lc, subOff + 2);
                int imageDataOffset = ReadOffset32(lc, subOff + 4);
                if (imageDataOffset < 0) return false;

                int cbdtStart = -1, cbdtEnd = -1;
                int bigMetricsWidth = 0, bigMetricsHeight = 0;
                float bigOriginX = 0, bigOriginY = 0;
                int idx = glyph - first;

                switch (indexFormat)
                {
                    case 1:
                    {
                        int p = subOff + 8 + idx * 4;
                        if (p + 8 > lc.Length) return false;
                        cbdtStart = imageDataOffset + ReadOffset32(lc, p);
                        cbdtEnd = imageDataOffset + ReadOffset32(lc, p + 4);
                        break;
                    }
                    case 2:
                    {
                        if (subOff + 20 > lc.Length) return false;
                        int imageSize = ReadOffset32(lc, subOff + 8);
                        bigMetricsHeight = lc[subOff + 12];
                        bigMetricsWidth = lc[subOff + 13];
                        bigOriginX = (sbyte)lc[subOff + 14];
                        bigOriginY = (sbyte)lc[subOff + 15];
                        cbdtStart = imageDataOffset + idx * imageSize;
                        cbdtEnd = cbdtStart + imageSize;
                        break;
                    }
                    case 3:
                    {
                        int p = subOff + 8 + idx * 2;
                        if (p + 4 > lc.Length) return false;
                        cbdtStart = imageDataOffset + ReadU16(lc, p);
                        cbdtEnd = imageDataOffset + ReadU16(lc, p + 2);
                        break;
                    }
                    case 4:
                    {
                        if (subOff + 12 > lc.Length) return false;
                        int numGlyphs = (int)Math.Min(int.MaxValue, ReadU32(lc, subOff + 8));
                        for (int k = 0; k < numGlyphs; k++)
                        {
                            int gp = subOff + 12 + k * 4;
                            if (gp + 8 > lc.Length) return false;
                            if (ReadU16(lc, gp) == glyph)
                            {
                                cbdtStart = imageDataOffset + ReadU16(lc, gp + 2);
                                cbdtEnd = imageDataOffset + ReadU16(lc, gp + 6);
                                break;
                            }
                        }
                        break;
                    }
                    case 5:
                    {
                        if (subOff + 24 > lc.Length) return false;
                        int imageSize = ReadOffset32(lc, subOff + 8);
                        bigMetricsHeight = lc[subOff + 12];
                        bigMetricsWidth = lc[subOff + 13];
                        bigOriginX = (sbyte)lc[subOff + 14];
                        bigOriginY = (sbyte)lc[subOff + 15];
                        int numGlyphs = (int)Math.Min(int.MaxValue, ReadU32(lc, subOff + 20));
                        for (int k = 0; k < numGlyphs; k++)
                        {
                            int gp = subOff + 24 + k * 2;
                            if (gp + 2 > lc.Length) return false;
                            if (ReadU16(lc, gp) == glyph)
                            {
                                cbdtStart = imageDataOffset + k * imageSize;
                                cbdtEnd = cbdtStart + imageSize;
                                break;
                            }
                        }
                        break;
                    }
                    default:
                        return false;
                }

                if (cbdtStart < 0 || cbdtEnd <= cbdtStart || cbdtEnd > _cbdt.Length) return false;
                var dt = _cbdt.Span;
                switch (imageFormat)
                {
                    case 17:
                    {
                        if (cbdtStart + 9 > cbdtEnd) return false;
                        int h = dt[cbdtStart], w = dt[cbdtStart + 1];
                        float bx = (sbyte)dt[cbdtStart + 2], by = (sbyte)dt[cbdtStart + 3];
                        int dataLen = ReadOffset32(dt, cbdtStart + 5);
                        if (dataLen < 0 || cbdtStart + 9 + dataLen > cbdtEnd) return false;
                        bitmap = new BitmapGlyphData(_cbdt.Slice(cbdtStart + 9, dataLen), TagPng, strike.PpemY, bx, by, w, h, BitmapGlyphKind.Cbdt);
                        return true;
                    }
                    case 18:
                    {
                        if (cbdtStart + 12 > cbdtEnd) return false;
                        int h = dt[cbdtStart], w = dt[cbdtStart + 1];
                        float bx = (sbyte)dt[cbdtStart + 2], by = (sbyte)dt[cbdtStart + 3];
                        int dataLen = ReadOffset32(dt, cbdtStart + 8);
                        if (dataLen < 0 || cbdtStart + 12 + dataLen > cbdtEnd) return false;
                        bitmap = new BitmapGlyphData(_cbdt.Slice(cbdtStart + 12, dataLen), TagPng, strike.PpemY, bx, by, w, h, BitmapGlyphKind.Cbdt);
                        return true;
                    }
                    case 19:
                    {
                        if (cbdtStart + 4 > cbdtEnd) return false;
                        int dataLen = ReadOffset32(dt, cbdtStart);
                        if (dataLen < 0 || cbdtStart + 4 + dataLen > cbdtEnd) return false;
                        bitmap = new BitmapGlyphData(_cbdt.Slice(cbdtStart + 4, dataLen), TagPng, strike.PpemY, bigOriginX, bigOriginY, bigMetricsWidth, bigMetricsHeight, BitmapGlyphKind.Cbdt);
                        return true;
                    }
                    default:
                        return false;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// 轻量级 PNG 解码器（供 sbix / CBDT 位图彩色字形使用，避免 AwAUI.Render 反向依赖 AwAUI.Imaging）。
    /// 支持 8/16 位灰度、灰度+α、RGB、RGBA 与调色板（含 tRNS），不支持隔行扫描。
    /// </summary>
    static class MinimalPngDecoder
    {
        static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        public static bool CanDecode(ReadOnlySpan<byte> data) =>
            data.Length >= 8 && data.Slice(0, 8).SequenceEqual(Signature);

        public static Bitmap? TryDecode(ReadOnlySpan<byte> data)
        {
            if (!CanDecode(data)) return null;
            int pos = 8;
            int width = 0, height = 0, bitDepth = 0, colorType = 0, interlace = 0;
            byte[]? palette = null, transparency = null;
            using var idat = new MemoryStream();
            while (pos + 12 <= data.Length)
            {
                uint lenU = ReadU32(data, pos);
                if (lenU > int.MaxValue) return null;
                int len = (int)lenU;
                uint type = ReadU32(data, pos + 4);
                int body = pos + 8;
                if (body + (long)len + 4 > data.Length) return null;
                switch (type)
                {
                    case 0x49484452: // IHDR
                        if (len < 13) return null;
                        width = (int)ReadU32(data, body);
                        height = (int)ReadU32(data, body + 4);
                        bitDepth = data[body + 8];
                        colorType = data[body + 9];
                        interlace = data[body + 12];
                        break;
                    case 0x504C5445: // PLTE
                        palette = data.Slice(body, len).ToArray();
                        break;
                    case 0x74524E53: // tRNS
                        transparency = data.Slice(body, len).ToArray();
                        break;
                    case 0x49444154: // IDAT
                        var chunk = data.Slice(body, len).ToArray();
                        idat.Write(chunk, 0, chunk.Length);
                        break;
                    case 0x49454E44: // IEND
                        pos = data.Length;
                        continue;
                }
                pos = body + len + 4;
            }

            if (width <= 0 || height <= 0 || interlace != 0) return null;
            if (bitDepth != 8 && bitDepth != 16) return null;
            int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
            if (channels == 0) return null;

            int bpp = channels * bitDepth / 8;
            int stride = width * bpp;
            long rawBytes = ((long)stride + 1) * height;
            if ((long)width * height * 4 > 64L << 20 || rawBytes > 64L << 20) return null;

            var compressed = idat.ToArray();
            if (compressed.Length < 2) return null;
            int zlibSkip = (compressed[1] & 0x20) != 0 ? 6 : 2;
            if (compressed.Length <= zlibSkip) return null;

            var raw = new byte[(int)rawBytes];
            try
            {
                using var ms = new MemoryStream(compressed, zlibSkip, compressed.Length - zlibSkip);
                using var ds = new DeflateStream(ms, CompressionMode.Decompress);
                int off = 0;
                while (off < raw.Length)
                {
                    int read = ds.Read(raw, off, raw.Length - off);
                    if (read <= 0) break;
                    off += read;
                }
                if (off != raw.Length) return null;
            }
            catch
            {
                return null;
            }

            for (int y = 0; y < height; y++)
            {
                int row = y * (stride + 1);
                int filter = raw[row];
                int cur = row + 1, prev = row - stride;
                for (int i = 0; i < stride; i++)
                {
                    int a = i >= bpp ? raw[cur + i - bpp] : 0;
                    int b = y > 0 ? raw[prev + i] : 0;
                    int c = y > 0 && i >= bpp ? raw[prev + i - bpp] : 0;
                    int pred = filter switch
                    {
                        0 => 0,
                        1 => a,
                        2 => b,
                        3 => (a + b) >> 1,
                        4 => Paeth(a, b, c),
                        _ => -1,
                    };
                    if (pred < 0) return null;
                    raw[cur + i] = (byte)(raw[cur + i] + pred);
                }
            }

            var rgba = new byte[width * height * 4];
            int step = bitDepth / 8;
            for (int y = 0; y < height; y++)
            {
                int src = y * (stride + 1) + 1;
                for (int x = 0; x < width; x++)
                {
                    int s = src + x * bpp, d = (y * width + x) * 4;
                    byte r, g, b, a = 255;
                    switch (colorType)
                    {
                        case 0:
                            r = g = b = raw[s];
                            break;
                        case 4:
                            r = g = b = raw[s];
                            a = raw[s + step];
                            break;
                        case 2:
                            r = raw[s]; g = raw[s + step]; b = raw[s + 2 * step];
                            break;
                        case 3:
                        {
                            int idx = raw[s];
                            if (palette is null || idx * 3 + 2 >= palette.Length) return null;
                            r = palette[idx * 3]; g = palette[idx * 3 + 1]; b = palette[idx * 3 + 2];
                            if (transparency is not null && idx < transparency.Length) a = transparency[idx];
                            break;
                        }
                        default:
                            r = raw[s]; g = raw[s + step]; b = raw[s + 2 * step]; a = raw[s + 3 * step];
                            break;
                    }
                    rgba[d] = r; rgba[d + 1] = g; rgba[d + 2] = b; rgba[d + 3] = a;
                }
            }
            return Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(width, height));
        }

        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }
}
