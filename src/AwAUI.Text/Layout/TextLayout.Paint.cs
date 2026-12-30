using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;

namespace AwAUI.Text;

public sealed partial class TextLayout
{
    /// <summary>Conservative horizontal range for recoloring a single plain run, without shaping or recording it again.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public bool TryGetRecolorBounds(ReadOnlySpan<char> text, out Rect bounds)
    {
        bounds = default;
        if (_lines.Count != 1 || _frags.Count != 1 || _styles.Length != 1 || _rich is not null
            || !text.SequenceEqual(SourceSpan)) return false;
        if (_paintData is { } data)
        {
            if (data.ActiveRuns.Length != 1 || data.Under.Length != 0 || data.Through.Length != 0 || data.Shadows.Length != 0) return false;
            ref readonly var op = ref data.ActiveRuns[0];
            bounds = op.Run.Bounds.Offset(op.X, op.Y);
        }
        else
        {
            // PaintDirect bypasses the cached run. Use the same glyph positions and font extents.
            ref readonly var line = ref _lines[0];
            ref readonly var frag = ref _frags[0];
            var info = _styles[0];
            if (_directGlyphs is null || frag.Item != 0 || frag.Edge != 0 || (frag.Level & 1) != 0 || line.JustifyExtra != 0
                || !_items[0].Variation.IsDefault || info.Style.Decoration != TextDecorationLine.None || info.Style.Shadows is { Count: > 0 }
                || frag.UnitEnd - frag.UnitStart is <= 0 or > 256 || _items[0].Face is not { } face) return false;
            float last = 0;
            for (int i = frag.UnitStart; i < frag.UnitEnd - 1; i++)
            {
                if (_units[i].Advance < 0) return false;
                last += _units[i].Advance;
            }
            bounds = GlyphRun.ComputeHorizontalBounds(face, info.Size, _items[0].Synthetic, 0, last).Offset(line.X + frag.X, 0);
        }
        return bounds.IsFinite && bounds.Width > 0;
    }

    readonly struct GlyphRunOp
    {
        public GlyphRunOp(GlyphRun run, float x, float y, Paint paint, int seg = 0,
            int unitStart = -1, int unitEnd = -1, float localX = 0f, bool rtl = false,
            float clipLeft = float.NegativeInfinity, float clipRight = float.PositiveInfinity)
        {
            ClipLeft = clipLeft;
            ClipRight = clipRight;
            Run = run;
            X = x;
            Y = y;
            Paint = paint;
            Seg = seg;
            UnitStart = unitStart;
            UnitEnd = unitEnd;
            LocalX = localX;
            Rtl = rtl;
        }

        /// <summary>所在的绘制段（按断点切开时，见 <see cref="SegmentOf"/>；不切开时为 0）。</summary>
        public int Seg { get; }

        /// <summary>绘制的水平范围（相对布局原点）：断点切开了连字时，每一段只画字形落在自己单元内的部分。通常不限（±∞）。</summary>
        public float ClipLeft { get; }
        public float ClipRight { get; }

        public GlyphRunOp WithShadow(float dx, float dy, Paint paint) =>
            new(Run, X + dx, Y + dy, paint, Seg, clipLeft: ClipLeft + dx, clipRight: ClipRight + dx);

        public void Draw(DrawingContext dc, Point origin, Paint paint)
        {
            var at = new Point(origin.X + X, origin.Y + Y);
            if (float.IsInfinity(ClipLeft) && float.IsInfinity(ClipRight))
            {
                dc.DrawGlyphRun(Run, at, paint);
                return;
            }
            var bounds = Run.Bounds.Offset(at.X, at.Y);
            float left = Math.Max(bounds.Left, origin.X + ClipLeft), right = Math.Min(bounds.Right, origin.X + ClipRight);
            if (!(right > left)) return;
            dc.Save();
            // 不抗锯齿：相邻两段恰好划分像素，拼起来与整体绘制相同，没有接缝
            dc.ClipRect(Rect.FromLTRB(left, bounds.Top, right, bounds.Bottom), antiAlias: false);
            dc.DrawGlyphRun(Run, at, paint);
            dc.Restore();
        }

        public GlyphRun Run { get; }
        public float X { get; }
        public float Y { get; }
        public Paint Paint { get; }
        public int UnitStart { get; }
        public int UnitEnd { get; }
        public float LocalX { get; }
        public bool Rtl { get; }

        public bool MatchesReuse(int unitStart, int unitEnd, float localX, bool rtl) =>
            UnitStart == unitStart && UnitEnd == unitEnd && Rtl == rtl && LocalX.Equals(localX);
    }

    readonly struct DecorationOp
    {
        public DecorationOp(Rect rect, VectorPath? wave, float thickness, Paint paint, float dx = 0, float dy = 0, int seg = 0)
        {
            Rect = rect;
            Wave = wave;
            Thickness = thickness;
            Paint = paint;
            Dx = dx;
            Dy = dy;
            Seg = seg;
        }

        /// <summary>所在的绘制段。</summary>
        public int Seg { get; }

        /// <summary>绘制时的平移（阴影层；<see cref="Rect"/> 与 <see cref="Wave"/> 不含它）。</summary>
        public float Dx { get; }
        public float Dy { get; }

        public DecorationOp WithShadow(float dx, float dy, Paint paint) => new(Rect, Wave, Thickness, paint, Dx + dx, Dy + dy, Seg);

        public DecorationOp WithSeg(int seg) => new(Rect, Wave, Thickness, Paint, Dx, Dy, seg);

        public Rect Rect { get; }
        /// <summary>波浪线（坐标相对布局原点）；为 null 时填充 <see cref="Rect"/>。</summary>
        public VectorPath? Wave { get; }
        public float Thickness { get; }
        public Paint Paint { get; }
    }

    sealed class PaintData
    {
        public GlyphRunOp[] Runs = Array.Empty<GlyphRunOp>();
        // A mutable tail can change the run count without replacing the entire backing array.
        public int RunCount = -1;
        public ReadOnlySpan<GlyphRunOp> ActiveRuns => RunCount < 0 ? Runs : Runs.AsSpan(0, RunCount);
        /// <summary>下划线与上划线：在文字之前绘制。</summary>
        public DecorationOp[] Under = Array.Empty<DecorationOp>();
        /// <summary>删除线：在文字之后绘制。</summary>
        public DecorationOp[] Through = Array.Empty<DecorationOp>();
        /// <summary>阴影层（text-shadow）：在一切之前按顺序绘制（已按「最后一项在最下」排好）。</summary>
        public ShadowOp[] Shadows = Array.Empty<ShadowOp>();
    }

    // A width change often moves a word back to an earlier break. Cache immutable glyph
    // geometry only. The caller still derives positions, colors and decoration on each
    // reflow. Limit both the number of retained lines and the total number of glyphs.
    sealed class ReflowCache(int units)
    {
        const int Ways = 4;
        readonly (int Start, int End, GlyphRun? Run)[] _entries =
            new (int, int, GlyphRun?)[Ways * Math.Clamp((units + 15) / 16, 8, 32)];
        readonly int _budget = Math.Min(8192, units * 16);
        int _glyphs;
        PaintData? _scratch;

        int Bucket(int start, int end)
        {
            uint hash = unchecked((uint)(start * 397 ^ end) * 2654435769u);
            return (int)(((ulong)hash * (uint)(_entries.Length / Ways)) >> 32) * Ways;
        }

        public void Remember(PaintData data)
        {
            _scratch = data;
            foreach (ref readonly var op in data.ActiveRuns)
            {
                if (op.Rtl || op.LocalX != 0 || op.UnitStart < 0 || op.Run.Count > 256) continue;
                int start = op.UnitStart, end = op.UnitEnd;
                int bucket = Bucket(start, end);
                int index = bucket;
                while (index < bucket + Ways && _entries[index].Run is not null
                    && (_entries[index].Start != start || _entries[index].End != end)) index++;
                if (index == bucket + Ways) index = bucket;
                ref var entry = ref _entries[index];
                int count = _glyphs - (entry.Run?.Count ?? 0) + op.Run.Count;
                if (count > _budget) continue;
                entry = (start, end, op.Run);
                _glyphs = count;
            }
        }

        public GlyphRun? Find(int start, int end)
        {
            int bucket = Bucket(start, end);
            for (int i = bucket; i < bucket + Ways; i++)
            {
                ref var entry = ref _entries[i];
                if (entry.Start == start && entry.End == end) return entry.Run;
            }
            return null;
        }

        // The operation array is private to this layout. Display lists reference only
        // the GlyphRuns, which are never overwritten. Do this after all reuse lookups.
        public PaintData? Reuse(List<GlyphRunOp> runs)
        {
            var data = _scratch;
            _scratch = null;
            if (data is null || runs.Count > 32) return null;
            int oldCount = data.ActiveRuns.Length;
            if (data.Runs.Length < runs.Count) data.Runs = new GlyphRunOp[Math.Max(8, runs.Count)];
            else if (oldCount > runs.Count) Array.Clear(data.Runs, runs.Count, oldCount - runs.Count);
            runs.CopyTo(data.Runs);
            data.RunCount = runs.Count;
            return data;
        }
    }

    /// <summary>阴影层中的一项：字形串（<see cref="Run"/> 非空）或装饰线。</summary>
    readonly struct ShadowOp
    {
        public ShadowOp(GlyphRunOp run)
        {
            Run = run;
            Decoration = default;
            IsRun = true;
        }

        public ShadowOp(DecorationOp decoration)
        {
            Run = default;
            Decoration = decoration;
            IsRun = false;
        }

        public GlyphRunOp Run { get; }
        public DecorationOp Decoration { get; }
        public bool IsRun { get; }

        public int Seg => IsRun ? Run.Seg : Decoration.Seg;
    }

    /// <summary>
    /// 绘制：每行的每个 run（同一样式与字型的视觉连续片段）录制一次 <see cref="DrawingContext.DrawGlyphRun"/>；
    /// 下划线与上划线在文字之前、删除线在文字之后以矩形绘制（位置与粗细取自字体的 post / OS/2 度量）。
    /// 字形串在第一次绘制时创建并缓存到下一次 <see cref="Layout"/>。占位盒不绘制（由调用方在 <see cref="GetPlaceholderRect"/> 处绘制）。
    /// </summary>
    /// <param name="colorOverride">Replaces the glyph colour of every run (selection text colour); decorations keep theirs.</param>
    public void Paint(DrawingContext dc, Point origin, Paint? colorOverride = null)
    {
        if (dc is null) throw new ArgumentNullException(nameof(dc));
        EnsureLayout();
        var data = _paintData ??= BuildPaintData(null);
        PaintOps(dc, origin, data, default, 0, colorOverride);
    }

    /// <summary>
    /// 根空间直出绘制快路径：当调用方处于 2 的幂次缩放且无外部平移/变换时，单 run 无装饰无阴影文本直接以
    /// <c>origin + r</c> 录制单条 <see cref="DrawingContext.DrawGlyphRun"/>（IEEE-754 逐位等价），省去每段 3 条
    /// <c>Save / Translate / Restore</c> 命令与渲染端状态栈开销；其余情形自动回退到 <see cref="PaintOps"/>。
    /// </summary>
    public void PaintDirect(DrawingContext dc, Point origin, Paint? colorOverride = null)
    {
        if (dc is null) throw new ArgumentNullException(nameof(dc));
        EnsureLayout();
        // 高频单行安全 ASCII 零堆分配内联直出路径：跳过 BuildPaintData / Point[] / GlyphRun 分配与资源表哈希，
        // 直接将水平 X 偏移与字形 ID 内联写入 DisplayList（DrawOp.DrawGlyphRunInline），并与 _directGlyphs 复用完美配合。
        if (_paintData is null && _directGlyphs is { } dg && _lines.Count == 1 && _frags.Count == 1)
        {
            ref readonly var l0 = ref _lines[0];
            ref readonly var f0 = ref _frags[0];
            if (f0.Item == 0 && f0.Edge == 0 && (f0.Level & 1) == 0 && l0.JustifyExtra == 0)
            {
                var info0 = _styles[0];
                if (info0.Style.Decoration == TextDecorationLine.None
                    && (info0.Style.Shadows is null || info0.Style.Shadows.Count == 0))
                {
                    int uStart = f0.UnitStart;
                    int count = f0.UnitEnd - uStart;
                    if (count == 0) return;
                    if (count > 0 && count <= 256 && info0.Size > 0 && _items[0].Face is { } face)
                    {
                        Span<float> xs = stackalloc float[count];
                        Span<ushort> packedGlyphs = _directGlyphsHasSkipped ? stackalloc ushort[count] : default;
                        float px = 0f;
                        float lastX = 0f;
                        int emitted = 0;
                        if (!_directGlyphsHasSkipped)
                        {
                            for (int i = 0; i < count; i++)
                            {
                                lastX = px;
                                xs[i] = px;
                                px += _units[uStart + i].Advance;
                            }
                            emitted = count;
                        }
                        else
                        {
                            for (int i = 0; i < count; i++)
                            {
                                ref readonly var u = ref _units[uStart + i];
                                if (u.GlyphCount > 0)
                                {
                                    packedGlyphs[emitted] = dg[uStart + i];
                                    lastX = px;
                                    xs[emitted] = px;
                                    emitted++;
                                }
                                px += u.Advance;
                            }
                            if (emitted == 0) return;
                        }
                        var synth = _items[0].Synthetic;
                        var localBounds = GlyphRun.ComputeHorizontalBounds(face, info0.Size, synth, 0f, lastX);
                        float baseY = l0.Baseline - TextStyle.Sanitize(info0.Style.BaselineShift, -TextStyle.MaxFontSize, TextStyle.MaxFontSize);
                        dc.DrawHorizontalGlyphRun(
                            face,
                            info0.Size,
                            _directGlyphsHasSkipped ? packedGlyphs.Slice(0, emitted) : dg.AsSpan(uStart, count),
                            xs.Slice(0, emitted),
                            localBounds,
                            new Point(origin.X + l0.X + f0.X, origin.Y + baseY),
                            colorOverride ?? info0.Paint,
                            synth,
                            _items[0].Variation);
                        return;
                    }
                }
            }
        }
        var data = _paintData ??= BuildPaintData(null);
        if (data.ActiveRuns.Length == 1 && data.Under.Length == 0 && data.Through.Length == 0 && data.Shadows.Length == 0)
        {
            ref readonly var r = ref data.ActiveRuns[0];
            dc.DrawGlyphRun(r.Run, new Point(origin.X + r.X, origin.Y + r.Y), colorOverride ?? r.Paint);
            return;
        }
        PaintOps(dc, origin, data, default, 0, colorOverride);
    }

    /// <summary>
    /// 只绘制段落的一部分：按文本偏移 <paramref name="breaks"/>（严格递增）把字形串、装饰线与阴影切开，使任何一条绘制命令都不跨越断点，
    /// 再只绘制「所在段的标签 <c>labels[段号]</c> 等于 <paramref name="label"/>」的命令（段号 = 不大于命令起点的断点个数，
    /// 共 <c>breaks.Length + 1</c> 段）。各段的字形位置与整体绘制时完全相同，所以把各个标签分别绘制一次，结果与 <see cref="Paint(DrawingContext, Point, Paint?)"/>
    /// 只在命令的先后上不同（行内元素的 opacity / filter 等需要把属于它的文字单独成组绘制）。切开的结果按断点数组的引用缓存到下一次 <see cref="Layout"/>。
    /// 断点落在字素簇内部时按字素簇的起点归段；断点切开连字时，连字在相关的每一段中各画一次，按各段单元的水平范围裁剪。
    /// </summary>
    public void Paint(DrawingContext dc, Point origin, int[] breaks, ReadOnlySpan<int> labels, int label, Paint? colorOverride = null)
    {
        if (dc is null) throw new ArgumentNullException(nameof(dc));
        if (breaks is null) throw new ArgumentNullException(nameof(breaks));
        if (labels.Length < breaks.Length + 1) throw new ArgumentException("Expected one label per segment.", nameof(labels));
        EnsureLayout();
        var ex = Extras;
        if (!ReferenceEquals(ex.SegmentBreaks, breaks) || ex.SegmentPaintData is null)
        {
            ex.SegmentPaintData = BuildPaintData(breaks);
            ex.SegmentBreaks = breaks;
        }
        PaintOps(dc, origin, ex.SegmentPaintData, labels, label, colorOverride);
    }

    /// <summary>偏移 <paramref name="offset"/> 所在的绘制段：不大于它的断点个数。</summary>
    static int SegmentOf(int[]? breaks, int offset)
    {
        if (breaks is null) return 0;
        int lo = 0, hi = breaks.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (breaks[mid] <= offset) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <param name="labels">为空时绘制全部命令；否则只绘制 <c>labels[op.Seg] == label</c> 的命令。</param>
    static void PaintOps(DrawingContext dc, Point origin, PaintData data, ReadOnlySpan<int> labels, int label, Paint? colorOverride)
    {
        if (data.ActiveRuns.Length == 0 && data.Under.Length == 0 && data.Through.Length == 0 && data.Shadows.Length == 0) return;
        // 在以 origin 为原点的局部坐标中录制：字形与装饰线的坐标只取决于排版结果，origin（通常对齐到设备像素）作为平移量进入变换。
        // 若把 origin 加进每个坐标，同一段落在不同位置（或经由不同的录制单元平移组合）录制时，「origin + 局部坐标」的浮点舍入
        // 随 origin 变化，落在半像素 / 1/4 像素边界上的字形会差一个设备像素（见 MatrixExtensions.PreTranslate）
        bool translate = origin.X != 0 || origin.Y != 0;
        if (translate)
        {
            dc.Save();
            dc.Translate(origin.X, origin.Y);
            origin = default;
        }
        bool all = labels.IsEmpty;
        foreach (var sh in data.Shadows)
        {
            if (!all && labels[sh.Seg] != label) continue;
            if (sh.IsRun) sh.Run.Draw(dc, origin, colorOverride ?? sh.Run.Paint);
            else DrawDecoration(dc, origin, sh.Decoration);
        }
        foreach (var d in data.Under)
            if (all || labels[d.Seg] == label) DrawDecoration(dc, origin, d);
        foreach (var r in data.ActiveRuns)
            if (all || labels[r.Seg] == label) r.Draw(dc, origin, colorOverride ?? r.Paint);
        foreach (var d in data.Through)
            if (all || labels[d.Seg] == label) DrawDecoration(dc, origin, d);
        if (translate) dc.Restore();
    }

    /// <summary>
    /// 只录制字形（不含阴影与装饰线），全部用 <paramref name="paint"/> 着色：CSS <c>background-clip: text</c> 的文字遮罩。
    /// 坐标与 <see cref="Paint(DrawingContext, Point, Paint?)"/> 完全相同（同样在以 <paramref name="origin"/> 为原点的局部坐标中录制），
    /// 遮罩与真正的文字逐像素重合。
    /// </summary>
    public void PaintGlyphMask(DrawingContext dc, Point origin, Paint paint)
    {
        if (dc is null) throw new ArgumentNullException(nameof(dc));
        if (paint is null) throw new ArgumentNullException(nameof(paint));
        EnsureLayout();
        var data = _paintData ??= BuildPaintData(null);
        if (data.ActiveRuns.Length == 0) return;
        bool translate = origin.X != 0 || origin.Y != 0;
        if (translate)
        {
            dc.Save();
            dc.Translate(origin.X, origin.Y);
            origin = default;
        }
        foreach (var r in data.ActiveRuns) dc.DrawGlyphRun(r.Run, new Point(origin.X + r.X, origin.Y + r.Y), paint);
        if (translate) dc.Restore();
    }

    /// <summary>
    /// 把整段排版结果的字形轮廓追加到 <paramref name="sink"/>（逻辑像素坐标，相对 <paramref name="origin"/>）。
    /// 返回无法提取轮廓的字形数量（如位图 / 彩色字形）。
    /// </summary>
    public int AppendOutlines(PathBuilder sink, Point origin)
    {
        if (sink is null) throw new ArgumentNullException(nameof(sink));
        EnsureLayout();
        var data = _paintData ??= BuildPaintData(null);
        int failed = 0;
        foreach (var r in data.ActiveRuns)
        {
            var run = r.Run;
            var glyphs = run.Glyphs;
            var positions = run.Positions;
            if (glyphs.Length == 0 || run.Size <= 0f) continue;
            float scale = run.Face.Metrics.GetScale(run.Size);
            var baseMatrix = Matrix3x2.CreateScale(scale);
            if ((run.Flags & GlyphRunFlags.SyntheticOblique) != 0)
                baseMatrix *= new Matrix3x2(1f, 0f, -GlyphRun.SyntheticObliqueSkew, 1f, 0f, 0f);
            float runX = origin.X + r.X;
            float runY = origin.Y + r.Y;
            for (int i = 0; i < glyphs.Length; i++)
            {
                var p = positions[i];
                var m = baseMatrix * Matrix3x2.CreateTranslation(runX + p.X, runY + p.Y);
                if (!run.Face.GetOutline(glyphs[i], run.Variation, sink, in m))
                    failed++;
            }
        }
        return failed;
    }

    /// <summary>
    /// 只录制区间 <paramref name="range"/> 内的字形（按字素簇归属，与 <see cref="Paint(DrawingContext, Point, int[], ReadOnlySpan{int}, int, Paint?)"/>
    /// 的切分相同），全部用 <paramref name="paint"/> 着色：行内元素的 <c>background-clip: text</c> 以它的文字区间为遮罩。
    /// 字形坐标与整段绘制完全相同。切开的结果按区间缓存到下一次 <see cref="Layout"/>；区间覆盖全文时等同于不带区间的重载。
    /// </summary>
    public void PaintGlyphMask(DrawingContext dc, Point origin, Paint paint, TextRange range)
    {
        if (dc is null) throw new ArgumentNullException(nameof(dc));
        if (paint is null) throw new ArgumentNullException(nameof(paint));
        int start = Math.Max(0, Math.Min(range.Min, Text.Length)), end = Math.Max(0, Math.Min(range.Max, Text.Length));
        if (start >= end) return;
        if (start == 0 && end == Text.Length)
        {
            PaintGlyphMask(dc, origin, paint);
            return;
        }
        EnsureLayout();
        var ex = Extras;
        if (ex.RangeMaskData is null || ex.RangeMaskBreaks![0] != start || ex.RangeMaskBreaks[1] != end)
        {
            ex.RangeMaskBreaks = new[] { start, end };
            ex.RangeMaskData = BuildPaintData(ex.RangeMaskBreaks);
        }
        var data = ex.RangeMaskData;
        if (data.ActiveRuns.Length == 0) return;
        bool translate = origin.X != 0 || origin.Y != 0;
        if (translate)
        {
            dc.Save();
            dc.Translate(origin.X, origin.Y);
            origin = default;
        }
        // 断点 [start, end] 把文本分成三段：区间内是第 1 段
        foreach (var r in data.ActiveRuns)
            if (r.Seg == 1) r.Draw(dc, origin, paint);
        if (translate) dc.Restore();
    }

    static void DrawDecoration(DrawingContext dc, Point origin, in DecorationOp d)
    {
        if (d.Wave is { } wave)
        {
            dc.Save();
            dc.Translate(origin.X + d.Dx, origin.Y + d.Dy);
            dc.StrokePath(wave, d.Paint, new Stroke(d.Thickness));
            dc.Restore();
        }
        else dc.FillRect(d.Rect.Offset(origin.X + d.Dx, origin.Y + d.Dy), d.Paint);
    }

    sealed class PaintBuildScratch
    {
        public readonly List<GlyphRunOp> Runs = new(8);
        public readonly List<DecorationOp> Under = new(4);
        public readonly List<DecorationOp> Through = new(4);
        public readonly List<ushort> Glyphs = new(64);
        public readonly List<Point> Positions = new(64);

        public void Clear()
        {
            Runs.Clear();
            Under.Clear();
            Through.Clear();
            Glyphs.Clear();
            Positions.Clear();
        }
    }

    [ThreadStatic]
    static PaintBuildScratch? t_paintScratch;

    /// <param name="breaks">绘制段的断点（见 <see cref="Paint(DrawingContext, Point, int[], ReadOnlySpan{int}, int, Paint?)"/>）；为 null 时不切开（所有命令在第 0 段）。</param>
    /// <param name="firstLine">First complete line to record when replacing a plain text suffix.</param>
    PaintData BuildPaintData(int[]? breaks, int firstLine = 0)
    {
        // 单行无截断可打印安全 ASCII 直出快路径：跳过 PaintBuildScratch 借还与字形数组二次复制，直接与 GlyphRun 共享 _directGlyphs，并复用 PaintData / GlyphRunOp[1]
        if (breaks is null && _directGlyphs is { } dg && _lines.Count == 1 && _frags.Count == 1)
        {
            ref readonly var l0 = ref _lines[0];
            ref readonly var f0 = ref _frags[0];
            if (f0.Item == 0 && f0.Edge == 0 && (f0.Level & 1) == 0 && l0.JustifyExtra == 0)
            {
                var info0 = _styles[0];
                if (info0.Style.Decoration == TextDecorationLine.None
                    && (info0.Style.Shadows is null || info0.Style.Shadows.Count == 0))
                {
                    int uStart = f0.UnitStart;
                    int count = f0.UnitEnd - uStart;
                    var pd = _reusableFastPaintData;
                    _reusableFastPaintData = null;
                    if (pd is not null) pd.RunCount = -1;

                    GlyphRun? reusedGr = null;
                    if (pd is { Runs.Length: 1 } && pd.Runs[0].Run is { } r0 && pd.Runs[0].MatchesReuse(uStart, f0.UnitEnd, 0f, false))
                    {
                        reusedGr = r0;
                    }
                    else if (_layoutExtras is { PrevPaintRuns: { Length: > 0 } prevR })
                    {
                        int hint = 0;
                        reusedGr = TryReuseGlyphRun(prevR, ref hint, uStart, f0.UnitEnd, 0f, false);
                        _layoutExtras.PrevPaintRuns = null;
                    }

                    if (count > 0 && info0.Size > 0)
                    {
                        GlyphRun gr;
                        if (reusedGr is not null)
                        {
                            gr = reusedGr;
                        }
                        else
                        {
                            ushort[] runGlyphs;
                            Point[] runPos;
                            float px = 0f;
                            float lastX = 0f;
                            if (!_directGlyphsHasSkipped)
                            {
                                if (uStart == 0 && count == dg.Length)
                                {
                                    runGlyphs = dg;
                                    _directGlyphsShared = true;
                                }
                                else
                                {
                                    runGlyphs = dg.AsSpan(uStart, count).ToArray();
                                }
                                runPos = new Point[count];
                                for (int i = 0; i < count; i++)
                                {
                                    lastX = px;
                                    runPos[i] = new Point(px, 0f);
                                    px += _units[uStart + i].Advance;
                                }
                            }
                            else
                            {
                                int active = 0;
                                for (int i = 0; i < count; i++)
                                    if (_units[uStart + i].GlyphCount > 0) active++;
                                runGlyphs = new ushort[active];
                                runPos = new Point[active];
                                int k = 0;
                                for (int i = 0; i < count; i++)
                                {
                                    ref readonly var u = ref _units[uStart + i];
                                    if (u.GlyphCount > 0)
                                    {
                                        runGlyphs[k] = dg[uStart + i];
                                        lastX = px;
                                        runPos[k] = new Point(px, 0f);
                                        k++;
                                    }
                                    px += u.Advance;
                                }
                            }
                            gr = GlyphRun.CreateHorizontalOwned(_items[0].Face!, info0.Size, runGlyphs, runPos, 0f, lastX, _items[0].Synthetic, _items[0].Variation);
                        }
                        float baseY = l0.Baseline - TextStyle.Sanitize(info0.Style.BaselineShift, -TextStyle.MaxFontSize, TextStyle.MaxFontSize);
                        var op = new GlyphRunOp(gr, l0.X + f0.X, baseY, info0.Paint, 0, uStart, f0.UnitEnd, 0f, false);
                        if (pd is not null)
                        {
                            if (pd.Runs.Length == 1) pd.Runs[0] = op;
                            else pd.Runs = new[] { op };
                            pd.Under = Array.Empty<DecorationOp>();
                            pd.Through = Array.Empty<DecorationOp>();
                            pd.Shadows = Array.Empty<ShadowOp>();
                            return pd;
                        }
                        return new PaintData
                        {
                            Runs = new[] { op },
                            Under = Array.Empty<DecorationOp>(),
                            Through = Array.Empty<DecorationOp>(),
                        };
                    }

                    if (pd is not null)
                    {
                        pd.Runs = Array.Empty<GlyphRunOp>();
                        pd.Under = Array.Empty<DecorationOp>();
                        pd.Through = Array.Empty<DecorationOp>();
                        pd.Shadows = Array.Empty<ShadowOp>();
                        return pd;
                    }
                    return new PaintData
                    {
                        Runs = Array.Empty<GlyphRunOp>(),
                        Under = Array.Empty<DecorationOp>(),
                        Through = Array.Empty<DecorationOp>(),
                    };
                }
            }
        }

        var scratch = t_paintScratch;
        if (scratch is not null) t_paintScratch = null;
        else scratch = new PaintBuildScratch();

        var runs = scratch.Runs;
        var under = scratch.Under;
        var through = scratch.Through;
        List<ShadowOp>[]? shadowLayers = null;
        var glyphs = scratch.Glyphs;
        var positions = scratch.Positions;
        GlyphRunOp[]? prevRuns = null;
        if (breaks is null && _layoutExtras is { } exPrev)
        {
            prevRuns = exPrev.PrevPaintRuns;
            exPrev.PrevPaintRuns = null;
        }
        int prevHint = 0;
        var reflow = breaks is null && firstLine == 0 ? _layoutExtras?.Reflow : null;
        try
        {
            int decorationBudget = MaxDecorationPiecesPerLayout;
            for (int li = firstLine; li < _lines.Count; li++)
            {
                ref readonly var line = ref _lines[li];
                int end = line.FragStart + line.FragCount;
                for (int f = line.FragStart; f < end;)
                {
                    int item = _frags[f].Item;
                    int g = f + 1;
                    while (g < end && _frags[g].Item == item) g++;
                    ShapedRun? ellipsisRun = null;
                    int styleItem = item;
                    if (item < 0 && item != TrailingEdgeItem)
                    {
                        (ellipsisRun, styleItem) = GetEllipsis(li);
                    }
                    if (item == TrailingEdgeItem || (item >= 0 && _items[item].Placeholder >= 0))
                    {
                        f = g;
                        continue;
                    }

                    float groupX = _frags[f].X;
                    FontFace face;
                    float size;
                    GlyphRunFlags synthetic;
                    FontVariation variation;
                    StyleInfo info;
                    if (item >= 0)
                    {
                        face = _items[item].Face!;
                        info = _styles[_items[item].Style];
                        size = info.Size;
                        synthetic = _items[item].Synthetic;
                        variation = _items[item].Variation;
                    }
                    else
                    {
                        var run = ellipsisRun!;
                        face = run.Face;
                        info = styleItem >= 0 ? _styles[_items[styleItem].Style] : _strutStyle;
                        size = run.Size;
                        if (styleItem >= 0 && ReferenceEquals(face, _items[styleItem].Face))
                        {
                            variation = _items[styleItem].Variation;
                            synthetic = _items[styleItem].Synthetic;
                        }
                        else
                        {
                            variation = ReferenceEquals(face, info.Primary) ? info.PrimaryVariation : ResolveVariation(face, info.Style);
                            synthetic = ComputeSyntheticFlags(face, info.Style, variation);
                        }
                    }
                    float baseline = line.Baseline - TextStyle.Sanitize(info.Style.BaselineShift, -TextStyle.MaxFontSize, TextStyle.MaxFontSize);
                    float originX = line.X + groupX;
                    var group = new RunGroup(this, runs, under, through, glyphs, positions, face, size, synthetic, variation, info, line.X, originX, baseline);

                    int reuseUnitStart = -1, reuseUnitEnd = -1;
                    float reuseLocalX = 0f;
                    bool reuseRtl = false;
                    if (breaks is null && item >= 0 && line.JustifyExtra == 0)
                    {
                        bool contiguous = true;
                        int firstText = -1;
                        for (int k = f; k < g; k++)
                        {
                            ref readonly var fk = ref _frags[k];
                            if (fk.Edge != 0) continue;
                            if (firstText < 0)
                            {
                                firstText = k;
                                reuseUnitStart = fk.UnitStart;
                                reuseUnitEnd = fk.UnitEnd;
                                reuseLocalX = fk.X - groupX;
                                reuseRtl = (fk.Level & 1) != 0;
                            }
                            else if (!reuseRtl && (fk.Level & 1) == 0 && fk.UnitStart == reuseUnitEnd)
                            {
                                // 常见多片段行（如正文片段 + 行尾悬挂空白片段）：同向且单元连续，可直接按整区间复用 GlyphRun
                                reuseUnitEnd = fk.UnitEnd;
                            }
                            else
                            {
                                contiguous = false;
                                break;
                            }
                        }
                        if (!contiguous || firstText < 0)
                        {
                            reuseUnitStart = reuseUnitEnd = -1;
                        }
                        else
                        {
                            var reused = TryReuseGlyphRun(prevRuns, ref prevHint, reuseUnitStart, reuseUnitEnd, reuseLocalX, reuseRtl);
                            if (reused is null && !reuseRtl && reuseLocalX == 0)
                                reused = reflow?.Find(reuseUnitStart, reuseUnitEnd);
                            if (reused is not null)
                            {
                                group.Seg = 0;
                                for (int k = f; k < g; k++)
                                {
                                    ref readonly var fk = ref _frags[k];
                                    if (fk.Edge == 0 && !fk.Hang) group.ExtendDecoration(fk.X, fk.X + fk.Width);
                                }
                                group.FlushReused(reused, reuseUnitStart, reuseUnitEnd, reuseLocalX, reuseRtl, ref decorationBudget, ref shadowLayers);
                                f = g;
                                continue;
                            }
                        }
                    }

                    for (int k = f; k < g; k++)
                    {
                        ref readonly var fr = ref _frags[k];
                        if (fr.Edge != 0) continue;   // 行内盒的间距：不绘制（背景与边框由调用方按 GetInlineBoxFragments 绘制），不计入装饰线的两端
                        float x = fr.X - groupX;
                        if (fr.Item < 0)
                        {
                            // 省略号：归入它之前的命令所在的段（没有时按行尾）
                            if (group.Seg < 0) group.Seg = SegmentOf(breaks, Math.Max(line.StartOffset, line.EndOffset - 1));
                            if (!fr.Hang) group.ExtendDecoration(fr.X, fr.X + fr.Width);
                            AppendGlyphs(ellipsisRun!, 0, ellipsisRun!.Count, x, glyphs, positions);
                            continue;
                        }
                        bool rtl = (fr.Level & 1) != 0;
                        int n = fr.UnitEnd - fr.UnitStart;
                        int firstSeg = breaks is null || n == 0 ? Math.Max(group.Seg, 0) : SegmentOf(breaks, _units[fr.UnitStart].Start);
                        if (breaks is null || n == 0 || firstSeg == SegmentOf(breaks, _units[fr.UnitEnd - 1].Start))
                        {
                            // 整个片段在同一段中（不切开时总是如此）：装饰线的两端按片段计
                            if (group.Seg != firstSeg)
                            {
                                if (group.Seg >= 0) group.Flush(ref decorationBudget, ref shadowLayers);
                                group.Seg = firstSeg;
                            }
                            if (!fr.Hang) group.ExtendDecoration(fr.X, fr.X + fr.Width);
                            for (int i = 0; i < n; i++)
                            {
                                int u = rtl ? fr.UnitEnd - 1 - i : fr.UnitStart + i;
                                ref readonly var unit = ref _units[u];
                                if (_directGlyphs is not null)
                                {
                                    if (unit.GlyphCount > 0)
                                    {
                                        glyphs.Add(_directGlyphs[u]);
                                        positions.Add(new Point(x, 0f));
                                    }
                                }
                                else if (_pieces[unit.Piece].Run is { } run && unit.GlyphCount > 0)
                                {
                                    AppendGlyphs(run, unit.GlyphStart, unit.GlyphCount, x, glyphs, positions);
                                }
                                x += UnitWidth(line, u);
                            }
                            continue;
                        }
                        // 片段跨越断点：逐个单元归段，装饰线的两端按单元计
                        for (int i = 0; i < n; i++)
                        {
                            int u = rtl ? fr.UnitEnd - 1 - i : fr.UnitStart + i;
                            ref readonly var unit = ref _units[u];
                            int seg = SegmentOf(breaks, unit.Start);
                            int shared = SharedGlyphUnits(fr, u, rtl);
                            if (shared > 1 && seg != SegmentOf(breaks, _units[rtl ? u - shared + 1 : u + shared - 1].Start))
                            {
                                // 断点落在连字内部：每一段都画这个字形，裁剪到自己单元的范围（首尾两段的外侧不裁剪，保留字形的伸出部分）
                                float glyphX = x;
                                for (int j = 0; j < shared;)
                                {
                                    int part = SegmentOf(breaks, _units[rtl ? u - j : u + j].Start);
                                    float left = x;
                                    int from = j;
                                    while (j < shared && SegmentOf(breaks, _units[rtl ? u - j : u + j].Start) == part)
                                    {
                                        x += UnitWidth(line, rtl ? u - j : u + j);
                                        j++;
                                    }
                                    if (group.Seg >= 0) group.Flush(ref decorationBudget, ref shadowLayers);
                                    group.Seg = part;
                                    if (!fr.Hang) group.ExtendDecoration(groupX + left, groupX + x);
                                    AppendGlyphs(_pieces[unit.Piece].Run!, unit.GlyphStart, unit.GlyphCount, glyphX, glyphs, positions);
                                    group.Flush(ref decorationBudget, ref shadowLayers,
                                        clipLeft: from == 0 ? float.NegativeInfinity : originX + left,
                                        clipRight: j == shared ? float.PositiveInfinity : originX + x);
                                }
                                i += shared - 1;
                                continue;
                            }
                            if (seg != group.Seg)
                            {
                                if (group.Seg >= 0) group.Flush(ref decorationBudget, ref shadowLayers);
                                group.Seg = seg;
                            }
                            float w = UnitWidth(line, u);
                            if (!fr.Hang) group.ExtendDecoration(groupX + x, groupX + x + w);
                            if (_directGlyphs is not null)
                            {
                                if (unit.GlyphCount > 0)
                                {
                                    glyphs.Add(_directGlyphs[u]);
                                    positions.Add(new Point(x, 0f));
                                }
                            }
                            else if (_pieces[unit.Piece].Run is { } run && unit.GlyphCount > 0)
                            {
                                AppendGlyphs(run, unit.GlyphStart, unit.GlyphCount, x, glyphs, positions);
                            }
                            x += w;
                        }
                    }
                    if (group.Seg < 0) group.Seg = 0;
                    if (reuseUnitStart >= 0)
                    {
                        group.Flush(ref decorationBudget, ref shadowLayers, reuseUnitStart, reuseUnitEnd, reuseLocalX, reuseRtl);
                    }
                    else
                    {
                        group.Flush(ref decorationBudget, ref shadowLayers);
                    }
                    f = g;
                }
            }
            if (reflow is not null && under.Count == 0 && through.Count == 0 && shadowLayers is null
                && reflow.Reuse(runs) is { } reusedData) return reusedData;
            // The previous operation array is private even for rich text. Retain it only
            // after all lookups and only for a complete repaint, never a segmented mask
            // or incremental suffix. Clear any unused entries to release their glyphs.
            GlyphRunOp[] operations;
            if (firstLine == 0 && prevRuns is not null && runs.Count > 0
                && runs.Count <= prevRuns.Length && prevRuns.Length <= Math.Max(8, 2 * runs.Count))
            {
                operations = prevRuns;
                runs.CopyTo(operations);
                if (operations.Length > runs.Count) Array.Clear(operations, runs.Count, operations.Length - runs.Count);
            }
            else operations = runs.ToArray();
            var data = new PaintData
            {
                Runs = operations,
                RunCount = runs.Count,
                Under = under.Count == 0 ? Array.Empty<DecorationOp>() : under.ToArray(),
                Through = through.Count == 0 ? Array.Empty<DecorationOp>() : through.ToArray(),
            };
            if (shadowLayers is not null)
            {
                // CSS：第一个阴影在最上面，所以从最后一层画起
                var all = new List<ShadowOp>();
                for (int k = shadowLayers.Length - 1; k >= 0; k--)
                    if (shadowLayers[k] is { } layer) all.AddRange(layer);
                data.Shadows = all.ToArray();
            }
            return data;
        }
        finally
        {
            scratch.Clear();
            if (scratch.Glyphs.Capacity <= 4096 && scratch.Runs.Capacity <= 512)
                t_paintScratch = scratch;
        }
    }

    /// <summary>
    /// 构建绘制数据时的一个字形串组（同一行、同一样式项的视觉连续片段）：累积字形与装饰线的两端，<see cref="Flush"/> 时生成字形串、
    /// 装饰线与阴影命令（标上段号 <see cref="Seg"/>）。不切开时每组只 Flush 一次。
    /// </summary>
    struct RunGroup
    {
        readonly TextLayout _owner;
        readonly List<GlyphRunOp> _runs;
        readonly List<DecorationOp> _under, _through;
        readonly List<ushort> _glyphs;
        readonly List<Point> _positions;
        readonly FontFace _face;
        readonly float _size, _lineX, _originX, _baseline;
        readonly GlyphRunFlags _synthetic;
        readonly FontVariation _variation;
        readonly StyleInfo _info;
        float _decoStart, _decoEnd;

        /// <summary>当前累积的命令所在的段；还没有内容时为 -1。</summary>
        public int Seg;

        public RunGroup(TextLayout owner, List<GlyphRunOp> runs, List<DecorationOp> under, List<DecorationOp> through, List<ushort> glyphs, List<Point> positions,
            FontFace face, float size, GlyphRunFlags synthetic, in FontVariation variation, StyleInfo info, float lineX, float originX, float baseline)
        {
            _owner = owner;
            _runs = runs;
            _under = under;
            _through = through;
            _glyphs = glyphs;
            _positions = positions;
            _face = face;
            _size = size;
            _synthetic = synthetic;
            _variation = variation;
            _info = info;
            _lineX = lineX;
            _originX = originX;
            _baseline = baseline;
            _decoStart = _decoEnd = float.NaN;
            Seg = -1;
            glyphs.Clear();
            positions.Clear();
        }

        /// <summary>装饰线覆盖到 [<paramref name="x0"/>, <paramref name="x1"/>)（相对行的原点）。</summary>
        public void ExtendDecoration(float x0, float x1)
        {
            if (float.IsNaN(_decoStart)) _decoStart = x0;
            _decoEnd = x1;
        }

        public void Flush(ref int budget, ref List<ShadowOp>[]? shadowLayers,
            int unitStart = -1, int unitEnd = -1, float localX = 0f, bool rtl = false,
            float clipLeft = float.NegativeInfinity, float clipRight = float.PositiveInfinity)
        {
            int runIndex = _runs.Count, underIndex = _under.Count, throughIndex = _through.Count;
            if (_glyphs.Count > 0 && _size > 0)
                _runs.Add(new GlyphRunOp(new GlyphRun(_face, _size,
                        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_glyphs),
                        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_positions),
                        _synthetic, _variation),
                    _originX, _baseline, _info.Paint, Seg, unitStart, unitEnd, localX, rtl, clipLeft, clipRight));
            EmitDecorationsAndShadows(runIndex, underIndex, throughIndex, ref budget, ref shadowLayers);
            _glyphs.Clear();
            _positions.Clear();
            _decoStart = _decoEnd = float.NaN;
        }

        public void FlushReused(GlyphRun reusedRun, int unitStart, int unitEnd, float localX, bool rtl,
            ref int budget, ref List<ShadowOp>[]? shadowLayers)
        {
            int runIndex = _runs.Count, underIndex = _under.Count, throughIndex = _through.Count;
            _runs.Add(new GlyphRunOp(reusedRun, _originX, _baseline, _info.Paint, Seg, unitStart, unitEnd, localX, rtl));
            EmitDecorationsAndShadows(runIndex, underIndex, throughIndex, ref budget, ref shadowLayers);
            _decoStart = _decoEnd = float.NaN;
        }

        void EmitDecorationsAndShadows(int runIndex, int underIndex, int throughIndex, ref int budget, ref List<ShadowOp>[]? shadowLayers)
        {
            var deco = _info.Style.Decoration;
            if (deco != TextDecorationLine.None && !float.IsNaN(_decoStart) && _decoEnd > _decoStart)
            {
                _owner.AddDecorations(_info, _face, _variation, _size, _lineX + _decoStart, _lineX + _decoEnd, _baseline, _under, _through, ref budget);
                if (Seg != 0)
                {
                    for (int i = underIndex; i < _under.Count; i++) _under[i] = _under[i].WithSeg(Seg);
                    for (int i = throughIndex; i < _through.Count; i++) _through[i] = _through[i].WithSeg(Seg);
                }
            }
            if (_info.Style.Shadows is { Count: > 0 } shadows)
                AddShadows(shadows, _runs, runIndex, _under, underIndex, _through, throughIndex, ref shadowLayers);
        }
    }

    /// <summary>片段 <paramref name="fr"/> 中从 <paramref name="u"/> 开始（按视觉顺序）共用单元 <paramref name="u"/> 的字形的单元数；普通单元为 1。</summary>
    int SharedGlyphUnits(in Frag fr, int u, bool rtl)
    {
        if (_units[u].GlyphCount == 0) return 1;
        int count = 1;
        if (rtl)
            while (u - count >= fr.UnitStart && IsInsideGlyph(u - count + 1)) count++;
        else
            while (u + count < fr.UnitEnd && IsInsideGlyph(u + count)) count++;
        return count;
    }

    static GlyphRun? TryReuseGlyphRun(GlyphRunOp[]? prevRuns, ref int hint, int unitStart, int unitEnd, float localX, bool rtl)
    {
        if (prevRuns is null || prevRuns.Length == 0 || unitEnd <= unitStart) return null;
        int n = prevRuns.Length;
        int idx = hint;
        while (idx < n && prevRuns[idx].UnitStart < unitStart)
            idx++;
        if (idx < n && prevRuns[idx].MatchesReuse(unitStart, unitEnd, localX, rtl))
        {
            hint = idx + 1;
            return prevRuns[idx].Run;
        }
        if (n <= 64)
        {
            for (int i = 0; i < n; i++)
            {
                if (prevRuns[i].MatchesReuse(unitStart, unitEnd, localX, rtl))
                    return prevRuns[i].Run;
            }
        }
        return null;
    }

    /// <summary>
    /// 一个字形串组（及其装饰线）的阴影：每层把同样的形状以阴影色、偏移后加入该层。模糊半径没有模糊滤镜可用，
    /// 按「颜色透明度随模糊半径降低」近似（半径 r 时乘以 1 / (1 + r / 4)）。
    /// </summary>
    static void AddShadows(IReadOnlyList<TextShadow> shadows, List<GlyphRunOp> runs, int runIndex, List<DecorationOp> under, int underIndex,
        List<DecorationOp> through, int throughIndex, ref List<ShadowOp>[]? layers)
    {
        int count = Math.Min(shadows.Count, TextStyle.MaxShadows);
        layers ??= new List<ShadowOp>[TextStyle.MaxShadows];
        for (int k = 0; k < count; k++)
        {
            var sh = shadows[k];
            var color = sh.Color;
            if (sh.Blur > 0) color = color.WithAlpha(color.A / (1 + sh.Blur / 4));
            if (color.A <= 0) continue;
            var paint = new Paint(color);
            var layer = layers[k] ??= new List<ShadowOp>();
            for (int i = underIndex; i < under.Count; i++) layer.Add(new ShadowOp(under[i].WithShadow(sh.OffsetX, sh.OffsetY, paint)));
            for (int i = runIndex; i < runs.Count; i++)
                layer.Add(new ShadowOp(runs[i].WithShadow(sh.OffsetX, sh.OffsetY, paint)));
            for (int i = throughIndex; i < through.Count; i++) layer.Add(new ShadowOp(through[i].WithShadow(sh.OffsetX, sh.OffsetY, paint)));
        }
    }

    /// <summary>单元在行中的绘制宽度：自身前进量 + 两端对齐的扩展（不含起止间距，间距是单独的片段）。</summary>
    float UnitWidth(in LineInfo line, int u)
    {
        float w = _units[u].Advance;
        if (line.JustifyExtra != 0 && u < line.HangStart && IsJustificationOpportunity(u, line.LastContentUnit)) w += line.JustifyExtra;
        return w;
    }

    static void AppendGlyphs(ShapedRun run, int start, int count, float x, List<ushort> glyphs, List<Point> positions)
    {
        var ids = run.Glyphs;
        var adv = run.Advances;
        var off = run.Offsets;
        var flags = run.Flags;
        for (int j = start; j < start + count; j++)
        {
            if ((flags[j] & GlyphFlags.Hidden) == 0)
            {
                glyphs.Add(ids[j]);
                positions.Add(new Point(x + off[j].X, off[j].Y));
            }
            x += adv[j].X;
        }
    }

    /// <summary>单个装饰线最多拆成的小段数（点线、虚线、波浪线）；超出时退化为实线，防止极细的线产生海量绘制命令。</summary>
    const int MaxDecorationPieces = 4096;

    /// <summary>
    /// 整个段落的点线、虚线、波浪线小段总数上限：单条线的上限之外再按段落限界，
    /// 否则数万行的长文本每行数千个小段会产生与文本长度成正比且系数很大的绘制命令与内存。用完后其余的线退化为实线。
    /// </summary>
    const int MaxDecorationPiecesPerLayout = 1 << 16;

    void AddDecorations(StyleInfo info, FontFace face, in FontVariation variation, float size, float x0, float x1, float baseline,
        List<DecorationOp> under, List<DecorationOp> through, ref int budget)
    {
        var s = info.Style;
        var m = OpenType.OpenTypeFace.MetricsFor(face, variation);
        float scale = m.GetScale(size);
        var paint = s.DecorationColor is { } c ? new Paint(c) : info.Paint;
        bool custom = s.DecorationThickness >= 0 && !float.IsInfinity(s.DecorationThickness);
        float Thickness(int metric)
        {
            if (custom) return Math.Min(s.DecorationThickness, size);
            float t = metric * scale;
            return t > 0 ? t : size / 16;
        }
        if ((s.Decoration & TextDecorationLine.Underline) != 0)
        {
            float t = Thickness(m.UnderlineThickness);
            // text-underline-position: under 放在下伸部之下；text-underline-offset 给出时从基线（under 时从下伸部）起算
            float top = s.UnderlinePosition == UnderlinePosition.Under ? baseline + Math.Abs(m.Descender) * scale : baseline - m.UnderlinePosition * scale;
            if (!float.IsNaN(s.UnderlineOffset) && !float.IsInfinity(s.UnderlineOffset))
                top = (s.UnderlinePosition == UnderlinePosition.Under ? baseline + Math.Abs(m.Descender) * scale : baseline) + s.UnderlineOffset;
            AddLine(under, x0, x1, top, t, 1, s.DecorationStyle, paint, ref budget);
        }
        if ((s.Decoration & TextDecorationLine.Overline) != 0)
        {
            float t = Thickness(m.UnderlineThickness);
            AddLine(under, x0, x1, baseline - m.Ascender * scale, t, -1, s.DecorationStyle, paint, ref budget);
        }
        if ((s.Decoration & TextDecorationLine.LineThrough) != 0)
        {
            float t = Thickness(m.StrikeoutThickness);
            AddLine(through, x0, x1, baseline - m.StrikeoutPosition * scale, t, 1, s.DecorationStyle, paint, ref budget);
        }
    }

    /// <param name="top">线条顶边的 y。</param>
    /// <param name="away">双线的第二条线相对第一条的方向（+1 向下，−1 向上）。</param>
    static void AddDashes(List<DecorationOp> list, float x0, float x1, float top, float t, float dash, float period, Paint paint)
    {
        int count = (int)Math.Ceiling((x1 - x0) / period);
        for (int i = 0; i < count; i++)
        {
            float x = x0 + i * period;
            list.Add(new DecorationOp(new Rect(x, top, Math.Min(dash, x1 - x), t), null, t, paint));
        }
    }

    static void AddLine(List<DecorationOp> list, float x0, float x1, float top, float t, int away, TextDecorationStyle style, Paint paint, ref int budget)
    {
        if (!(t > 0) || float.IsInfinity(t) || float.IsNaN(top) || float.IsInfinity(top)) return;
        float length = x1 - x0;
        if (style is TextDecorationStyle.Dotted or TextDecorationStyle.Dashed or TextDecorationStyle.Wavy)
        {
            float pieces = length / (2 * t);
            if (!(pieces <= MaxDecorationPieces) || pieces + 1 > budget) style = TextDecorationStyle.Solid;
            else budget -= (int)pieces + 1;
        }
        switch (style)
        {
            case TextDecorationStyle.Double:
                list.Add(new DecorationOp(new Rect(x0, top, length, t), null, t, paint));
                list.Add(new DecorationOp(new Rect(x0, top + away * 2 * t, length, t), null, t, paint));
                break;
            case TextDecorationStyle.Dotted:
                AddDashes(list, x0, x1, top, t, t, 2 * t, paint);
                break;
            case TextDecorationStyle.Dashed:
                AddDashes(list, x0, x1, top, t, 3 * t, 5 * t, paint);
                break;
            case TextDecorationStyle.Wavy:
            {
                // 振幅 t、波长 4t 的二次曲线波浪，中心线在 top + t/2
                var b = new PathBuilder();
                float mid = top + t / 2, step = 2 * t;
                b.MoveTo(x0, mid);
                int count = (int)Math.Ceiling(length / step);
                for (int i = 0; i < count; i++)
                {
                    float x = x0 + i * step;
                    float nx = Math.Min(x + step, x1);
                    b.QuadTo(new Point((x + nx) / 2, mid + ((i & 1) == 0 ? -2 * t : 2 * t)), new Point(nx, mid));
                }
                list.Add(new DecorationOp(new Rect(x0, top - t, length, 3 * t), b.ToPath(), t, paint));
                break;
            }
            default:
                list.Add(new DecorationOp(new Rect(x0, top, length, t), null, t, paint));
                break;
        }
    }
}
