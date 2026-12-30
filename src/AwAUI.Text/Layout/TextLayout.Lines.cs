using System;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Unicode;

namespace AwAUI.Text;

public sealed partial class TextLayout
{
    struct LineInfo
    {
        public int UnitStart, UnitEnd, ContentEnd, HangStart, LastContentUnit;
        public int StartOffset, EndOffset, EndNoBreak;
        public float Width, HangWidth, X, Top, Height, Baseline, Above, Below, JustifyExtra;
        /// <summary>本行的缩进（text-indent，已从可用宽度中扣除，定位时加在起始侧）。</summary>
        public float Indent;
        public int FragStart, FragCount;
        public byte ParaLevel;
        public bool HardBreak, LastInParagraph, HasEllipsis;
    }

    struct Frag
    {
        public int Item;            // -1：省略号；-2：文本末尾的间距（TrailingEdgeItem）
        public int UnitStart, UnitEnd;
        public byte Level;
        public bool Hang;
        /// <summary>0：文本；1 / 2：单元 <see cref="UnitStart"/> 之前 / 之后的一组行内盒间距（不含单元，<see cref="UnitEnd"/> = <see cref="UnitStart"/>）。</summary>
        public byte Edge;
        public float X, Width;
    }

    ValueList<LineInfo> _lines;
    ValueList<Frag> _frags;

    [ThreadStatic] static System.Collections.Generic.List<(int Start, int End)>? t_ranges;
    float _maxWidth = float.NaN;
    bool _laidOut;
    bool _exceeded;
    float _width, _height;
    PaintData? _paintData;

    /// <summary>低频绘制、占位、省略号与前缀和状态按需分配：绝大多数普通段落保持 null（每段省 56 B+）。</summary>
    sealed class LayoutExtras
    {
        public Rect[]? PlaceholderRects;
        public GlyphRunOp[]? PrevPaintRuns;
        public ReflowCache? Reflow;
        public PaintData? SegmentPaintData;
        public int[]? SegmentBreaks;
        public PaintData? RangeMaskData;
        public int[]? RangeMaskBreaks;
        public double[]? Prefix;
        public double[]? GlyphPrefix;
        public System.Collections.Generic.List<(int Line, ShapedRun Run, int Item)>? Ellipses;
        /// <summary>省略号截断处重新整形之前的单元与词（见 <see cref="TryReshapeCut"/>）；没有重新整形时为 null。</summary>
        public Unit[]? PristineUnits;
        public Piece[]? PristinePieces;
        public int PieceCount;
    }

    /// <summary>整形得到的单元与词，不含本次布局在截断处的改动（派生布局共享它们）。</summary>
    Unit[] PristineUnits => _layoutExtras?.PristineUnits ?? _units;
    Piece[] PristinePieces => _layoutExtras?.PristinePieces ?? _pieces;

    /// <summary>撤销上一次布局在省略号截断处的重新整形（重新断行之前）。</summary>
    void RestoreShaping()
    {
        if (_layoutExtras is not { PristineUnits: { } units } ex) return;
        _units = units;
        _pieces = ex.PristinePieces!;
        ex.PristineUnits = null;
        ex.PristinePieces = null;
        // 字形串按单元区间复用，截断处的单元已不是同样的字形
        ex.PrevPaintRuns = null;
        _paintData = null;
    }

    LayoutExtras? _layoutExtras;
    LayoutExtras Extras => _layoutExtras ??= new LayoutExtras();

    void RecordEllipsis(int lineIndex, ShapedRun run, int item)
    {
        var list = Extras.Ellipses ??= new System.Collections.Generic.List<(int, ShapedRun, int)>(1);
        list.Add((lineIndex, run, item));
    }

    (ShapedRun Run, int Item) GetEllipsis(int lineIndex)
    {
        var list = _layoutExtras!.Ellipses!;
        for (int i = 0; i < list.Count; i++)
            if (list[i].Line == lineIndex) return (list[i].Run, list[i].Item);
        throw new InvalidOperationException("Missing ellipsis record.");
    }

    /// <summary>
    /// 按可用宽度 <paramref name="maxWidth"/> 断行、重排与对齐。可用不同宽度反复调用：整形结果复用，只重新断行（相同宽度直接返回）。
    /// 无穷大表示不限宽度（只在强制换行处断开）；NaN 与大于 <see cref="MaxFiniteWidth"/> 的值视同无穷大，负数视同 0。
    /// </summary>
    public void Layout(float maxWidth)
    {
        if (_pendingLiveText)
        {
            // 槽写入时已验证单个 LTR 文本项及每个字形、字距。必须先刷新分段和绘制数据，
            // 否则同宽提前返回后，下一次录制会用旧的 _directGlyphs 或 _paintData 覆盖新槽。
            bool updated = TryUpdateTextOnlyFastAscii(SourceSpan);
            System.Diagnostics.Debug.Assert(updated);
        }
        maxWidth = NormalizeMaxWidth(maxWidth);
        if (_laidOut && maxWidth.Equals(_maxWidth)) return;
        // 单行未折行且无截断的左对齐（LTR Start/Left）文本在新旧可用宽度都足以容纳整行时，断行结果、片段位置、行高基线与 _paintData 完全不变。
        if (_laidOut && _lines.Count == 1 && !_exceeded && _style.TextIndentPercent == 0
            && _style.TextAlign is TextAlign.Start or TextAlign.Left
            && (_layoutExtras?.Ellipses is null || _layoutExtras.Ellipses.Count == 0))
        {
            ref readonly var l0 = ref _lines[0];
            if ((l0.ParaLevel & 1) == 0 && l0.Indent >= 0)
            {
                float reqWidth = Math.Max(0f, l0.Width + Math.Max(0f, l0.HangWidth)) + l0.Indent;
                if (_maxWidth >= reqWidth && maxWidth >= reqWidth)
                {
                    _maxWidth = maxWidth;
                    return;
                }
            }
        }
        _maxWidth = maxWidth;
        _laidOut = true;
        RestoreShaping();
        if (TryLayoutSingleFastAsciiLine(maxWidth))
            return;
        if (TryLayoutSimpleLtrLines(maxWidth))
            return;
        _lines.Clear();
        _frags.Clear();
        var ranges = t_ranges ?? new System.Collections.Generic.List<(int Start, int End)>(4);
        t_ranges = null;
        try
        {
            LayoutLines(maxWidth, ranges);
        }
        finally
        {
            ranges.Clear();
            if (ranges.Capacity <= 1024) t_ranges = ranges;
        }
        // 行片段常驻在段落上：增长之后容量远大于片段数时缩小到恰好
        _frags.TrimExcess();
    }

    internal static float NormalizeMaxWidth(float maxWidth)
    {
        // 接近 float.MaxValue 的宽度（有的布局引擎用它表示「不限」）会让居中、右对齐与两端对齐的坐标溢出为无穷大
        if (float.IsNaN(maxWidth) || maxWidth > MaxFiniteWidth) return float.PositiveInfinity;
        return maxWidth < 0 ? 0 : maxWidth;
    }

    bool TryLayoutSingleFastAsciiLine(float maxWidth)
    {
        if (_directGlyphs is null || _segmentCount != 1 || _unitCount <= 0 || _rich is not null)
            return false;
        if (!string.IsNullOrEmpty(_style.Ellipsis) || _style.TextAlign == TextAlign.Justify)
            return false;
        ref readonly var sg0 = ref _segments[0];
        if (sg0.HangStart != _unitCount)
            return false;

        // 与 LineIndent(ranges, 0, indent) 一致：首行缩进，hanging 时首行不缩进
        float resolvedIndent = ResolveIndent(maxWidth);
        float indent = resolvedIndent == 0 || _style.HangingIndent ? 0f : resolvedIndent;
        float contentW = sg0.Width;
        bool wrap = _style.Wraps && !float.IsPositiveInfinity(maxWidth);
        if (wrap && contentW > maxWidth - indent + Epsilon)
            return false;

        if (_paintData is not null)
        {
            if (_layoutExtras is not null && _paintData.Runs.Length > 0)
                _layoutExtras.PrevPaintRuns = _paintData.Runs;
            else
                _reusableFastPaintData = _paintData;
            _paintData = null;
        }
        if (_layoutExtras is { } ex)
        {
            ex.SegmentPaintData = null;
            ex.SegmentBreaks = null;
            ex.RangeMaskData = null;
            ex.RangeMaskBreaks = null;
            ex.Ellipses?.Clear();
        }

        _exceeded = false;
        _lines.Reset(1);
        _frags.Reset(1);

        float above = Math.Max(_strutAbove, _items[0].Above);
        float below = Math.Max(_strutBelow, _items[0].Below);
        float height = above + below;
        float widest = Math.Max(0f, contentW + indent);
        _width = widest;
        _height = height;

        float alignWidth = (float.IsInfinity(maxWidth) ? widest : maxWidth) - indent;
        var align = _style.TextAlign;
        if (align == TextAlign.Start) align = TextAlign.Left;
        else if (align == TextAlign.End) align = TextAlign.Right;
        float free = alignWidth - contentW;
        float left = free < 0f ? 0f : align switch
        {
            TextAlign.Right => free,
            TextAlign.Center => free * 0.5f,
            _ => 0f,
        };

        _frags.Add(new Frag
        {
            Item = 0,
            UnitStart = 0,
            UnitEnd = _unitCount,
            Level = 0,
            Hang = false,
            Edge = 0,
            X = 0f,
            Width = contentW,
        });

        _lines.Add(new LineInfo
        {
            UnitStart = 0,
            UnitEnd = _unitCount,
            ContentEnd = _unitCount,
            HangStart = _unitCount,
            LastContentUnit = _unitCount - 1,
            StartOffset = 0,
            EndOffset = _sourceLength,
            EndNoBreak = _sourceLength,
            Width = contentW,
            HangWidth = 0f,
            X = left + indent,
            Top = 0f,
            Height = height,
            Baseline = above,
            Above = above,
            Below = below,
            Indent = indent,
            FragStart = 0,
            FragCount = 1,
            ParaLevel = 0,
            HardBreak = false,
            LastInParagraph = true,
            HasEllipsis = false,
        });
        return true;
    }

    /// <summary>
    /// 单样式纯 LTR 段落（无双向混排、无占位盒、无行内边距、无省略号、非两端对齐/balance、无缩进）的 O(词段数) 单趟断行快路径：
    /// 复用已预累加的 <see cref="_segments"/> 宽度直接产出 <see cref="_lines"/> 与 <see cref="_frags"/>，
    /// 省去 <c>FinishLine</c> 对全部字符的 3 次重复 <c>SumOuter</c> / <c>SumAdvance</c> 遍历与临时列表分配。
    /// 遇到窄容器强制词内紧急断行或硬换行时回退到通用 <see cref="LayoutLines"/>。
    /// </summary>
    bool TryLayoutSimpleLtrLines(float maxWidth)
    {
        if (_unitCount <= 0 || _segmentCount <= 0 || _items.Length != 1 || _items[0].Placeholder >= 0)
            return false;
        if ((_items[0].Level & 1) != 0 || (_singleParaLevel & 1) != 0)
            return false;
        if (_rich is { } r && (r.EdgeBefore is not null || r.Placeholders.Length > 0 || r.ParaStarts is not null))
            return false;
        if (!string.IsNullOrEmpty(_style.Ellipsis) || _style.TextAlign == TextAlign.Justify
            || _style.TextWrapStyle == TextWrapStyle.Balance)
            return false;
        if (_style.TextIndent != 0f || _style.TextIndentPercent != 0f)
            return false;

        bool wrap = _style.Wraps && !float.IsPositiveInfinity(maxWidth);
        bool emergency = _style.OverflowWrap != OverflowWrap.Normal;
        int maxLines = _style.MaxLines > 0 ? _style.MaxLines : int.MaxValue;
        float limit = maxWidth + Epsilon;
        int segCount = _segmentCount;

        // 预检：若有硬换行或首个超宽词需紧急词内断行，直接交给通用路径保持 100% 边界一致性
        for (int i = 0; i < segCount; i++)
        {
            ref readonly var sg = ref _segments[i];
            if (sg.Mandatory) return false;
            if (wrap && emergency && sg.Width - sg.Hang > limit) return false;
        }

        if (_paintData is { Runs.Length: > 0 } prevPaint)
        {
            if (_directGlyphs is not null && _lines.Count == 1 && _layoutExtras is null)
                _reusableFastPaintData = prevPaint;
            else
                Extras.PrevPaintRuns = prevPaint.Runs;
        }
        _paintData = null;
        if (_layoutExtras is { } ex)
        {
            ex.SegmentPaintData = null;
            ex.SegmentBreaks = null;
            ex.RangeMaskData = null;
            ex.RangeMaskBreaks = null;
            ex.Ellipses?.Clear();
        }

        float above = Math.Max(_strutAbove, _items[0].Above);
        float below = Math.Max(_strutBelow, _items[0].Below);
        float lineHeight = above + below;

        int estLines = wrap && _segments[0].Width > 0
            ? Math.Min(segCount, Math.Max(4, (int)(segCount * 16f / Math.Max(16f, maxWidth)) + 4))
            : 1;
        _lines.Reset(estLines);
        _frags.Reset(estLines * 2);

        float widest = 0f;
        float y = 0f;
        int seg = 0;
        int lastUnitEnd = 0;
        while (seg < segCount && _lines.Count < maxLines)
        {
            int lineStart = _segments[seg].UnitStart;
            float w = 0f;
            int lastSeg = seg;
            bool hasContent = false;

            while (seg < segCount)
            {
                ref readonly var sg = ref _segments[seg];
                if (wrap && hasContent && w + sg.Width - sg.Hang > limit)
                    break;
                w += sg.Width;
                lastSeg = seg;
                if (!hasContent)
                {
                    for (int k = sg.UnitStart; k < sg.UnitEnd; k++)
                    {
                        if ((_units[k].Flags & UnitFlags.Removed) == 0) { hasContent = true; break; }
                    }
                }
                seg++;
            }

            ref readonly var endSg = ref _segments[lastSeg];
            int lineEnd = endSg.UnitEnd;
            lastUnitEnd = lineEnd;

            // 悬挂空白：通常只落在末段的尾部（endSg.HangStart..lineEnd），若跨过整段纯空白则向前补齐
            int hangStart = endSg.HangStart;
            float hangWidth = endSg.Hang;
            if (hangStart == endSg.UnitStart)
            {
                while (hangStart > lineStart && (_units[hangStart - 1].Flags & UnitFlags.Hang) != 0)
                {
                    hangStart--;
                    hangWidth += _units[hangStart].Advance;
                }
            }
            float contentWidth = Math.Max(0f, w - hangWidth);
            if (contentWidth > widest) widest = contentWidth;

            int fragStart = _frags.Count;
            if (hangStart > lineStart)
            {
                _frags.Add(new Frag
                {
                    Item = 0,
                    UnitStart = lineStart,
                    UnitEnd = hangStart,
                    Level = 0,
                    Hang = false,
                    Edge = 0,
                    X = 0f,
                    Width = contentWidth,
                });
            }
            if (hangStart < lineEnd)
            {
                _frags.Add(new Frag
                {
                    Item = 0,
                    UnitStart = hangStart,
                    UnitEnd = lineEnd,
                    Level = 0,
                    Hang = true,
                    Edge = 0,
                    X = contentWidth,
                    Width = hangWidth,
                });
            }
            int fragCount = _frags.Count - fragStart;
            int startOffset = _units[lineStart].Start;
            int endOffset = _units[lineEnd - 1].End;

            _lines.Add(new LineInfo
            {
                UnitStart = lineStart,
                UnitEnd = lineEnd,
                ContentEnd = lineEnd,
                HangStart = hangStart,
                LastContentUnit = hangStart - 1,
                StartOffset = startOffset,
                EndOffset = endOffset,
                EndNoBreak = endOffset,
                Width = contentWidth,
                HangWidth = hangWidth,
                X = 0f,
                Top = y,
                Height = lineHeight,
                Baseline = y + above,
                Above = above,
                Below = below,
                Indent = 0f,
                FragStart = fragStart,
                FragCount = fragCount,
                ParaLevel = 0,
                HardBreak = false,
                LastInParagraph = lineEnd == _unitCount,
                HasEllipsis = false,
            });
            y += lineHeight;
        }

        _exceeded = lastUnitEnd < _unitCount;
        _width = widest;
        _height = y;

        var align = _style.TextAlign;
        if (align is TextAlign.Center or TextAlign.Right or TextAlign.End)
        {
            float alignWidth = float.IsInfinity(maxWidth) ? widest : maxWidth;
            for (int i = 0; i < _lines.Count; i++)
            {
                ref var l = ref _lines[i];
                float free = alignWidth - l.Width;
                if (free > 0f) l.X = align == TextAlign.Center ? free * 0.5f : free;
            }
        }
        return true;
    }

    void LayoutLines(float maxWidth, System.Collections.Generic.List<(int Start, int End)> ranges)
    {
        if (_paintData is { Runs.Length: > 0 } prevPaint)
        {
            var extras = Extras;
            extras.PrevPaintRuns = prevPaint.Runs;
            if (prevPaint.ActiveRuns.Length is >= 2 and <= 32 && _unitCount <= 2048
                && _rich is null && _items.Length == 1 && _items[0].Level == 0
                && string.IsNullOrEmpty(_style.Ellipsis) && _style.TextAlign != TextAlign.Justify
                && prevPaint.Under.Length == 0 && prevPaint.Through.Length == 0 && prevPaint.Shadows.Length == 0)
                (extras.Reflow ??= new ReflowCache(_unitCount)).Remember(prevPaint);
        }
        _paintData = null;
        if (_layoutExtras is { } ex)
        {
            ex.SegmentPaintData = null;
            ex.SegmentBreaks = null;
            ex.RangeMaskData = null;
            ex.RangeMaskBreaks = null;
            ex.Ellipses?.Clear();
        }

        bool wrap = _style.Wraps && !float.IsPositiveInfinity(maxWidth);
        bool emergency = _style.OverflowWrap != OverflowWrap.Normal;
        int maxLines = _style.MaxLines > 0 ? _style.MaxLines : int.MaxValue;
        float indent = ResolveIndent(maxWidth);

        int u = BreakLines(ranges, maxWidth, maxLines, wrap, emergency, indent);
        // text-wrap: balance：保持行数不变、尽量缩小断行宽度（二分查找，次数固定），各行长度因此接近；对齐仍按原可用宽度
        if (_style.TextWrapStyle == TextWrapStyle.Balance && wrap && u >= _unitCount && ranges.Count >= 2
            && ranges.Count <= ParagraphStyle.MaxBalancedLines)
        {
            int lines = ranges.Count;
            float lo = 0, hi = maxWidth;
            for (int iter = 0; iter < 16 && hi - lo > 0.5f; iter++)
            {
                float mid = (lo + hi) / 2;
                int end = BreakLines(ranges, mid, lines + 1, wrap, emergency, indent);
                if (end >= _unitCount && ranges.Count <= lines) hi = mid;
                else lo = mid;
            }
            u = BreakLines(ranges, hi, maxLines, wrap, emergency, indent);
        }
        _exceeded = u < _unitCount;
        // 文本为空或以强制换行结束：末尾还有一个空行（插入点可以停在那里）
        if (!_exceeded && ranges.Count < maxLines && (_unitCount == 0 || (_units[_unitCount - 1].Flags & UnitFlags.HardBreak) != 0))
            ranges.Add((_unitCount, _unitCount));

        // 行数此时已知：行数组按恰好的大小准备；行片段数至少包含各样式项与间距标记，避免多样式段落在每次重排时从行数反复倍增扩容
        _lines.Reset(ranges.Count);
        int expectedFrags = ranges.Count + Math.Max(0, _items.Length - 1) + _edgeMarks.Length;
        // Wrapped lines often have a second fragment for hanging whitespace. Reusing
        // its existing capacity avoids shrinking and immediately growing the array.
        if (_items.Length == 1 && ranges.Count > 1)
            expectedFrags = Math.Max(expectedFrags, Math.Min(_frags.Capacity, ranges.Count * 2));
        _frags.Reset(expectedFrags);
        bool hasEllipsis = !string.IsNullOrEmpty(_style.Ellipsis);
        for (int i = 0; i < ranges.Count; i++)
        {
            var (s, e) = ranges[i];
            bool last = e == s || (_units[e - 1].Flags & UnitFlags.HardBreak) != 0 || e == _unitCount;
            float ind = LineIndent(ranges, i, indent);
            FinishLine(i, s, e, last, hasEllipsis && _exceeded && i == ranges.Count - 1, maxWidth - ind);
            _lines[_lines.Count - 1].Indent = ind;
        }
        PositionLines(maxWidth);
    }

    /// <summary>贪心断行，结果写入 <paramref name="ranges"/>（最多 <paramref name="maxLines"/> 行）；返回第一个没有放进任何行的单元。</summary>
    int BreakLines(System.Collections.Generic.List<(int Start, int End)> ranges, float width, int maxLines, bool wrap, bool emergency, float indent)
    {
        ranges.Clear();
        int u = 0, seg = 0;
        while (u < _unitCount && ranges.Count < maxLines)
        {
            int end = FindLineEnd(u, ref seg, width - LineIndent(ranges, ranges.Count, indent), wrap, emergency);
            ranges.Add((u, end));
            u = end;
        }
        return u;
    }

    /// <summary>
    /// <c>text-indent</c>：第 <paramref name="index"/> 行（<paramref name="ranges"/> 中已有前面各行）的缩进。首行缩进；<c>each-line</c> 时
    /// 强制换行之后的行也缩进；<c>hanging</c> 反转（其余各行缩进）。
    /// </summary>
    float LineIndent(System.Collections.Generic.List<(int Start, int End)> ranges, int index, float indent)
    {
        if (indent == 0) return 0;
        bool first = index == 0;
        if (!first && _style.IndentEachLine)
        {
            var (s, e) = ranges[index - 1];
            first = e > s && (_units[e - 1].Flags & UnitFlags.HardBreak) != 0;
        }
        return first != _style.HangingIndent ? indent : 0;
    }

    float ResolveIndent(float maxWidth)
    {
        float v = TextStyle.Sanitize(_style.TextIndent, -MaxFiniteWidth, MaxFiniteWidth);
        float pct = TextStyle.Sanitize(_style.TextIndentPercent, -1000, 1000);
        if (pct != 0 && !float.IsInfinity(maxWidth)) v += pct * maxWidth;
        return v;
    }

    void EnsureLayout(bool metricsOnly = false)
    {
        if (!_laidOut) Layout(float.PositiveInfinity);
        // 轻量度量读取不提交槽的试更新。混合帧回退仍需比较旧段落的固有宽度。
        else if (_pendingLiveText && !metricsOnly) Layout(_maxWidth);
    }

    /// <summary><see cref="Layout"/> 接受的最大有限宽度（逻辑像素）；更大的值按不限宽度处理。</summary>
    public const float MaxFiniteWidth = 1e9f;

    /// <summary>最近一次 <see cref="Layout"/> 的可用宽度（尚未布局时为 NaN）。</summary>
    public float MaxWidth => _maxWidth;

    /// <summary>实际占用宽度：最宽一行的内容宽度（不含悬挂的行尾空白）。</summary>
    public float Width
    {
        get
        {
            EnsureLayout(metricsOnly: true);
            return _width;
        }
    }

    /// <summary>全部行的总高度。</summary>
    public float Height
    {
        get
        {
            EnsureLayout(metricsOnly: true);
            return _height;
        }
    }

    public int LineCount
    {
        get
        {
            EnsureLayout(metricsOnly: true);
            return _lines.Count;
        }
    }

    /// <summary>是否因 <see cref="ParagraphStyle.MaxLines"/> 截断了内容。</summary>
    public bool DidExceedMaxLines
    {
        get
        {
            EnsureLayout(metricsOnly: true);
            return _exceeded;
        }
    }

    /// <summary>第一行基线的 y 坐标。空文本有一个按支柱（段落默认样式）度量的空行，基线取它。</summary>
    public float FirstBaseline
    {
        get
        {
            EnsureLayout(metricsOnly: true);
            return _lines[0].Baseline;
        }
    }

    /// <summary>
    /// 最后一行基线的 y 坐标（CSS inline-block 的基线）。空文本与 <see cref="FirstBaseline"/> 相同（同一个空行）；
    /// 以强制换行结束时是末尾空行的基线；被 <see cref="ParagraphStyle.MaxLines"/> 截断时是最后一个显示的行。
    /// </summary>
    public float LastBaseline
    {
        get
        {
            EnsureLayout(metricsOnly: true);
            return _lines[_lines.Count - 1].Baseline;
        }
    }

    public LineMetrics GetLine(int index)
    {
        EnsureLayout();
        if ((uint)index >= (uint)_lines.Count) throw new ArgumentOutOfRangeException(nameof(index));
        ref readonly var l = ref _lines[index];
        return new LineMetrics(index, l.StartOffset, l.EndOffset, l.EndNoBreak, l.HardBreak, ContentLeft(l), l.Width,
            l.Top, l.Height, l.Baseline, l.Above, l.Below);
    }

    static float ContentLeft(in LineInfo l) => l.X + ((l.ParaLevel & 1) != 0 ? l.HangWidth : 0);

    /// <summary>
    /// 第 <paramref name="index"/> 个占位盒的矩形。被最大行数或省略号截掉的占位盒返回空矩形。
    /// </summary>
    public Rect GetPlaceholderRect(int index)
    {
        EnsureLayout();
        if ((uint)index >= (uint)_placeholders.Length) throw new ArgumentOutOfRangeException(nameof(index));
        return _layoutExtras!.PlaceholderRects![index];
    }

    /// <summary>第 <paramref name="index"/> 个占位盒的样式（尺寸、对齐方式、基线与基线偏移）。</summary>
    public PlaceholderStyle GetPlaceholderStyle(int index)
    {
        if ((uint)index >= (uint)_placeholders.Length) throw new ArgumentOutOfRangeException(nameof(index));
        return _placeholders[index].Style;
    }

    // ------------------------------------------------------------------ 断行

    /// <summary>从单元 <paramref name="start"/> 开始的一行在哪个单元结束（贪心：尽量多放）。</summary>
    int FindLineEnd(int start, ref int seg, float maxWidth, bool wrap, bool emergency)
    {
        while (seg < _segmentCount && _segments[seg].UnitEnd <= start) seg++;
        float w = 0;
        int committed = start;
        bool content = false;
        for (; seg < _segmentCount; seg++)
        {
            ref readonly var sg = ref _segments[seg];
            int from = Math.Max(sg.UnitStart, start);
            float sw, hang;
            if (from == sg.UnitStart)
            {
                sw = sg.Width;
                hang = sg.Hang;
            }
            else
            {
                // 从段中间开始（上一行在此紧急断开）：用前缀和避免每行重新累加整段（长词逐行断开时会变成平方复杂度）
                sw = PrefixSum(from, sg.UnitEnd);
                hang = GlyphPrefixSum(Math.Max(from, sg.HangStart), sg.UnitEnd);
            }
            if (wrap && w + sw - hang > maxWidth + Epsilon)
            {
                // 放不下：在上一个断点处断开；本行还没有可见内容时，按 overflow-wrap 在字素簇之间紧急断开（不切开连字），否则溢出
                if (content) return committed;
                if (emergency)
                {
                    int limit = Math.Max(from, sg.HangStart);
                    float acc = w;
                    bool any = false;
                    int k = from;
                    while (k < limit)
                    {
                        int e = GlyphGroupEnd(k, limit);
                        float a = Outer(k);
                        for (int i = k + 1; i < e; i++) a += Outer(i);
                        if (any && acc + a > maxWidth + Epsilon) break;
                        acc += a;
                        for (; k < e; k++)
                            if ((_units[k].Flags & UnitFlags.Removed) == 0) any = true;
                    }
                    if (k < limit) return k;
                }
            }
            w += sw;
            committed = sg.UnitEnd;
            if (!content)
                for (int k = from; k < sg.UnitEnd && !content; k++) content = (_units[k].Flags & UnitFlags.Removed) == 0;
            if (sg.Mandatory)
            {
                seg++;
                return committed;
            }
        }
        return committed;
    }

    void FinishLine(int lineIndex, int start, int end, bool lastInParagraph, bool forceEllipsis, float maxWidth)
    {
        var line = new LineInfo
        {
            UnitStart = start,
            UnitEnd = end,
            StartOffset = start < _unitCount ? _units[start].Start : _sourceLength,
            LastInParagraph = lastInParagraph,
        };
        int ellipsisItem = -1;
        line.EndOffset = end > start ? _units[end - 1].End : line.StartOffset;
        line.HardBreak = end > start && (_units[end - 1].Flags & UnitFlags.HardBreak) != 0;
        line.EndNoBreak = line.HardBreak ? _units[end - 1].Start : line.EndOffset;
        line.ParaLevel = ParagraphLevelAt(line.StartOffset);

        int hangStart = end;
        while (hangStart > start && (_units[hangStart - 1].Flags & UnitFlags.Hang) != 0) hangStart--;
        float width = SumOuter(start, hangStart);
        float hangWidth = SumAdvance(hangStart, end);
        if (_edgeBefore is not null)
        {
            // 起止间距不悬挂：悬挂单元上的间距计入行宽；文本末尾空行上的间距
            for (int u = hangStart; u < end; u++) width += EdgesOf(u);
            if (start == _unitCount) width += TrailingEdges;
        }
        int contentEnd = end;

        // 省略号：超出最大行数时的最后一行，或宽于可用宽度的行
        float ellipsisWidth = 0;
        if (!string.IsNullOrEmpty(_style.Ellipsis) && (forceEllipsis || width > maxWidth + Epsilon))
        {
            int item = hangStart > start ? _pieces[_units[hangStart - 1].Piece].Item : start < _unitCount ? _pieces[_units[start].Piece].Item : -1;
            if (item >= 0 && _items[item].Placeholder >= 0) item = -1;
            var run = ShapeEllipsis(item, line.ParaLevel);
            ellipsisWidth = run.Width;
            float avail = maxWidth - ellipsisWidth;
            int k = hangStart;
            float w = width;
            while (true)
            {
                while (k > start && w > avail + Epsilon) w -= Outer(--k);
                while (k > start && (_units[k - 1].Flags & UnitFlags.Hang) != 0) k--;
                if (k == start || !CutNeedsReshaping(k) || TryReshapeCut(start, ref k, avail)) break;
                w = SumOuter(start, k);
            }
            contentEnd = hangStart = k;
            width = SumOuter(start, k) + ellipsisWidth;
            hangWidth = 0;
            line.HasEllipsis = true;
            ellipsisItem = item;
            RecordEllipsis(lineIndex, run, item);
        }
        line.ContentEnd = contentEnd;
        line.HangStart = hangStart;
        line.LastContentUnit = hangStart - 1;

        // 直接 ASCII 段落是单个 LTR 项，没有嵌入层级、占位盒和行内边距。
        // 上面已按单元顺序精确累加正文与悬挂空白，直接作为两个片段宽度，避免逐字重扫。
        if (_directGlyphs is not null && !_directGlyphsHasSkipped && _rich is null && _levels is null
            && _items.Length == 1 && _items[0].Level == 0 && line.ParaLevel == 0 && start < end && !line.HardBreak
            && string.IsNullOrEmpty(_style.Ellipsis) && _style.TextAlign != TextAlign.Justify)
        {
            line.FragStart = _frags.Count;
            if (start < hangStart)
                _frags.Add(new Frag { UnitStart = start, UnitEnd = hangStart, Width = width });
            if (hangStart < end)
                _frags.Add(new Frag { UnitStart = hangStart, UnitEnd = end, Width = hangWidth, Hang = true });
            line.FragCount = _frags.Count - line.FragStart;
            line.Width = width;
            line.HangWidth = hangWidth;
            line.Above = Math.Max(_strutAbove, _items[0].Above);
            line.Below = Math.Max(_strutBelow, _items[0].Below);
            // 与通用路径 topAligned == 0 的修正一致；零行高可能因上下半行舍入而得到负值。
            if (line.Above + line.Below < 0) line.Below = 0f - line.Above;
            line.Height = line.Above + line.Below;
            _lines.Add(line);
            return;
        }

        // UAX #9 L1：行尾（与制表符之前）的空白、隔离控制符等取段落层级
        int levelCount = _levels is null || contentEnd <= start ? 0 : _units[contentEnd - 1].End - line.StartOffset;
        Span<byte> lineLevels = levelCount <= 256 ? stackalloc byte[levelCount] : new byte[levelCount];
        if (levelCount > 0)
        {
            _levels.AsSpan(line.StartOffset, levelCount).CopyTo(lineLevels);
            BidiAlgorithm.ResetWhitespaceLevels(TextSpanOf(_text).Slice(line.StartOffset, levelCount), line.ParaLevel, lineLevels);
        }

        // 片段：同一 run、同一层级的连续单元；行尾悬挂的空白取段落层级。行内盒的起止间距在所胶合的单元前后各自成为片段
        line.FragStart = _frags.Count;
        bool edges = _edgeBefore is not null;
        for (int u = start; u < contentEnd;)
        {
            if (edges) AddEdgeFrag(u, SideBefore, start, contentEnd, hangStart, line.ParaLevel, lineLevels);
            int item = _pieces[_units[u].Piece].Item;
            bool hang = u >= hangStart;
            byte level = hang ? line.ParaLevel : UnitLevel(u, start, lineLevels);
            int v = u + 1;
            while (v < contentEnd && _pieces[_units[v].Piece].Item == item && (v >= hangStart) == hang
                && (hang || levelCount == 0 || UnitLevel(v, start, lineLevels) == level)
                && (!edges || (_edgeAfter![v - 1] == 0 && _edgeBefore![v] == 0)))
                v++;
            _frags.Add(new Frag
            {
                Item = item,
                UnitStart = u,
                UnitEnd = v,
                Level = level,
                Hang = hang,
                Width = SumAdvance(u, v),
            });
            if (edges) AddEdgeFrag(v - 1, SideAfter, start, contentEnd, hangStart, line.ParaLevel, lineLevels);
            u = v;
        }
        if (edges && start == _unitCount) AddEdgeFrag(start, SideBefore, start, contentEnd, hangStart, line.ParaLevel, lineLevels);
        if (line.HasEllipsis)
            _frags.Add(new Frag { Item = -1, UnitStart = contentEnd, UnitEnd = contentEnd, Level = line.ParaLevel, Width = ellipsisWidth });
        line.FragCount = _frags.Count - line.FragStart;

        // 两端对齐：把剩余空间平均分配到扩展点（词分隔符；东亚宽字符之间）
        if (_style.TextAlign == TextAlign.Justify && !lastInParagraph && !line.HasEllipsis && !float.IsInfinity(maxWidth) && width < maxWidth)
        {
            int count = 0;
            for (int u = start; u < hangStart; u++)
                if (IsJustificationOpportunity(u, line.LastContentUnit)) count++;
            if (count > 0)
            {
                line.JustifyExtra = (maxWidth - width) / count;
                for (int f = line.FragStart; f < line.FragStart + line.FragCount; f++)
                {
                    ref var fr = ref _frags[f];
                    if (fr.Hang) continue;
                    int opp = 0;
                    for (int u = fr.UnitStart; u < fr.UnitEnd; u++)
                        if (IsJustificationOpportunity(u, line.LastContentUnit)) opp++;
                    fr.Width += opp * line.JustifyExtra;
                }
                width = maxWidth;
            }
        }
        line.Width = width;
        line.HangWidth = hangWidth;

        ReorderFragments(line.FragStart, line.FragCount);

        // 竖直度量：支柱 + 各 run 的行内盒 + 占位盒
        float above = _strutAbove, below = _strutBelow;
        float topAligned = 0, bottomAligned = 0;
        for (int f = line.FragStart; f < line.FragStart + line.FragCount; f++)
        {
            if (_frags[f].Edge != 0) continue;
            int item = _frags[f].Item;
            if (item < 0)
            {
                item = ellipsisItem;
                if (item < 0) continue;
            }
            ref readonly var it = ref _items[item];
            if (it.Placeholder < 0)
            {
                above = Math.Max(above, it.Above);
                below = Math.Max(below, it.Below);
                continue;
            }
            var p = _placeholders[it.Placeholder].Style;
            // 参照基线 = 行基线上移 BaselineShift；盒顶部相对参照基线的位置见 PlaceholderTop
            float shift = p.BaselineShift;
            switch (p.Alignment)
            {
                case PlaceholderAlignment.Top:
                    topAligned = Math.Max(topAligned, p.Height);
                    break;
                case PlaceholderAlignment.Bottom:
                    bottomAligned = Math.Max(bottomAligned, p.Height);
                    break;
                default:
                {
                    float rise = shift + PlaceholderRise(item, p);
                    above = Math.Max(above, rise);
                    below = Math.Max(below, p.Height - rise);
                    break;
                }
            }
        }
        if (topAligned > above + below) below = topAligned - above;
        if (bottomAligned > above + below) above = bottomAligned - below;
        line.Above = above;
        line.Below = below;
        line.Height = above + below;
        _lines.Add(line);
    }

    /// <summary>单元 <paramref name="u"/> 的层级；<paramref name="lineLevels"/> 是从单元 <paramref name="lineStart"/> 起本行经 L1 重置的层级（可为空）。</summary>
    byte UnitLevel(int u, int lineStart, ReadOnlySpan<byte> lineLevels) =>
        lineLevels.IsEmpty ? _items[_pieces[_units[u].Piece].Item].Level : lineLevels[_units[u].Start - _units[lineStart].Start];

    /// <summary>在单元 <paramref name="k"/> 之前截断（其后接省略号）是否会留下不完整的字形：切开了连字，或切在阿拉伯式连写的词中间。</summary>
    bool CutNeedsReshaping(int k)
    {
        if (k <= 0 || k >= _unitCount) return false;
        if (IsInsideGlyph(k)) return true;
        ref readonly var item = ref _items[_pieces[_units[k - 1].Piece].Item];
        return item.Placeholder < 0 && (_units[k].Flags & (UnitFlags.Hang | UnitFlags.Placeholder)) == 0
            && Shaping.ShapePlan.KindOf(item.Script) == Shaping.ScriptShaperKind.Arabic;
    }

    /// <summary>
    /// 把截断处所在的词在 <paramref name="k"/> 之前的部分单独整形（其后没有可连写的字符），使最后一个字母取尾部 / 独立形式，被切开的连字重新选择字形。
    /// 新的字形可能更宽：放不进 <paramref name="avail"/>（从行首 <paramref name="start"/> 起算）时继续丢掉末尾的单元。
    /// 整个词都放不下时返回 false，<paramref name="k"/> 停在词首。改动只写进本布局自己的副本，下次布局前由 <see cref="RestoreShaping"/> 撤销。
    /// </summary>
    bool TryReshapeCut(int start, ref int k, float avail)
    {
        const int MaxAttempts = 32;   // 尾部形式只比中间形式宽几个单位，通常一两次就放得下
        int piece = _units[k - 1].Piece;
        int first = k - 1;
        while (first > start && _units[first - 1].Piece == piece) first--;
        var ex = Extras;
        if (ex.PristineUnits is null)
        {
            if (_style.OverflowWrap == OverflowWrap.Anywhere) _ = MinIntrinsicWidth;   // 惰性求值，取决于原来的单元
            ex.PristineUnits = _units;
            ex.PristinePieces = _pieces;
            ex.PieceCount = _pieces.Length;
            ex.PrevPaintRuns = null;   // 字形串按单元区间复用，截断处将不是同样的字形
            _units = _units.AsSpan(0, _unitCount).ToArray();
        }
        if (ex.PieceCount == _pieces.Length) Array.Resize(ref _pieces, _pieces.Length + Math.Max(1, ex.PieceCount / 4));
        int added = ex.PieceCount;
        int itemIndex = _pieces[piece].Item;
        ref readonly var item = ref _items[itemIndex];
        var info = _styles[item.Style];
        int p = _units[first].Start;
        bool joining = Shaping.ShapePlan.KindOf(item.Script) == Shaping.ScriptShaperKind.Arabic;
        avail -= SumOuter(start, first);
        for (int attempt = 0; k > first && attempt < MaxAttempts; attempt++, k--)
        {
            int q = _units[k - 1].End;
            var run = _engine.ShapeWord(TextMemoryOf(_shapeText).Slice(p, q - p), item.Face!, info.Size, (item.Level & 1) != 0,
                item.Script, info.Style.Locale, item.Variation, info.Features, joining ? ContextBefore(p) : default);
            _pieces[added] = new Piece { Start = p, End = q, Item = itemIndex, Run = run };
            for (int u = first; u < k; u++)
            {
                ref var unit = ref _units[u];
                unit.Piece = added;
                unit.GlyphStart = 0;
                unit.GlyphCount = 0;
                unit.Advance = 0;
            }
            AssignGlyphs(_units, first, k, run, p, q, item.Variation);
            for (int u = first; u < k; u++)
            {
                var flags = _units[u].Flags;   // 断行标志不变
                FinishUnit(ref _units[u], item, info);
                _units[u].Flags = flags;
            }
            if (SumOuter(first, k) <= avail + Epsilon)
            {
                ex.PieceCount++;
                return true;
            }
        }
        // 放弃这个词：还原它的单元
        int end = first;
        while (end < _unitCount && _units[end].Piece == added)
        {
            _units[end] = ex.PristineUnits![end];
            end++;
        }
        k = first;
        return false;
    }

    bool IsJustificationOpportunity(int u, int lastContentUnit)
    {
        var f = _units[u].Flags;
        return (f & UnitFlags.Space) != 0 || ((f & UnitFlags.Cjk) != 0 && u != lastContentUnit);
    }

    /// <summary>UAX #9 L2：按片段的层级排成视觉顺序（原地）。</summary>
    void ReorderFragments(int start, int count)
    {
        bool mixed = false;
        for (int f = start; f < start + count && !mixed; f++) mixed = _frags[f].Level != 0;
        if (!mixed || count == 0) return;
        Span<byte> levels = count <= 256 ? stackalloc byte[count] : new byte[count];
        Span<int> order = count <= 256 ? stackalloc int[count] : new int[count];
        for (int f = 0; f < count; f++) levels[f] = _frags[start + f].Level;
        BidiAlgorithm.ReorderVisual(levels, order);
        Span<Frag> copy = count <= 64 ? stackalloc Frag[count] : new Frag[count];
        _frags.AsSpan(start, count).CopyTo(copy);
        for (int f = 0; f < count; f++) _frags[start + f] = copy[order[f]];
    }

    ShapedRun ShapeEllipsis(int item, byte paraLevel)
    {
        var info = item >= 0 ? _styles[_items[item].Style] : _strutStyle;
        var face = item >= 0 ? _items[item].Face! : info.Primary;
        string text = _style.Ellipsis!;
        int first = -1;
        var chars = text.AsSpan();
        if (!Covers(face, chars, 0, chars.Length, ref first))
        {
            var fb = first >= 0 ? _engine.Fonts.Fallback(first, info.Query, info.Style.Locale) : null;
            int f2 = -1;
            if (fb != null && Covers(fb, chars, 0, chars.Length, ref f2)) face = fb;
            else if (text == ParagraphStyle.HorizontalEllipsis) text = "...";
        }
        var variation = item >= 0 && ReferenceEquals(face, _items[item].Face)
            ? _items[item].Variation
            : ReferenceEquals(face, info.Primary) ? info.PrimaryVariation : ResolveVariation(face, info.Style);
        return _engine.ShapeWord(text.AsMemory(), face, info.Size, (paraLevel & 1) != 0, Script.Common, info.Style.Locale,
            variation, info.Features);
    }

    /// <summary>
    /// 基线类对齐（除顶部 / 底部外）时占位盒顶部在参照基线之上的距离：baseline 为盒基线距顶部的距离；middle 为半个盒高加半个支柱 x 高度；
    /// text-top / text-bottom 取占位字符处文字样式首选字体的上升 / 下降（行内盒的内容区，CSS 2.1 §10.8.1）。
    /// </summary>
    float PlaceholderRise(int item, in PlaceholderStyle p)
    {
        switch (p.Alignment)
        {
            case PlaceholderAlignment.Middle:
                return p.Height / 2 + _strutXHeight / 2;
            case PlaceholderAlignment.TextTop:
            case PlaceholderAlignment.TextBottom:
            {
                var info = _styles[_items[item].Style];
                var m = OpenType.OpenTypeFace.MetricsFor(info.Primary, info.PrimaryVariation);
                float scale = m.GetScale(info.Size);
                return p.Alignment == PlaceholderAlignment.TextTop ? m.Ascender * scale : p.Height + m.Descender * scale;
            }
            default:
                return p.Baseline;
        }
    }

    void PositionLines(float maxWidth)
    {
        float widest = 0;
        for (int i = 0; i < _lines.Count; i++) widest = Math.Max(widest, Math.Max(0, _lines[i].Width + _lines[i].Indent));
        _width = widest;
        float y = 0;
        for (int i = 0; i < _lines.Count; i++)
        {
            ref var l = ref _lines[i];
            l.Top = y;
            l.Baseline = y + l.Above;
            y += l.Height;

            bool rtl = (l.ParaLevel & 1) != 0;
            float alignWidth = (float.IsInfinity(maxWidth) ? widest : maxWidth) - l.Indent;
            var align = _style.TextAlign;
            if (align == TextAlign.Justify) align = TextAlign.Start;
            if (align == TextAlign.Start) align = rtl ? TextAlign.Right : TextAlign.Left;
            else if (align == TextAlign.End) align = rtl ? TextAlign.Left : TextAlign.Right;
            float free = alignWidth - l.Width;
            float left;
            if (free < 0) left = rtl ? free : 0;   // 放不下时按行首对齐，向行尾方向溢出
            else
                left = align switch
                {
                    TextAlign.Right => free,
                    TextAlign.Center => free / 2,
                    _ => 0,
                };
            l.X = left - (rtl ? l.HangWidth : 0) + (rtl ? 0 : l.Indent);
            float x = 0;
            for (int f = l.FragStart; f < l.FragStart + l.FragCount; f++)
            {
                ref var fr = ref _frags[f];
                fr.X = x;
                x += fr.Width;
            }
        }
        _height = y;

        // 占位盒（绝大多数段落不含占位符，跳过零长度数组分配与双层遍历）
        if (_placeholders.Length == 0) return;
        var phRects = Extras.PlaceholderRects ??= new Rect[_placeholders.Length];
        Array.Clear(phRects, 0, phRects.Length);
        for (int i = 0; i < _lines.Count; i++)
        {
            ref readonly var l = ref _lines[i];
            for (int f = l.FragStart; f < l.FragStart + l.FragCount; f++)
            {
                ref readonly var fr = ref _frags[f];
                if (fr.Edge != 0 || fr.Item < 0 || _items[fr.Item].Placeholder < 0) continue;
                var p = _placeholders[_items[fr.Item].Placeholder].Style;
                float top = p.Alignment switch
                {
                    PlaceholderAlignment.Top => l.Top,
                    PlaceholderAlignment.Bottom => l.Top + l.Height - p.Height,
                    _ => l.Baseline - p.BaselineShift - PlaceholderRise(fr.Item, p),
                };
                phRects[_items[fr.Item].Placeholder] = new Rect(l.X + fr.X, top, p.Width, p.Height);
            }
        }
    }
}
