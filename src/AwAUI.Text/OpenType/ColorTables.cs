using System;
using System.Collections.Generic;
using AwAUI.Graphics.Text;

namespace AwAUI.Text.OpenType;

/// <summary>COLR v0 彩色字形的一个图层（字形 ID + 调色板索引 + 解析后的颜色）。</summary>
public readonly struct ColorGlyphLayer
{
    public ColorGlyphLayer(ushort glyphId, ushort paletteIndex, Color? color)
    {
        GlyphId = glyphId;
        PaletteIndex = paletteIndex;
        Color = color;
    }

    public ushort GlyphId { get; }
    /// <summary>调色板颜色索引；0xFFFF 表示使用前景色。</summary>
    public ushort PaletteIndex { get; }
    /// <summary>从 CPAL 解析出的颜色；使用前景色（0xFFFF）时为 null。</summary>
    public Color? Color { get; }
    public bool UseForegroundColor => PaletteIndex == 0xFFFF;
}

/// <summary>sbix / CBDT 位图彩色字形数据。</summary>
public readonly struct BitmapGlyphData
{
    public BitmapGlyphData(ReadOnlyMemory<byte> imageBytes, uint formatTag, int ppem, float originX, float originY, int width = 0, int height = 0)
    {
        ImageBytes = imageBytes;
        FormatTag = formatTag;
        Ppem = ppem;
        OriginX = originX;
        OriginY = originY;
        Width = width;
        Height = height;
    }

    public ReadOnlyMemory<byte> ImageBytes { get; }
    /// <summary>图像格式标签（如 'png '、'jpg '、'tiff'）。</summary>
    public uint FormatTag { get; }
    public int Ppem { get; }
    public float OriginX { get; }
    public float OriginY { get; }
    public int Width { get; }
    public int Height { get; }
}

/// <summary>'sbix' 表：Apple / OpenType 位图彩色字形（PNG/JPG/TIFF/dupe）。</summary>
internal sealed class SbixTable
{
    static readonly uint DupeTag = OpenTypeTag.Make("dupe");
    static readonly uint EmjcTag = OpenTypeTag.Make("emjc");

    readonly ReadOnlyMemory<byte> _data;
    readonly int _numGlyphs;
    readonly int[] _strikeOffsets;
    readonly int[] _strikePpems;

    SbixTable(ReadOnlyMemory<byte> data, int numGlyphs, int[] strikeOffsets, int[] strikePpems)
    {
        _data = data;
        _numGlyphs = numGlyphs;
        _strikeOffsets = strikeOffsets;
        _strikePpems = strikePpems;
    }

    public int StrikeCount => _strikeOffsets.Length;
    public IReadOnlyList<int> StrikePpems => _strikePpems;

    public static SbixTable Parse(ReadOnlyMemory<byte> data, int numGlyphs)
    {
        var s = data.Span;
        if (s.Length < 8) throw new InvalidFontException("'sbix' table is too short.");
        int version = Be.U16(s, 0);
        if (version != 1) throw new InvalidFontException($"Unsupported 'sbix' version {version}.");
        uint numStrikesU = Be.U32(s, 4);
        if (numStrikesU > 4096 || 8 + (long)numStrikesU * 4 > s.Length)
            throw new InvalidFontException("'sbix' strike count is invalid.");
        int numStrikes = (int)numStrikesU;
        var offsets = new int[numStrikes];
        var ppems = new int[numStrikes];
        for (int i = 0; i < numStrikes; i++)
        {
            int off = Be.Offset32(s, 8 + i * 4);
            if (off + 4 + (long)(numGlyphs + 1) * 4 > s.Length)
                throw new InvalidFontException("'sbix' strike offset is out of range.");
            offsets[i] = off;
            ppems[i] = Be.U16(s, off);
        }
        return new SbixTable(data, numGlyphs, offsets, ppems);
    }

    /// <summary>
    /// 位图是否为 Apple 私有的 'emjc' 压缩格式（iOS 的 Apple Color Emoji；macOS 上同名字体是 PNG）。
    /// 一个字体内格式一致，检查第一个 strike 里第一个有位图的字形即可。
    /// </summary>
    public bool UsesEmjc
    {
        get
        {
            if (_strikeOffsets.Length == 0) return false;
            var s = _data.Span;
            int strike = _strikeOffsets[0];
            for (int g = 0; g < _numGlyphs; g++)
            {
                uint start = Be.U32(s, strike + 4 + g * 4), end = Be.U32(s, strike + 8 + g * 4);
                if (end < start + 8UL || strike + (long)end > s.Length) continue;
                uint tag = Be.U32(s, strike + (int)start + 4);
                if (tag != DupeTag) return tag == EmjcTag;
            }
            return false;
        }
    }

    public bool TryGetGlyph(ushort glyph, float size, out BitmapGlyphData bitmap)
    {
        bitmap = default;
        if (glyph >= _numGlyphs || _strikeOffsets.Length == 0) return false;

        // 选择大于等于目标字号的最小 strike；否则选最大的可用 strike
        int bestIdx = -1;
        int bestPpem = int.MaxValue;
        int maxIdx = 0;
        int maxPpem = _strikePpems[0];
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
            uint gStart = Be.U32(s, offPos);
            uint gEnd = Be.U32(s, offPos + 4);
            if (gEnd <= gStart || strikeOff + (long)gEnd > s.Length) return false;
            int len = (int)(gEnd - gStart);
            if (len < 8) return false;

            int gPos = strikeOff + (int)gStart;
            short originX = Be.I16(s, gPos);
            short originY = Be.I16(s, gPos + 2);
            uint tag = Be.U32(s, gPos + 4);
            if (tag == DupeTag)
            {
                if (len < 10) return false;
                curGlyph = Be.U16(s, gPos + 8);
                continue;
            }
            var bytes = _data.Slice(gPos + 8, len - 8);
            bitmap = new BitmapGlyphData(bytes, tag, ppem, originX, originY);
            return true;
        }
        return false;
    }
}

/// <summary>'CBLC' + 'CBDT' 表：Google / OpenType 彩色位图字形（格式 17/18/19）。</summary>
internal sealed class CbdtTable
{
    static readonly uint PngTag = OpenTypeTag.Make("png ");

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

    CbdtTable(ReadOnlyMemory<byte> cblc, ReadOnlyMemory<byte> cbdt, StrikeInfo[] strikes)
    {
        _cblc = cblc;
        _cbdt = cbdt;
        _strikes = strikes;
    }

    public int StrikeCount => _strikes.Length;

    public static CbdtTable Parse(ReadOnlyMemory<byte> cblc, ReadOnlyMemory<byte> cbdt)
    {
        var lc = cblc.Span;
        var dt = cbdt.Span;
        if (lc.Length < 8 || dt.Length < 4) throw new InvalidFontException("'CBLC'/'CBDT' table is too short.");
        uint numSizesU = Be.U32(lc, 4);
        if (numSizesU > 4096 || 8 + (long)numSizesU * 48 > lc.Length)
            throw new InvalidFontException("'CBLC' bitmapSizeTable is truncated.");
        int numSizes = (int)numSizesU;
        var strikes = new StrikeInfo[numSizes];
        for (int i = 0; i < numSizes; i++)
        {
            int p = 8 + i * 48;
            int arrOff = Be.Offset32(lc, p);
            int numSub = (int)Math.Min(int.MaxValue, Be.U32(lc, p + 8));
            int startGlyph = Be.U16(lc, p + 40);
            int endGlyph = Be.U16(lc, p + 42);
            int ppemY = lc[p + 45];
            strikes[i] = new StrikeInfo(arrOff, numSub, startGlyph, endGlyph, ppemY);
        }
        return new CbdtTable(cblc, cbdt, strikes);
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
            ushort first = Be.U16(lc, ep);
            ushort last = Be.U16(lc, ep + 2);
            if (glyph < first || glyph > last) continue;

            int subOff = arrBase + Be.Offset32(lc, ep + 4);
            if (subOff + 8 > lc.Length) return false;
            ushort indexFormat = Be.U16(lc, subOff);
            ushort imageFormat = Be.U16(lc, subOff + 2);
            int imageDataOffset = Be.Offset32(lc, subOff + 4);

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
                    cbdtStart = imageDataOffset + Be.Offset32(lc, p);
                    cbdtEnd = imageDataOffset + Be.Offset32(lc, p + 4);
                    break;
                }
                case 2:
                {
                    if (subOff + 20 > lc.Length) return false;
                    int imageSize = Be.Offset32(lc, subOff + 8);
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
                    cbdtStart = imageDataOffset + Be.U16(lc, p);
                    cbdtEnd = imageDataOffset + Be.U16(lc, p + 2);
                    break;
                }
                case 4:
                {
                    if (subOff + 12 > lc.Length) return false;
                    int numGlyphs = (int)Math.Min(int.MaxValue, Be.U32(lc, subOff + 8));
                    for (int k = 0; k < numGlyphs; k++)
                    {
                        int gp = subOff + 12 + k * 4;
                        if (gp + 8 > lc.Length) return false;
                        if (Be.U16(lc, gp) == glyph)
                        {
                            cbdtStart = imageDataOffset + Be.U16(lc, gp + 2);
                            cbdtEnd = imageDataOffset + Be.U16(lc, gp + 6);
                            break;
                        }
                    }
                    break;
                }
                case 5:
                {
                    if (subOff + 24 > lc.Length) return false;
                    int imageSize = Be.Offset32(lc, subOff + 8);
                    bigMetricsHeight = lc[subOff + 12];
                    bigMetricsWidth = lc[subOff + 13];
                    bigOriginX = (sbyte)lc[subOff + 14];
                    bigOriginY = (sbyte)lc[subOff + 15];
                    int numGlyphs = (int)Math.Min(int.MaxValue, Be.U32(lc, subOff + 20));
                    for (int k = 0; k < numGlyphs; k++)
                    {
                        int gp = subOff + 24 + k * 2;
                        if (gp + 2 > lc.Length) return false;
                        if (Be.U16(lc, gp) == glyph)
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
                case 17: // smallMetrics (5) + dataLen (4) + PNG
                {
                    if (cbdtStart + 9 > cbdtEnd) return false;
                    int h = dt[cbdtStart], w = dt[cbdtStart + 1];
                    float bx = (sbyte)dt[cbdtStart + 2], by = (sbyte)dt[cbdtStart + 3];
                    int dataLen = Be.Offset32(dt, cbdtStart + 5);
                    if (cbdtStart + 9 + dataLen > cbdtEnd) return false;
                    bitmap = new BitmapGlyphData(_cbdt.Slice(cbdtStart + 9, dataLen), PngTag, strike.PpemY, bx, by, w, h);
                    return true;
                }
                case 18: // bigMetrics (8) + dataLen (4) + PNG
                {
                    if (cbdtStart + 12 > cbdtEnd) return false;
                    int h = dt[cbdtStart], w = dt[cbdtStart + 1];
                    float bx = (sbyte)dt[cbdtStart + 2], by = (sbyte)dt[cbdtStart + 3];
                    int dataLen = Be.Offset32(dt, cbdtStart + 8);
                    if (cbdtStart + 12 + dataLen > cbdtEnd) return false;
                    bitmap = new BitmapGlyphData(_cbdt.Slice(cbdtStart + 12, dataLen), PngTag, strike.PpemY, bx, by, w, h);
                    return true;
                }
                case 19: // dataLen (4) + PNG
                {
                    if (cbdtStart + 4 > cbdtEnd) return false;
                    int dataLen = Be.Offset32(dt, cbdtStart);
                    if (cbdtStart + 4 + dataLen > cbdtEnd) return false;
                    bitmap = new BitmapGlyphData(_cbdt.Slice(cbdtStart + 4, dataLen), PngTag, strike.PpemY, bigOriginX, bigOriginY, bigMetricsWidth, bigMetricsHeight);
                    return true;
                }
                default:
                    return false;
            }
        }
        return false;
    }
}
