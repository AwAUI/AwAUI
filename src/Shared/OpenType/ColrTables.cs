using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;

// 'COLR'（v0 分层 + v1 绘制图）与 'CPAL' 的唯一解析实现。
// 源文件同时链接进 AwAUI.Text（OpenTypeFace 的公开 API、墨迹包围盒）与 AwAUI.Render（彩色字形光栅化），
// 两者互不引用，又都要读同一张表；类型都是 internal，各程序集各有一份编译结果。
//
// 解析从不抛出：表头损坏时 TryParse 返回 null；单个绘制表越界、格式未知、成环或嵌套过深时只丢弃该子图
// （规范「the paint table at which the error occurs should be ignored」），根绘制表无效时整个 v1 字形视为不存在，
// 调用方回退到 COLR v0 → 位图（CBDT / sbix）→ 轮廓。可变字体的 Var* 格式按默认实例读取（变化增量全部为 0）。
namespace AwAUI.ColorFonts;

/// <summary>带边界检查的大端读取（不抛出，调用方先用 <see cref="In"/> 检查范围）。</summary>
internal static class ColrBytes
{
    public static bool In(ReadOnlySpan<byte> s, long offset, long size) => offset >= 0 && size >= 0 && offset + size <= s.Length;
    public static ushort U16(ReadOnlySpan<byte> s, int o) => (ushort)((s[o] << 8) | s[o + 1]);
    public static short I16(ReadOnlySpan<byte> s, int o) => (short)((s[o] << 8) | s[o + 1]);
    public static int U24(ReadOnlySpan<byte> s, int o) => (s[o] << 16) | (s[o + 1] << 8) | s[o + 2];
    public static uint U32(ReadOnlySpan<byte> s, int o) => (uint)((s[o] << 24) | (s[o + 1] << 16) | (s[o + 2] << 8) | s[o + 3]);
    public static float F2Dot14(ReadOnlySpan<byte> s, int o) => I16(s, o) / 16384f;
    public static float Fixed(ReadOnlySpan<byte> s, int o) => (int)U32(s, o) / 65536f;
}

/// <summary>'CPAL' 表：彩色字形调色板。</summary>
internal sealed class CpalTable
{
    readonly ReadOnlyMemory<byte> _data;
    readonly int _numPaletteEntries;
    readonly int _numPalettes;
    readonly int _numColorRecords;
    readonly int _colorRecordsOffset;

    CpalTable(ReadOnlyMemory<byte> data, int numPaletteEntries, int numPalettes, int numColorRecords, int colorRecordsOffset)
    {
        _data = data;
        _numPaletteEntries = numPaletteEntries;
        _numPalettes = numPalettes;
        _numColorRecords = numColorRecords;
        _colorRecordsOffset = colorRecordsOffset;
    }

    public int PaletteCount => _numPalettes;
    public int PaletteEntryCount => _numPaletteEntries;

    public static CpalTable? TryParse(ReadOnlyMemory<byte> data)
    {
        var s = data.Span;
        if (s.Length < 12) return null;
        int version = ColrBytes.U16(s, 0);
        if (version > 1) return null;
        int numPaletteEntries = ColrBytes.U16(s, 2);
        int numPalettes = ColrBytes.U16(s, 4);
        int numColorRecords = ColrBytes.U16(s, 6);
        uint colorRecordsOffset = ColrBytes.U32(s, 8);
        if (!ColrBytes.In(s, 12, (long)numPalettes * 2)) return null;
        if (!ColrBytes.In(s, colorRecordsOffset, (long)numColorRecords * 4)) return null;
        return new CpalTable(data, numPaletteEntries, numPalettes, numColorRecords, (int)colorRecordsOffset);
    }

    public bool TryGetColor(int paletteIndex, int entryIndex, out Color color)
    {
        color = default;
        if ((uint)paletteIndex >= (uint)_numPalettes || (uint)entryIndex >= (uint)_numPaletteEntries) return false;
        var s = _data.Span;
        int firstRecord = ColrBytes.U16(s, 12 + paletteIndex * 2);
        int recIdx = firstRecord + entryIndex;
        if ((uint)recIdx >= (uint)_numColorRecords) return false;
        int p = _colorRecordsOffset + recIdx * 4;
        byte b = s[p], g = s[p + 1], r = s[p + 2], a = s[p + 3];
        color = Color.FromRgba(r, g, b, a);
        return true;
    }
}

/// <summary>颜色线的延伸方式（规范 Extend 枚举）。</summary>
internal enum ColrExtend : byte { Pad = 0, Repeat = 1, Reflect = 2 }

/// <summary>PaintComposite 的合成模式（规范 CompositeMode 枚举，数值与表中一致）。</summary>
internal enum ColrCompositeMode : byte
{
    Clear = 0, Src, Dest, SrcOver, DestOver, SrcIn, DestIn, SrcOut, DestOut, SrcAtop, DestAtop, Xor, Plus,
    Screen, Overlay, Darken, Lighten, ColorDodge, ColorBurn, HardLight, SoftLight, Difference, Exclusion, Multiply,
    HslHue, HslSaturation, HslColor, HslLuminosity,
}

/// <summary>一个色标：位置、CPAL 调色板索引（0xFFFF = 前景色）与 alpha（已钳制到 [0, 1]）。</summary>
internal readonly struct ColrColorStop
{
    public ColrColorStop(float offset, ushort paletteIndex, float alpha)
    {
        Offset = offset;
        PaletteIndex = paletteIndex;
        Alpha = alpha;
    }

    public float Offset { get; }
    public ushort PaletteIndex { get; }
    public float Alpha { get; }
}

/// <summary>颜色线：延伸方式与按位置稳定排序后的色标。</summary>
internal sealed class ColrColorLine
{
    public ColrColorLine(ColrExtend extend, ColrColorStop[] stops)
    {
        Extend = extend;
        Stops = stops;
    }

    public ColrExtend Extend { get; }
    public ColrColorStop[] Stops { get; }
}

/// <summary>COLR v1 绘制图的节点。<see cref="Format"/> 为表中的原始格式号（1–32）。</summary>
internal abstract class ColrPaint
{
    protected ColrPaint(byte format) => Format = format;
    public byte Format { get; }
}

/// <summary>格式 1：按自下而上的顺序 SrcOver 叠放的图层（无效的图层已剔除）。</summary>
internal sealed class ColrPaintLayers : ColrPaint
{
    public ColrPaintLayers(ColrPaint[] layers) : base(1) => Layers = layers;
    public ColrPaint[] Layers { get; }
}

/// <summary>格式 2 / 3：纯色。</summary>
internal sealed class ColrPaintSolid : ColrPaint
{
    public ColrPaintSolid(byte format, ushort paletteIndex, float alpha) : base(format)
    {
        PaletteIndex = paletteIndex;
        Alpha = alpha;
    }

    public ushort PaletteIndex { get; }
    public float Alpha { get; }
}

/// <summary>格式 4 / 5：线性渐变（p₀ → p₁，p₀p₂ 决定等色线方向）。坐标为设计单位、y 向上。</summary>
internal sealed class ColrPaintLinearGradient : ColrPaint
{
    public ColrPaintLinearGradient(byte format, ColrColorLine line, Vector2 p0, Vector2 p1, Vector2 p2) : base(format)
    {
        ColorLine = line;
        P0 = p0;
        P1 = p1;
        P2 = p2;
    }

    public ColrColorLine ColorLine { get; }
    public Vector2 P0 { get; }
    public Vector2 P1 { get; }
    public Vector2 P2 { get; }
}

/// <summary>格式 6 / 7：两圆锥形径向渐变。</summary>
internal sealed class ColrPaintRadialGradient : ColrPaint
{
    public ColrPaintRadialGradient(byte format, ColrColorLine line, Vector2 c0, float r0, Vector2 c1, float r1) : base(format)
    {
        ColorLine = line;
        C0 = c0;
        R0 = r0;
        C1 = c1;
        R1 = r1;
    }

    public ColrColorLine ColorLine { get; }
    public Vector2 C0 { get; }
    public float R0 { get; }
    public Vector2 C1 { get; }
    public float R1 { get; }
}

/// <summary>格式 8 / 9：扫掠（锥形）渐变；角度为逆时针度数，已去掉表中的 +1.0 偏置。</summary>
internal sealed class ColrPaintSweepGradient : ColrPaint
{
    public ColrPaintSweepGradient(byte format, ColrColorLine line, Vector2 center, float startAngle, float endAngle) : base(format)
    {
        ColorLine = line;
        Center = center;
        StartAngle = startAngle;
        EndAngle = endAngle;
    }

    public ColrColorLine ColorLine { get; }
    public Vector2 Center { get; }
    public float StartAngle { get; }
    public float EndAngle { get; }
}

/// <summary>格式 10：以字形轮廓为裁剪区绘制子图。</summary>
internal sealed class ColrPaintGlyph : ColrPaint
{
    public ColrPaintGlyph(ushort glyphId, ColrPaint child) : base(10)
    {
        GlyphId = glyphId;
        Child = child;
    }

    public ushort GlyphId { get; }
    public ColrPaint Child { get; }
}

/// <summary>格式 11：复用另一个 v1 彩色字形；<see cref="ClipBox"/> 是被引用字形的裁剪框（若有）。</summary>
internal sealed class ColrPaintColrGlyph : ColrPaint
{
    public ColrPaintColrGlyph(ushort glyphId, ColrPaint child, ColrClipBox? clipBox) : base(11)
    {
        GlyphId = glyphId;
        Child = child;
        ClipBox = clipBox;
    }

    public ushort GlyphId { get; }
    public ColrPaint Child { get; }
    public ColrClipBox? ClipBox { get; }
}

/// <summary>
/// 格式 12–31：仿射变换（Transform / Translate / Scale* / Rotate* / Skew*，含绕中心的变体），统一换算成矩阵。
/// <see cref="Matrix"/> 按 System.Numerics 的行向量约定：子图坐标 p 在父坐标系中为 <c>Vector2.Transform(p, Matrix)</c>。
/// </summary>
internal sealed class ColrPaintTransform : ColrPaint
{
    public ColrPaintTransform(byte format, Matrix3x2 matrix, ColrPaint child) : base(format)
    {
        Matrix = matrix;
        Child = child;
    }

    public Matrix3x2 Matrix { get; }
    public ColrPaint Child { get; }
}

/// <summary>格式 32：源与背景分别渲染后按 <see cref="Mode"/> 合成。缺失（无效）的一侧视为全透明。</summary>
internal sealed class ColrPaintComposite : ColrPaint
{
    public ColrPaintComposite(ColrCompositeMode mode, ColrPaint? source, ColrPaint? backdrop) : base(32)
    {
        Mode = mode;
        Source = source;
        Backdrop = backdrop;
    }

    public ColrCompositeMode Mode { get; }
    public ColrPaint? Source { get; }
    public ColrPaint? Backdrop { get; }
}

/// <summary>裁剪框（设计单位、y 向上）。</summary>
internal readonly struct ColrClipBox
{
    public ColrClipBox(float xMin, float yMin, float xMax, float yMax)
    {
        XMin = xMin;
        YMin = yMin;
        XMax = xMax;
        YMax = yMax;
    }

    public float XMin { get; }
    public float YMin { get; }
    public float XMax { get; }
    public float YMax { get; }
}

/// <summary>一个 COLR v1 彩色字形：根绘制表、裁剪框与解析统计。</summary>
internal sealed class ColrGlyph
{
    public ColrGlyph(ushort glyphId, ColrPaint root, ColrClipBox? clipBox, bool usesForeground, int nodeCount)
    {
        GlyphId = glyphId;
        Root = root;
        ClipBox = clipBox;
        UsesForeground = usesForeground;
        NodeCount = nodeCount;
    }

    public ushort GlyphId { get; }
    public ColrPaint Root { get; }
    public ColrClipBox? ClipBox { get; }

    /// <summary>图中是否引用了前景色（调色板索引 0xFFFF）；为 false 时渲染结果与文字颜色无关。</summary>
    public bool UsesForeground { get; }

    /// <summary>解码出的不同绘制表个数（共享的子图只计一次）。</summary>
    public int NodeCount { get; }

    /// <summary>
    /// 绘制图在 <paramref name="transform"/>（设计单位、y 向上 → 目标坐标）下的有界范围：PaintGlyph 取轮廓控制点包围盒，
    /// 图层与合成取并集；不在任何 PaintGlyph 之内的填充是无界的，<paramref name="bounded"/> 为 false（调用方改用字体包围盒）。
    /// 没有任何墨迹时返回 false。
    /// </summary>
    public bool TryGetPaintBounds(FontFace face, in FontVariation variation, in Matrix3x2 transform, out Rect bounds, out bool bounded)
    {
        var acc = new BoundsAccumulator(face, variation);
        acc.Visit(Root, transform, 0);
        bounds = acc.Any ? Rect.FromLTRB(acc.L, acc.T, acc.R, acc.B) : default;
        bounded = !acc.Unbounded;
        return acc.Any;
    }

    sealed class BoundsAccumulator
    {
        static readonly Matrix3x2 FlipY = Matrix3x2.CreateScale(1, -1);
        readonly FontFace _face;
        readonly FontVariation _variation;
        readonly PathBuilder _pb = new();
        int _steps;
        public float L = float.MaxValue, T = float.MaxValue, R = float.MinValue, B = float.MinValue;
        public bool Any, Unbounded;

        public BoundsAccumulator(FontFace face, in FontVariation variation)
        {
            _face = face;
            _variation = variation;
        }

        public void Visit(ColrPaint? paint, Matrix3x2 m, int depth)
        {
            if (paint is null || depth > ColrTable.MaxDepth || ++_steps > ColrTable.MaxRenderSteps) return;
            switch (paint)
            {
                case ColrPaintLayers layers:
                    foreach (var l in layers.Layers) Visit(l, m, depth + 1);
                    break;
                case ColrPaintGlyph g:
                    _pb.Clear();
                    if (_face.GetOutline(g.GlyphId, _variation, _pb, FlipY * m))
                    {
                        var path = _pb.ToPathShared();
                        if (!path.IsEmpty) Add(path.Bounds);
                    }
                    break;
                case ColrPaintColrGlyph cg:
                    if (cg.ClipBox is { } box) Add(new Rect(box.XMin, box.YMin, box.XMax - box.XMin, box.YMax - box.YMin).TransformBounds(m));
                    else Visit(cg.Child, m, depth + 1);
                    break;
                case ColrPaintTransform t:
                    Visit(t.Child, t.Matrix * m, depth + 1);
                    break;
                case ColrPaintComposite c:
                    Visit(c.Backdrop, m, depth + 1);
                    Visit(c.Source, m, depth + 1);
                    break;
                default:
                    Unbounded = true;   // 不受字形轮廓约束的填充
                    break;
            }
        }

        void Add(Rect r)
        {
            if (!(r.Width >= 0 && r.Height >= 0) || float.IsInfinity(r.Width) || float.IsInfinity(r.Height)) return;
            L = MathF.Min(L, r.Left); T = MathF.Min(T, r.Top);
            R = MathF.Max(R, r.Right); B = MathF.Max(B, r.Bottom);
            Any = true;
        }
    }
}

/// <summary>
/// 'COLR' 表：v0 的 BaseGlyphRecord / LayerRecord，以及 v1 的 BaseGlyphList、LayerList、ClipList 与绘制图（格式 1–32）。
/// 线程安全：解码后的 v1 字形按字形 ID 缓存。
/// </summary>
internal sealed class ColrTable
{
    /// <summary>绘制图最大嵌套深度（超出的子图被忽略）。</summary>
    public const int MaxDepth = 64;

    /// <summary>每个字形最多解码的不同绘制表个数（超出的子图被忽略）。</summary>
    public const int MaxNodes = 8192;

    /// <summary>渲染 / 求包围盒时每个字形最多访问的节点次数（共享子图会被重复访问，用来挡住指数级展开）。</summary>
    public const int MaxRenderSteps = 32768;

    readonly ReadOnlyMemory<byte> _data;
    readonly int _numBaseGlyphs, _baseGlyphsOffset, _layersOffset, _numLayers;          // v0
    readonly int _baseGlyphListOffset, _numBaseGlyphPaintRecords;                       // v1
    readonly int _layerListOffset, _numLayerPaints;
    readonly int _clipListOffset, _numClips;
    readonly object _lock = new();
    readonly Dictionary<ushort, ColrGlyph?> _v1Glyphs = new();

    ColrTable(ReadOnlyMemory<byte> data, int version, int numBaseGlyphs, int baseGlyphsOffset, int layersOffset, int numLayers,
        int baseGlyphListOffset, int numBaseGlyphPaintRecords, int layerListOffset, int numLayerPaints, int clipListOffset, int numClips)
    {
        _data = data;
        Version = version;
        _numBaseGlyphs = numBaseGlyphs;
        _baseGlyphsOffset = baseGlyphsOffset;
        _layersOffset = layersOffset;
        _numLayers = numLayers;
        _baseGlyphListOffset = baseGlyphListOffset;
        _numBaseGlyphPaintRecords = numBaseGlyphPaintRecords;
        _layerListOffset = layerListOffset;
        _numLayerPaints = numLayerPaints;
        _clipListOffset = clipListOffset;
        _numClips = numClips;
    }

    public int Version { get; }

    /// <summary>v0 BaseGlyphRecord 个数。</summary>
    public int V0GlyphCount => _numBaseGlyphs;

    /// <summary>v1 BaseGlyphPaintRecord 个数。</summary>
    public int V1GlyphCount => _numBaseGlyphPaintRecords;

    /// <summary>v1 LayerList 中的绘制表个数。</summary>
    public int V1LayerCount => _numLayerPaints;

    /// <summary>v1 ClipList 中的 Clip 记录个数。</summary>
    public int ClipCount => _numClips;

    /// <summary>解析表头。版本不是 0 / 1 或表头截断时返回 null；子表越界时只丢弃那一部分。</summary>
    public static ColrTable? TryParse(ReadOnlyMemory<byte> data)
    {
        var s = data.Span;
        if (s.Length < 14) return null;
        int version = ColrBytes.U16(s, 0);
        if (version > 1) return null;
        int numBaseGlyphs = ColrBytes.U16(s, 2);
        uint baseGlyphsOffset = ColrBytes.U32(s, 4);
        uint layersOffset = ColrBytes.U32(s, 8);
        int numLayers = ColrBytes.U16(s, 12);
        if (numBaseGlyphs == 0 || !ColrBytes.In(s, baseGlyphsOffset, (long)numBaseGlyphs * 6)) numBaseGlyphs = 0;
        if (numLayers == 0 || !ColrBytes.In(s, layersOffset, (long)numLayers * 4)) numLayers = 0;

        int bglOff = 0, bglCount = 0, llOff = 0, llCount = 0, clOff = 0, clCount = 0;
        if (version == 1 && s.Length >= 34)
        {
            uint bgl = ColrBytes.U32(s, 14);
            if (bgl != 0 && ColrBytes.In(s, bgl, 4))
            {
                uint n = ColrBytes.U32(s, (int)bgl);
                if (n <= ushort.MaxValue + 1 && ColrBytes.In(s, bgl + 4L, (long)n * 6)) { bglOff = (int)bgl; bglCount = (int)n; }
            }
            uint ll = ColrBytes.U32(s, 18);
            if (ll != 0 && ColrBytes.In(s, ll, 4))
            {
                uint n = ColrBytes.U32(s, (int)ll);
                if (n <= int.MaxValue / 4 && ColrBytes.In(s, ll + 4L, (long)n * 4)) { llOff = (int)ll; llCount = (int)n; }
            }
            uint cl = ColrBytes.U32(s, 22);
            if (cl != 0 && ColrBytes.In(s, cl, 5) && s[(int)cl] == 1)
            {
                uint n = ColrBytes.U32(s, (int)cl + 1);
                if (n <= ushort.MaxValue + 1 && ColrBytes.In(s, cl + 5L, (long)n * 7)) { clOff = (int)cl; clCount = (int)n; }
            }
        }
        return new ColrTable(data, version, numBaseGlyphs, (int)baseGlyphsOffset, (int)layersOffset, numLayers,
            bglOff, bglCount, llOff, llCount, clOff, clCount);
    }

    // ---------------------------------------------------------------- v0

    /// <summary>v0 分层字形的图层范围（LayerRecord 的起始索引与个数）。</summary>
    public bool TryGetV0LayerRange(ushort glyph, out int firstLayer, out int count)
    {
        firstLayer = count = 0;
        if (_numBaseGlyphs == 0) return false;
        var s = _data.Span;
        int lo = 0, hi = _numBaseGlyphs - 1;
        while (lo <= hi)
        {
            int mid = (int)(((uint)lo + (uint)hi) >> 1);
            int p = _baseGlyphsOffset + mid * 6;
            ushort gid = ColrBytes.U16(s, p);
            if (gid == glyph)
            {
                firstLayer = ColrBytes.U16(s, p + 2);
                count = ColrBytes.U16(s, p + 4);
                return count > 0 && (long)firstLayer + count <= _numLayers;
            }
            if (gid < glyph) lo = mid + 1;
            else hi = mid - 1;
        }
        return false;
    }

    /// <summary>读取第 <paramref name="index"/> 个 v0 LayerRecord（索引来自 <see cref="TryGetV0LayerRange"/>）。</summary>
    public void GetV0Layer(int index, out ushort glyphId, out ushort paletteIndex)
    {
        var s = _data.Span;
        int p = _layersOffset + index * 4;
        glyphId = ColrBytes.U16(s, p);
        paletteIndex = ColrBytes.U16(s, p + 2);
    }

    // ---------------------------------------------------------------- v1

    /// <summary>字形是否在 v1 BaseGlyphList 中（不解码绘制图）。</summary>
    public bool HasV1Glyph(ushort glyph) => TryFindBaseGlyphPaint(_data.Span, glyph, out _);

    /// <summary>字形是否是 v1 或 v0 彩色字形（v1 根绘制表无效时仍按 v0 判断）。</summary>
    public bool IsColorGlyph(ushort glyph) => GetV1Glyph(glyph) is not null || TryGetV0LayerRange(glyph, out _, out _);

    /// <summary>
    /// 解码字形的 v1 绘制图（缓存）。字形不在 BaseGlyphList 中、或根绘制表无效（越界、未知格式、成环）时返回 null，
    /// 调用方回退到 v0 / 位图 / 轮廓。
    /// </summary>
    public ColrGlyph? GetV1Glyph(ushort glyph)
    {
        if (_numBaseGlyphPaintRecords == 0) return null;
        lock (_lock)
        {
            if (_v1Glyphs.TryGetValue(glyph, out var cached)) return cached;
        }
        ColrGlyph? result = null;
        var s = _data.Span;
        if (TryFindBaseGlyphPaint(s, glyph, out int rootOffset))
        {
            var decoder = new Decoder(this);
            bool cut = false;
            var root = decoder.Decode(s, rootOffset, 0, ref cut);
            if (root is not null)
                result = new ColrGlyph(glyph, root, TryGetClipBox(glyph, out var box) ? box : null, decoder.UsesForeground, decoder.Nodes);
        }
        lock (_lock)
        {
            _v1Glyphs[glyph] = result;
        }
        return result;
    }

    /// <summary>v1 ClipList 中覆盖 <paramref name="glyph"/> 的裁剪框（Var 格式取默认值）。</summary>
    public bool TryGetClipBox(ushort glyph, out ColrClipBox box)
    {
        box = default;
        if (_numClips == 0) return false;
        var s = _data.Span;
        int lo = 0, hi = _numClips - 1;
        while (lo <= hi)
        {
            int mid = (int)(((uint)lo + (uint)hi) >> 1);
            int p = _clipListOffset + 5 + mid * 7;
            ushort start = ColrBytes.U16(s, p), end = ColrBytes.U16(s, p + 2);
            if (glyph < start) hi = mid - 1;
            else if (glyph > end) lo = mid + 1;
            else
            {
                int bp = _clipListOffset + ColrBytes.U24(s, p + 4);
                if (!ColrBytes.In(s, bp, 9)) return false;
                byte format = s[bp];
                if (format is not (1 or 2) || (format == 2 && !ColrBytes.In(s, bp, 13))) return false;
                float xMin = ColrBytes.I16(s, bp + 1), yMin = ColrBytes.I16(s, bp + 3);
                float xMax = ColrBytes.I16(s, bp + 5), yMax = ColrBytes.I16(s, bp + 7);
                if (!(xMax >= xMin && yMax >= yMin)) return false;
                box = new ColrClipBox(xMin, yMin, xMax, yMax);
                return true;
            }
        }
        return false;
    }

    bool TryFindBaseGlyphPaint(ReadOnlySpan<byte> s, ushort glyph, out int paintOffset)
    {
        paintOffset = 0;
        int lo = 0, hi = _numBaseGlyphPaintRecords - 1;
        while (lo <= hi)
        {
            int mid = (int)(((uint)lo + (uint)hi) >> 1);
            int p = _baseGlyphListOffset + 4 + mid * 6;
            ushort gid = ColrBytes.U16(s, p);
            if (gid == glyph)
            {
                long off = _baseGlyphListOffset + (long)ColrBytes.U32(s, p + 2);
                if (!ColrBytes.In(s, off, 1)) return false;
                paintOffset = (int)off;
                return true;
            }
            if (gid < glyph) lo = mid + 1;
            else hi = mid - 1;
        }
        return false;
    }

    bool TryGetLayerPaintOffset(ReadOnlySpan<byte> s, long index, out int paintOffset)
    {
        paintOffset = 0;
        if (index < 0 || index >= _numLayerPaints) return false;
        long off = _layerListOffset + (long)ColrBytes.U32(s, _layerListOffset + 4 + (int)index * 4);
        if (!ColrBytes.In(s, off, 1)) return false;
        paintOffset = (int)off;
        return true;
    }

    /// <summary>
    /// 一次字形解码：按偏移记忆已解码的绘制表（共享子图只解码一次，得到 DAG），沿当前路径检测环（规范的 paintIsAcyclic），
    /// 深度与节点总数有上限。路径上被截断（成环 / 过深 / 超出节点数）的子树依赖路径，不进入记忆表。
    /// </summary>
    sealed class Decoder
    {
        readonly ColrTable _table;
        readonly int[] _path = new int[MaxDepth];
        readonly Dictionary<int, ColrPaint?> _memo = new();
        public int Nodes;
        public bool UsesForeground;

        public Decoder(ColrTable table) => _table = table;

        public ColrPaint? Decode(ReadOnlySpan<byte> s, int offset, int depth, ref bool cut)
        {
            if (depth >= MaxDepth)
            {
                cut = true;
                return null;
            }
            if (!ColrBytes.In(s, offset, 1)) return null;
            for (int i = 0; i < depth; i++)
            {
                if (_path[i] == offset)
                {
                    cut = true;   // 成环：忽略这条边引用的子图
                    return null;
                }
            }
            if (_memo.TryGetValue(offset, out var memo)) return memo;
            if (++Nodes > MaxNodes)
            {
                cut = true;
                return null;
            }
            _path[depth] = offset;
            bool childCut = false;
            var paint = DecodeCore(s, offset, depth, ref childCut);
            if (childCut) cut = true;
            else _memo[offset] = paint;
            return paint;
        }

        ColrPaint? Child(ReadOnlySpan<byte> s, int parent, int offsetField, int depth, ref bool cut)
        {
            int rel = ColrBytes.U24(s, parent + offsetField);
            if (rel == 0) return null;   // NULL 偏移：没有子图
            return Decode(s, parent + rel, depth + 1, ref cut);
        }

        ColrPaint? DecodeCore(ReadOnlySpan<byte> s, int o, int depth, ref bool cut)
        {
            byte format = s[o];
            // Var* 格式是 3–31 之间的奇数（11 是 PaintColrGlyph，不是变体）；表尾多一个 uint32 varIndexBase
            bool isVar = format is >= 3 and <= 31 && (format & 1) != 0 && format != 11;
            int varExtra = isVar ? 4 : 0;
            switch (format)
            {
                case 1:   // PaintColrLayers
                {
                    if (!ColrBytes.In(s, o, 6)) return null;
                    int count = s[o + 1];
                    uint first = ColrBytes.U32(s, o + 2);
                    var list = new List<ColrPaint>(count);
                    for (int i = 0; i < count; i++)
                    {
                        if (!_table.TryGetLayerPaintOffset(s, (long)first + i, out int lo)) continue;
                        var child = Decode(s, lo, depth + 1, ref cut);
                        if (child is not null) list.Add(child);
                    }
                    return new ColrPaintLayers(list.ToArray());
                }
                case 2:
                case 3:   // PaintSolid / PaintVarSolid
                {
                    if (!ColrBytes.In(s, o, 5 + varExtra)) return null;
                    ushort pal = ColrBytes.U16(s, o + 1);
                    if (pal == 0xFFFF) UsesForeground = true;
                    return new ColrPaintSolid(format, pal, Alpha(ColrBytes.F2Dot14(s, o + 3)));
                }
                case 4:
                case 5:   // PaintLinearGradient / PaintVarLinearGradient
                {
                    if (!ColrBytes.In(s, o, 16 + varExtra)) return null;
                    var line = ColorLine(s, o + ColrBytes.U24(s, o + 1), isVar);
                    if (line is null) return null;
                    return new ColrPaintLinearGradient(format, line,
                        new Vector2(ColrBytes.I16(s, o + 4), ColrBytes.I16(s, o + 6)),
                        new Vector2(ColrBytes.I16(s, o + 8), ColrBytes.I16(s, o + 10)),
                        new Vector2(ColrBytes.I16(s, o + 12), ColrBytes.I16(s, o + 14)));
                }
                case 6:
                case 7:   // PaintRadialGradient / PaintVarRadialGradient
                {
                    if (!ColrBytes.In(s, o, 16 + varExtra)) return null;
                    var line = ColorLine(s, o + ColrBytes.U24(s, o + 1), isVar);
                    if (line is null) return null;
                    return new ColrPaintRadialGradient(format, line,
                        new Vector2(ColrBytes.I16(s, o + 4), ColrBytes.I16(s, o + 6)), ColrBytes.U16(s, o + 8),
                        new Vector2(ColrBytes.I16(s, o + 10), ColrBytes.I16(s, o + 12)), ColrBytes.U16(s, o + 14));
                }
                case 8:
                case 9:   // PaintSweepGradient / PaintVarSweepGradient（角度偏置 +1.0，每 1.0 为 180°）
                {
                    if (!ColrBytes.In(s, o, 12 + varExtra)) return null;
                    var line = ColorLine(s, o + ColrBytes.U24(s, o + 1), isVar);
                    if (line is null) return null;
                    return new ColrPaintSweepGradient(format, line,
                        new Vector2(ColrBytes.I16(s, o + 4), ColrBytes.I16(s, o + 6)),
                        (ColrBytes.F2Dot14(s, o + 8) + 1f) * 180f,
                        (ColrBytes.F2Dot14(s, o + 10) + 1f) * 180f);
                }
                case 10:  // PaintGlyph
                {
                    if (!ColrBytes.In(s, o, 6)) return null;
                    var child = Child(s, o, 1, depth, ref cut);
                    return child is null ? null : new ColrPaintGlyph(ColrBytes.U16(s, o + 4), child);
                }
                case 11:  // PaintColrGlyph
                {
                    if (!ColrBytes.In(s, o, 3)) return null;
                    ushort gid = ColrBytes.U16(s, o + 1);
                    if (!_table.TryFindBaseGlyphPaint(s, gid, out int root)) return null;
                    var child = Decode(s, root, depth + 1, ref cut);
                    if (child is null) return null;
                    return new ColrPaintColrGlyph(gid, child, _table.TryGetClipBox(gid, out var box) ? box : null);
                }
                case 12:
                case 13:  // PaintTransform / PaintVarTransform
                {
                    if (!ColrBytes.In(s, o, 7)) return null;
                    int t = o + ColrBytes.U24(s, o + 4);
                    if (!ColrBytes.In(s, t, 24 + varExtra)) return null;
                    var m = new Matrix3x2(
                        ColrBytes.Fixed(s, t), ColrBytes.Fixed(s, t + 4),        // xx, yx
                        ColrBytes.Fixed(s, t + 8), ColrBytes.Fixed(s, t + 12),   // xy, yy
                        ColrBytes.Fixed(s, t + 16), ColrBytes.Fixed(s, t + 20)); // dx, dy
                    return Transformed(s, o, format, m, depth, ref cut);
                }
                case 14:
                case 15:  // PaintTranslate
                    if (!ColrBytes.In(s, o, 8 + varExtra)) return null;
                    return Transformed(s, o, format, Matrix3x2.CreateTranslation(ColrBytes.I16(s, o + 4), ColrBytes.I16(s, o + 6)), depth, ref cut);
                case 16:
                case 17:  // PaintScale
                    if (!ColrBytes.In(s, o, 8 + varExtra)) return null;
                    return Transformed(s, o, format, Matrix3x2.CreateScale(ColrBytes.F2Dot14(s, o + 4), ColrBytes.F2Dot14(s, o + 6)), depth, ref cut);
                case 18:
                case 19:  // PaintScaleAroundCenter
                    if (!ColrBytes.In(s, o, 12 + varExtra)) return null;
                    return Transformed(s, o, format, AroundCenter(
                        Matrix3x2.CreateScale(ColrBytes.F2Dot14(s, o + 4), ColrBytes.F2Dot14(s, o + 6)),
                        ColrBytes.I16(s, o + 8), ColrBytes.I16(s, o + 10)), depth, ref cut);
                case 20:
                case 21:  // PaintScaleUniform
                {
                    if (!ColrBytes.In(s, o, 6 + varExtra)) return null;
                    float k = ColrBytes.F2Dot14(s, o + 4);
                    return Transformed(s, o, format, Matrix3x2.CreateScale(k, k), depth, ref cut);
                }
                case 22:
                case 23:  // PaintScaleUniformAroundCenter
                {
                    if (!ColrBytes.In(s, o, 10 + varExtra)) return null;
                    float k = ColrBytes.F2Dot14(s, o + 4);
                    return Transformed(s, o, format, AroundCenter(Matrix3x2.CreateScale(k, k), ColrBytes.I16(s, o + 6), ColrBytes.I16(s, o + 8)), depth, ref cut);
                }
                case 24:
                case 25:  // PaintRotate（逆时针，每 1.0 为 180°，无偏置）
                    if (!ColrBytes.In(s, o, 6 + varExtra)) return null;
                    return Transformed(s, o, format, Rotation(ColrBytes.F2Dot14(s, o + 4)), depth, ref cut);
                case 26:
                case 27:  // PaintRotateAroundCenter
                    if (!ColrBytes.In(s, o, 10 + varExtra)) return null;
                    return Transformed(s, o, format, AroundCenter(Rotation(ColrBytes.F2Dot14(s, o + 4)), ColrBytes.I16(s, o + 6), ColrBytes.I16(s, o + 8)), depth, ref cut);
                case 28:
                case 29:  // PaintSkew
                    if (!ColrBytes.In(s, o, 8 + varExtra)) return null;
                    return Transformed(s, o, format, Skew(ColrBytes.F2Dot14(s, o + 4), ColrBytes.F2Dot14(s, o + 6)), depth, ref cut);
                case 30:
                case 31:  // PaintSkewAroundCenter
                    if (!ColrBytes.In(s, o, 12 + varExtra)) return null;
                    return Transformed(s, o, format, AroundCenter(Skew(ColrBytes.F2Dot14(s, o + 4), ColrBytes.F2Dot14(s, o + 6)),
                        ColrBytes.I16(s, o + 8), ColrBytes.I16(s, o + 10)), depth, ref cut);
                case 32:  // PaintComposite
                {
                    if (!ColrBytes.In(s, o, 8)) return null;
                    byte mode = s[o + 4];
                    var source = Child(s, o, 1, depth, ref cut);
                    var backdrop = Child(s, o, 5, depth, ref cut);
                    // 未知的模式按规范使用 COMPOSITE_CLEAR
                    return new ColrPaintComposite(mode <= (byte)ColrCompositeMode.HslLuminosity ? (ColrCompositeMode)mode : ColrCompositeMode.Clear, source, backdrop);
                }
                default:
                    return null;
            }
        }

        ColrPaint? Transformed(ReadOnlySpan<byte> s, int o, byte format, Matrix3x2 m, int depth, ref bool cut)
        {
            var child = Child(s, o, 1, depth, ref cut);
            if (child is null) return null;
            if (!IsFinite(m)) return null;
            return new ColrPaintTransform(format, m, child);
        }

        static bool IsFinite(in Matrix3x2 m) =>
            float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M31) && float.IsFinite(m.M32);

        static Matrix3x2 AroundCenter(Matrix3x2 m, float cx, float cy) =>
            Matrix3x2.CreateTranslation(-cx, -cy) * m * Matrix3x2.CreateTranslation(cx, cy);

        static Matrix3x2 Rotation(float halfTurns)
        {
            double a = halfTurns * Math.PI;
            float c = (float)Math.Cos(a), sn = (float)Math.Sin(a);
            return new Matrix3x2(c, sn, -sn, c, 0, 0);   // xx = cos, yx = sin, xy = −sin, yy = cos
        }

        static Matrix3x2 Skew(float xHalfTurns, float yHalfTurns) =>
            // 规范：xx = yy = 1，yx = tan(ψ)，xy = −tan(φ)
            new(1, (float)Math.Tan(yHalfTurns * Math.PI), -(float)Math.Tan(xHalfTurns * Math.PI), 1, 0, 0);

        static float Alpha(float a) => a <= 0 ? 0 : a >= 1 ? 1 : a;

        ColrColorLine? ColorLine(ReadOnlySpan<byte> s, int o, bool isVar)
        {
            if (!ColrBytes.In(s, o, 3)) return null;
            byte extendRaw = s[o];
            var extend = extendRaw <= 2 ? (ColrExtend)extendRaw : ColrExtend.Pad;   // 未知值按规范用 PAD
            int count = ColrBytes.U16(s, o + 1);
            int stride = isVar ? 10 : 6;
            if (!ColrBytes.In(s, o + 3, (long)count * stride)) return null;
            var stops = new ColrColorStop[count];
            for (int i = 0; i < count; i++)
            {
                int p = o + 3 + i * stride;
                ushort pal = ColrBytes.U16(s, p + 2);
                if (pal == 0xFFFF) UsesForeground = true;
                stops[i] = new ColrColorStop(ColrBytes.F2Dot14(s, p), pal, Alpha(ColrBytes.F2Dot14(s, p + 4)));
            }
            // 按位置稳定排序（插入排序；同一位置保持表中顺序，供「第一个用于下方、最后一个用于上方」的规则使用）
            for (int i = 1; i < stops.Length; i++)
            {
                var x = stops[i];
                int j = i - 1;
                while (j >= 0 && stops[j].Offset > x.Offset)
                {
                    stops[j + 1] = stops[j];
                    j--;
                }
                stops[j + 1] = x;
            }
            return new ColrColorLine(extend, stops);
        }
    }
}
