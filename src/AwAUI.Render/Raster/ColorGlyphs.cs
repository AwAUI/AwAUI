using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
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
/// 每个 <see cref="FontFace"/> 缓存一次的 OpenType 彩色字形表（COLR v0 / CPAL / sbix / CBLC+CBDT）与解码后的位图缓存。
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

    readonly ColrReader? _colr;
    readonly CpalReader? _cpal;
    readonly SbixReader? _sbix;
    readonly CbdtReader? _cbdt;
    readonly object _bitmapLock = new();
    readonly Dictionary<(ushort Glyph, int Ppem, BitmapGlyphKind Kind), Bitmap?> _bitmaps = new();
    readonly Queue<(ushort Glyph, int Ppem, BitmapGlyphKind Kind)> _bitmapOrder = new();
    const int MaxCachedBitmapsPerFace = 256;

    ColorGlyphTables(FontFace face)
    {
        var cpalMem = face.GetTable(TagCpal);
        if (!cpalMem.IsEmpty) _cpal = CpalReader.TryParse(cpalMem);

        var colrMem = face.GetTable(TagColr);
        if (!colrMem.IsEmpty) _colr = ColrReader.TryParse(colrMem);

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
        if (_colr is null)
        {
            layers = Array.Empty<ColorGlyphLayer>();
            return false;
        }
        return _colr.TryGetLayers(glyph, _cpal, paletteIndex, out layers);
    }

    public bool TryGetBitmapGlyph(FontFace face, ushort glyph, float logicalSize, float deviceSize, out Bitmap? bitmap, out Rect logicalDstRelativeToOrigin)
    {
        bitmap = null;
        logicalDstRelativeToOrigin = default;

        // 1. 先检查 FontFace.GetColorGlyph（供自定义 FontFace 或未来直接实现使用）
        var custom = face.GetColorGlyph(glyph, deviceSize);
        if (custom is not null && !custom.Bitmap.IsDisposed)
        {
            bitmap = custom.Bitmap;
            logicalDstRelativeToOrigin = new Rect(
                custom.Origin.X,
                custom.Origin.Y,
                bitmap.Width * custom.Scale,
                bitmap.Height * custom.Scale);
            return true;
        }

        // 2. 检查 sbix / CBDT
        BitmapGlyphData data = default;
        bool found = (_sbix is not null && _sbix.TryGetGlyph(glyph, deviceSize, out data))
                  || (_cbdt is not null && _cbdt.TryGetGlyph(glyph, deviceSize, out data));
        if (!found) return false;

        var key = (glyph, data.Ppem, data.Kind);
        lock (_bitmapLock)
        {
            if (!_bitmaps.TryGetValue(key, out bitmap))
            {
                bitmap = DecodeBitmapGlyph(data);
                if (_bitmaps.Count >= MaxCachedBitmapsPerFace && _bitmapOrder.Count > 0)
                {
                    var evict = _bitmapOrder.Dequeue();
                    _bitmaps.Remove(evict);
                }
                _bitmaps[key] = bitmap;
                _bitmapOrder.Enqueue(key);
            }
        }
        if (bitmap is null || bitmap.IsDisposed) return false;

        float topStrikeY = data.Kind == BitmapGlyphKind.Sbix
            ? -(data.OriginY + bitmap.Height)
            : -data.OriginY;
        float ppem = data.Ppem > 0 ? data.Ppem : Math.Max(1, Math.Max(bitmap.Width, bitmap.Height));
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

    sealed class CpalReader
    {
        readonly ReadOnlyMemory<byte> _data;
        readonly int _numPaletteEntries;
        readonly int _numPalettes;
        readonly int _numColorRecords;
        readonly int _colorRecordsOffset;

        CpalReader(ReadOnlyMemory<byte> data, int numPaletteEntries, int numPalettes, int numColorRecords, int colorRecordsOffset)
        {
            _data = data;
            _numPaletteEntries = numPaletteEntries;
            _numPalettes = numPalettes;
            _numColorRecords = numColorRecords;
            _colorRecordsOffset = colorRecordsOffset;
        }

        public static CpalReader? TryParse(ReadOnlyMemory<byte> data)
        {
            var s = data.Span;
            if (s.Length < 12) return null;
            int version = ReadU16(s, 0);
            if (version > 1) return null;
            int numPaletteEntries = ReadU16(s, 2);
            int numPalettes = ReadU16(s, 4);
            int numColorRecords = ReadU16(s, 6);
            int colorRecordsOffset = ReadOffset32(s, 8);
            if (colorRecordsOffset < 0) return null;
            if (12 + (long)numPalettes * 2 > s.Length) return null;
            if ((long)colorRecordsOffset + (long)numColorRecords * 4 > s.Length) return null;
            return new CpalReader(data, numPaletteEntries, numPalettes, numColorRecords, colorRecordsOffset);
        }

        public bool TryGetColor(int paletteIndex, int entryIndex, out Color color)
        {
            color = default;
            if ((uint)paletteIndex >= (uint)_numPalettes || (uint)entryIndex >= (uint)_numPaletteEntries) return false;
            var s = _data.Span;
            int firstRecord = ReadU16(s, 12 + paletteIndex * 2);
            int recIdx = firstRecord + entryIndex;
            if ((uint)recIdx >= (uint)_numColorRecords) return false;
            int p = _colorRecordsOffset + recIdx * 4;
            byte b = s[p], g = s[p + 1], r = s[p + 2], a = s[p + 3];
            color = Color.FromRgba(r, g, b, a);
            return true;
        }
    }

    sealed class ColrReader
    {
        readonly ReadOnlyMemory<byte> _data;
        readonly int _numBaseGlyphs;
        readonly int _baseGlyphsOffset;
        readonly int _layersOffset;
        readonly int _numLayers;

        ColrReader(ReadOnlyMemory<byte> data, int numBaseGlyphs, int baseGlyphsOffset, int layersOffset, int numLayers)
        {
            _data = data;
            _numBaseGlyphs = numBaseGlyphs;
            _baseGlyphsOffset = baseGlyphsOffset;
            _layersOffset = layersOffset;
            _numLayers = numLayers;
        }

        public static ColrReader? TryParse(ReadOnlyMemory<byte> data)
        {
            var s = data.Span;
            if (s.Length < 14) return null;
            int version = ReadU16(s, 0);
            if (version > 1) return null;
            int numBaseGlyphs = ReadU16(s, 2);
            int baseGlyphsOffset = ReadOffset32(s, 4);
            int layersOffset = ReadOffset32(s, 8);
            int numLayers = ReadU16(s, 12);
            if (baseGlyphsOffset < 0 || layersOffset < 0) return null;
            if ((long)baseGlyphsOffset + (long)numBaseGlyphs * 6 > s.Length) return null;
            if ((long)layersOffset + (long)numLayers * 4 > s.Length) return null;
            return new ColrReader(data, numBaseGlyphs, baseGlyphsOffset, layersOffset, numLayers);
        }

        public bool TryGetLayers(ushort glyph, CpalReader? cpal, int paletteIndex, out ColorGlyphLayer[] layers)
        {
            layers = Array.Empty<ColorGlyphLayer>();
            if (_numBaseGlyphs == 0) return false;
            var s = _data.Span;
            int lo = 0, hi = _numBaseGlyphs - 1;
            while (lo <= hi)
            {
                int mid = (int)(((uint)lo + (uint)hi) >> 1);
                int p = _baseGlyphsOffset + mid * 6;
                ushort gid = ReadU16(s, p);
                if (gid == glyph)
                {
                    int firstLayer = ReadU16(s, p + 2);
                    int count = ReadU16(s, p + 4);
                    if (count == 0 || (long)firstLayer + count > _numLayers) return false;
                    layers = new ColorGlyphLayer[count];
                    for (int i = 0; i < count; i++)
                    {
                        int lp = _layersOffset + (firstLayer + i) * 4;
                        ushort layerGid = ReadU16(s, lp);
                        ushort palIdx = ReadU16(s, lp + 2);
                        Color? color = null;
                        if (palIdx != 0xFFFF && cpal is not null && cpal.TryGetColor(paletteIndex, palIdx, out var c))
                            color = c;
                        layers[i] = new ColorGlyphLayer(layerGid, palIdx, color);
                    }
                    return true;
                }
                if (gid < glyph) lo = mid + 1;
                else hi = mid - 1;
            }
            return false;
        }
    }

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
