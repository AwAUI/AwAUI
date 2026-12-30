using System;
using System.Collections.Generic;

namespace AwAUI.Text;

// 行内盒（design/27 §3.3）：起止间距、占位尺寸更新与按区间 / 行内盒取行片段。
//
// 间距的模型：每个起止间距是一个「间距标记」，胶合在一个字素单元的逻辑之前或之后（单元的前后各有一组，组内按构建器中的先后排序）。
// 断行时标记的宽度计入所在单元（单元与标记之间不可断开，标记本身也不产生断点）；生成行片段时每组标记单独成为一个片段，
// 按 UAX #9 中性字符的规则取层级（两侧邻接单元层级的较小者，行首 / 行尾一侧取段落层级），随行内重排放到视觉位置。
public sealed partial class TextLayout
{
    const byte SideBefore = 0, SideAfter = 1;
    /// <summary>文本末尾、不与任何单元相邻的间距片段的 <see cref="Frag.Item"/>（空文本或以强制换行结束的文本末尾的空行盒）。</summary>
    const int TrailingEdgeItem = -2;

    readonly struct EdgeMark
    {
        public EdgeMark(int unit, byte side, int seq, int box, bool isEnd, float width)
        {
            Unit = unit;
            Side = side;
            Seq = seq;
            Box = box;
            IsEnd = isEnd;
            Width = width;
        }

        /// <summary>胶合的单元；<see cref="SideBefore"/> 时可以等于单元数（文本末尾）。</summary>
        public int Unit { get; }
        public byte Side { get; }
        /// <summary>构建器中的事件序号：同一组内的逻辑顺序。</summary>
        public int Seq { get; }
        public int Box { get; }
        /// <summary>是行内盒的结束间距（否则是起始间距）。</summary>
        public bool IsEnd { get; }
        public float Width { get; }
    }

    /// <summary>构建时压入的行内盒数量（<see cref="ParagraphBuilder.PushStyle(TextStyle, InlineBoxEdges)"/>）。</summary>
    public int InlineBoxCount => _boxes.Length;

    /// <summary>第 <paramref name="box"/> 个行内盒的文本范围。</summary>
    public TextRange GetInlineBoxRange(int box)
    {
        if ((uint)box >= (uint)_boxes.Length) throw new ArgumentOutOfRangeException(nameof(box));
        return new TextRange(_boxes[box].Start, _boxes[box].End);
    }

    /// <summary>单元宽度：自身前进量 + 胶合在它前后的起止间距。</summary>
    float Outer(int u) => _edgeBefore is null ? _units[u].Advance : _units[u].Advance + _edgeBefore[u] + _edgeAfter![u];

    float EdgesOf(int u) => _edgeBefore is null ? 0 : _edgeBefore[u] + _edgeAfter![u];

    /// <summary>文本末尾空行上的间距（只有空文本或以强制换行结束时非零）。</summary>
    float TrailingEdges => _edgeBefore is null ? 0 : _edgeBefore[_unitCount];

    bool IsRemovedUnit(int u) => (_units[u].Flags & UnitFlags.Removed) != 0;

    bool IsHardBreakUnit(int u) => (_units[u].Flags & UnitFlags.HardBreak) != 0;

    /// <summary>偏移 <paramref name="offset"/> 处的单元边界：第一个起点不早于它的单元（簇内的偏移归到该簇之后）。</summary>
    int UnitBoundary(int offset)
    {
        if (offset >= _sourceLength) return _unitCount;
        if (offset <= 0) return 0;
        int u = UnitOfChar(offset);
        return _units[u].Start == offset ? u : u + 1;
    }

    // ------------------------------------------------------------------ 间距的锚定

    /// <summary>
    /// 把每个行内盒的起止间距胶合到单元上：
    /// <list type="bullet">
    /// <item>盒内有可见单元（未被空白折叠移除）时，起始间距在第一个可见单元之前，结束间距在最后一个之后。</item>
    /// <item>没有可见单元的盒（空元素、只含折叠空白）的两个标记各自按位置胶合：其后的外层盒的结束间距胶合在前一个可见单元上时
    /// 随之向后胶合（保持嵌套顺序），否则向前胶合到下一个可见单元（或强制换行符）；都没有时胶合到上一个，再没有时落在文本末尾。
    /// 不跨过强制换行向后胶合。</item>
    /// </list>
    /// </summary>
    void AnchorInlineBoxEdges(out EdgeMark[] marks, out float[]? before, out float[]? after)
    {
        before = after = null;
        if (_boxes.Length == 0)
        {
            marks = Array.Empty<EdgeMark>();
            return;
        }
        int n = _unitCount;
        var list = new List<EdgeMark>(_boxes.Length * 2);
        int[]? lastEndSeq = null;   // 每个单元：胶合在它之后的（有内容的盒的）结束标记的最大序号
        List<int>? empty = null;
        for (int b = 0; b < _boxes.Length; b++)
        {
            ref readonly var box = ref _boxes[b];
            int ub = UnitBoundary(box.Start), ue = UnitBoundary(Math.Max(box.Start, box.End));
            int first = ub;
            while (first < ue && IsRemovedUnit(first)) first++;
            if (first >= ue)
            {
                (empty ??= new List<int>()).Add(b);
                continue;
            }
            int last = ue - 1;
            while (IsRemovedUnit(last)) last--;
            list.Add(new EdgeMark(first, SideBefore, box.StartSeq, b, false, box.Edges.Start));
            list.Add(new EdgeMark(last, SideAfter, box.EndSeq, b, true, box.Edges.End));
            lastEndSeq ??= new int[n];
            lastEndSeq[last] = Math.Max(lastEndSeq[last], box.EndSeq);
        }
        if (empty is not null)
            foreach (int b in empty)
            {
                ref readonly var box = ref _boxes[b];
                list.Add(AnchorEmpty(UnitBoundary(box.Start), box.StartSeq, b, false, box.Edges.Start, lastEndSeq));
                list.Add(AnchorEmpty(UnitBoundary(Math.Max(box.Start, box.End)), box.EndSeq, b, true, box.Edges.End, lastEndSeq));
            }
        list.Sort(static (x, y) => x.Unit != y.Unit ? x.Unit.CompareTo(y.Unit) : x.Side != y.Side ? x.Side.CompareTo(y.Side) : x.Seq.CompareTo(y.Seq));
        marks = list.ToArray();

        bool any = false;
        foreach (var m in marks) any |= m.Width != 0;
        if (!any) return;
        before = new float[n + 1];
        after = new float[n + 1];
        foreach (var m in marks)
        {
            if (m.Side == SideBefore) before[m.Unit] += m.Width;
            else after[m.Unit] += m.Width;
        }
    }

    EdgeMark AnchorEmpty(int boundary, int seq, int box, bool isEnd, float width, int[]? lastEndSeq)
    {
        int n = _unitCount;
        int x = -1;
        for (int u = boundary - 1; u >= 0 && !IsHardBreakUnit(u); u--)
            if (!IsRemovedUnit(u))
            {
                x = u;
                break;
            }
        int y = -1;
        for (int u = boundary; u < n; u++)
            if (!IsRemovedUnit(u) || IsHardBreakUnit(u))
            {
                y = u;
                break;
            }
        if (x >= 0 && lastEndSeq is not null && lastEndSeq[x] > seq) return new EdgeMark(x, SideAfter, seq, box, isEnd, width);
        if (y >= 0) return new EdgeMark(y, SideBefore, seq, box, isEnd, width);
        if (x >= 0) return new EdgeMark(x, SideAfter, seq, box, isEnd, width);
        if (n > 0 && !IsHardBreakUnit(n - 1)) return new EdgeMark(n - 1, SideAfter, seq, box, isEnd, width);
        return new EdgeMark(n, SideBefore, seq, box, isEnd, width);
    }

    /// <summary>
    /// 一组间距（单元 <paramref name="unit"/> 之前或之后）的行片段：层级按中性字符取两侧邻接单元（本行内的有效层级；行首 / 行尾外取段落层级）的较小者，
    /// 所以随所在的方向片段一起重排，处在不同方向的边界上时取外层（嵌入）方向。总宽为 0 时不生成。
    /// </summary>
    /// <param name="lineLevels">本行各字符经 L1 重置后的层级（下标从行首起；纯从左到右的段落为空）。</param>
    void AddEdgeFrag(int unit, byte side, int lineStart, int contentEnd, int hangStart, byte paraLevel, ReadOnlySpan<byte> lineLevels)
    {
        float w = side == SideBefore ? _edgeBefore![unit] : _edgeAfter![unit];
        if (w == 0) return;
        int a = side == SideBefore ? unit - 1 : unit;
        int b = side == SideBefore ? unit : unit + 1;
        byte level = Math.Min(EdgeLevel(a, lineStart, contentEnd, hangStart, paraLevel, lineLevels), EdgeLevel(b, lineStart, contentEnd, hangStart, paraLevel, lineLevels));
        _frags.Add(new Frag
        {
            Item = unit < _unitCount ? _pieces[_units[unit].Piece].Item : TrailingEdgeItem,
            UnitStart = unit,
            UnitEnd = unit,
            Level = level,
            Width = w,
            Edge = (byte)(side + 1),
        });
    }

    byte EdgeLevel(int k, int lineStart, int contentEnd, int hangStart, byte paraLevel, ReadOnlySpan<byte> lineLevels) =>
        k < lineStart || k >= contentEnd || k >= hangStart ? paraLevel : UnitLevel(k, lineStart, lineLevels);

    // ------------------------------------------------------------------ 占位尺寸更新

    /// <summary>
    /// 返回占位盒换成 <paramref name="sizes"/>（按序号，数量必须等于 <see cref="PlaceholderCount"/>）的新布局：共享本布局的分段、双向分析、
    /// 字体回退与整形结果，只更新占位盒的宽高与基线（对齐方式与基线偏移不变），断行在新布局的 <see cref="Layout"/> 中重新进行。本对象不变。
    /// 结果与用这些尺寸从头构建的布局完全相同（断行、行度量、占位矩形、绘制命令）。用于原子行内盒的尺寸随可用宽度变化（收缩适应）的场合。
    /// </summary>
    public TextLayout WithPlaceholderSizes(ReadOnlySpan<PlaceholderSize> sizes)
    {
        if (sizes.Length != _placeholders.Length)
            throw new ArgumentException($"Expected {_placeholders.Length} placeholder sizes, got {sizes.Length}.", nameof(sizes));
        var runs = new PlaceholderRun[_placeholders.Length];
        for (int i = 0; i < runs.Length; i++)
        {
            var old = _placeholders[i];
            var s = sizes[i];
            runs[i] = new PlaceholderRun(old.Offset, new PlaceholderStyle(s.Width, s.Height, old.Style.Alignment, s.Baseline, old.Style.BaselineShift));
        }
        return new TextLayout(this, runs);
    }

    /// <summary>
    /// 返回行内盒的起止间距换成 <paramref name="edges"/>（按序号，数量必须等于 <see cref="InlineBoxCount"/>）的新布局：与
    /// <see cref="WithPlaceholderSizes"/> 一样共享本布局的整形结果，只重新锚定间距并在新布局的 <see cref="Layout"/> 中重新断行。本对象不变；
    /// 间距都相同时返回本对象。结果与用这些间距从头构建的布局完全相同。用于百分比间距随包含块宽度变化（CSS 的百分比内边距 / 外边距）。
    /// </summary>
    public TextLayout WithInlineBoxEdges(ReadOnlySpan<InlineBoxEdges> edges)
    {
        if (edges.Length != _boxes.Length)
            throw new ArgumentException($"Expected {_boxes.Length} inline box edges, got {edges.Length}.", nameof(edges));
        bool same = true;
        for (int i = 0; same && i < edges.Length; i++) same = _boxes[i].Edges.Equals(edges[i]);
        if (same) return this;
        var boxes = new InlineBoxRun[_boxes.Length];
        for (int i = 0; i < boxes.Length; i++) boxes[i] = _boxes[i].WithEdges(edges[i]);
        return new TextLayout(this, boxes);
    }

    /// <summary>复制构造：共享整形结果与占位盒，换上新的行内盒间距，重新锚定间距并重算断行段。</summary>
    TextLayout(TextLayout source, InlineBoxRun[] boxes)
        : this(source, source._style, source._spanList, source._styles, source._strutStyle, boxes)
    {
        var r = EnsureRich();
        AnchorInlineBoxEdges(out r.EdgeMarks, out r.EdgeBefore, out r.EdgeAfter);
        r.BoxMarks = null;
        _segments = BuildSegments();
        _segmentCount = _segments.Length;
        if (_layoutExtras is { } ex) { ex.Prefix = null; ex.GlyphPrefix = null; }
        _minIntrinsic = _maxIntrinsic = float.NaN;
    }

    /// <summary>复制构造：共享整形结果，换上新的占位盒（偏移相同），重算占位单元的前进量与断行段。</summary>
    TextLayout(TextLayout source, PlaceholderRun[] placeholders)
        : this(source, source._style, source._spanList, source._styles, source._strutStyle, source._boxes)
    {
        // 若与 source 共享同一个 RichData，先克隆再写入新占位数组，保证 source 不可变
        if (ReferenceEquals(_rich, source._rich))
            _rich = source._rich?.Clone() ?? new RichData();
        EnsureRich().Placeholders = placeholders;
        var units = new Unit[source._unitCount];
        Array.Copy(_units, units, source._unitCount);
        for (int i = 0; i < _items.Length; i++)
        {
            int p = _items[i].Placeholder;
            if (p >= 0) units[UnitOfChar(_items[i].Start)].Advance = placeholders[p].Style.Width;
        }
        _units = units;
        _unitCount = units.Length;
        _segments = BuildSegments();
        _segmentCount = _segments.Length;
        if (_layoutExtras is { } ex) { ex.Prefix = null; ex.GlyphPrefix = null; }
        _minIntrinsic = _maxIntrinsic = float.NaN;
    }

    // ------------------------------------------------------------------ 行片段

    /// <summary>
    /// 区间 <paramref name="range"/> 的行片段，按行、再按视觉顺序追加到 <paramref name="result"/>：每个视觉上连续的部分一项（双向文本中同一行可能有多项）。
    /// 水平范围含片段上属于该区间的起止间距（文本范围包含在区间内的行内盒的间距；区间末尾处的空行内盒不算）；
    /// 竖直范围按区间起点处字符的样式计算（行内盒的上下沿含半行距，内容区不含）。被折叠的空白与行尾悬挂的空白不计入片段。
    /// </summary>
    public void GetRangeFragments(TextRange range, IList<LineFragment> result)
    {
        if (result is null) throw new ArgumentNullException(nameof(result));
        EnsureLayout();
        int min = ClampOffset(range.Min), max = ClampOffset(range.Max);
        CollectFragments(min, max, -1, GetStyleAt(min), result);
    }

    /// <summary>
    /// 第 <paramref name="box"/> 个行内盒（<see cref="ParagraphBuilder.PushStyle(TextStyle, InlineBoxEdges)"/> 的返回值）的行片段：
    /// 与 <see cref="GetRangeFragments"/> 相同，但间距按盒的嵌套关系归属（本盒与其后代的间距属于它，与它范围相同的外层盒的不属于），
    /// <see cref="LineFragment.StartEdge"/> / <see cref="LineFragment.EndEdge"/> 只计本盒自己的间距，竖直范围按盒的样式计算。
    /// 没有可见内容且间距为 0 的盒返回其位置处的一个零宽片段。
    /// </summary>
    public void GetInlineBoxFragments(int box, IList<LineFragment> result)
    {
        if (result is null) throw new ArgumentNullException(nameof(result));
        if ((uint)box >= (uint)_boxes.Length) throw new ArgumentOutOfRangeException(nameof(box));
        EnsureLayout();
        ref readonly var b = ref _boxes[box];
        CollectFragments(b.Start, Math.Max(b.Start, b.End), box, b.Style, result);
    }

    /// <summary>片段收集中的一项（逻辑位置用于判断起始 / 结束片段）。</summary>
    struct FragmentBuilder
    {
        public int Line;
        public float Left, Right, StartEdge, EndEdge;
        public int RangeMin, RangeMax;
        public byte MinLevel;
        public long MinKey, MaxKey;
        public int MinSeq, MaxSeq;
    }

    /// <summary>片段中一个部分的逻辑位置：单元前的标记 &lt; 单元 &lt; 单元后的标记，同组标记按序号。</summary>
    static bool KeyLess(long a, int aSeq, long b, int bSeq) => a != b ? a < b : aSeq < bSeq;

    /// <summary>片段收集的线程内复用缓冲（每次查询一个；几何与绘制对每个行内盒都要查询，原来每次新建并逐步扩容）。</summary>
    [ThreadStatic] static List<FragmentBuilder>? t_fragmentBuilders;

    void CollectFragments(int min, int max, int box, TextStyle style, IList<LineFragment> result)
    {
        var frags = t_fragmentBuilders ?? new List<FragmentBuilder>();
        t_fragmentBuilders = null;
        try
        {
            CollectFragments(min, max, box, style, result, frags);
        }
        finally
        {
            frags.Clear();
            if (frags.Capacity <= 1024) t_fragmentBuilders = frags;
        }
    }

    void CollectFragments(int min, int max, int box, TextStyle style, IList<LineFragment> result, List<FragmentBuilder> frags)
    {
        // 需要访问的单元范围：区间内的单元与属于它的间距标记所胶合的单元
        int uLo = int.MaxValue, uHi = -1;
        if (min < max)
        {
            uLo = UnitOfChar(min);
            uHi = UnitOfChar(max - 1);
        }
        if (_edgeMarks.Length > 0)
        {
            if (box >= 0)
            {
                var bm = BoxMarks();
                for (int k = box; k <= _boxes[box].SubtreeEnd; k++)
                {
                    uLo = Math.Min(uLo, _edgeMarks[bm[2 * k]].Unit);
                    uHi = Math.Max(uHi, _edgeMarks[bm[2 * k + 1]].Unit);
                }
            }
            else
                foreach (var m in _edgeMarks)
                    if (MarkInRange(m, min, max))
                    {
                        uLo = Math.Min(uLo, m.Unit);
                        uHi = Math.Max(uHi, m.Unit);
                    }
        }

        var info = InfoForStyle(style);
        ComputeVerticalMetrics(info, info.Primary, info.PrimaryVariation, out float above, out float below);
        var fm = OpenType.OpenTypeFace.MetricsFor(info.Primary, info.PrimaryVariation);
        float scale = fm.GetScale(info.Size);
        float ascent = fm.Ascender * scale, descent = -fm.Descender * scale;
        float shift = TextStyle.Sanitize(info.Style.BaselineShift, -TextStyle.MaxFontSize, TextStyle.MaxFontSize);

        if (uHi >= 0)
        {
            var cur = new FragmentBuilder();
            bool open = false;
            for (int li = 0; li < _lines.Count; li++)
            {
                ref readonly var l = ref _lines[li];
                if (l.UnitEnd < uLo || l.UnitStart > uHi) continue;
                for (int f = l.FragStart; f < l.FragStart + l.FragCount; f++)
                {
                    ref readonly var fr = ref _frags[f];
                    float x = l.X + fr.X;
                    bool rtl = (fr.Level & 1) != 0;
                    if (fr.Edge != 0)
                    {
                        byte side = (byte)(fr.Edge - 1);
                        int g0 = FirstMark(fr.UnitStart, side), g1 = g0;
                        while (g1 < _edgeMarks.Length && _edgeMarks[g1].Unit == fr.UnitStart && _edgeMarks[g1].Side == side) g1++;
                        int offset = fr.UnitStart >= _unitCount ? _sourceLength
                            : side == SideBefore ? _units[fr.UnitStart].Start : _units[fr.UnitStart].End;
                        long key = (long)fr.UnitStart * 3 + (side == SideBefore ? 0 : 2);
                        for (int i = 0; i < g1 - g0; i++)
                        {
                            ref readonly var m = ref _edgeMarks[rtl ? g1 - 1 - i : g0 + i];
                            bool member = box >= 0 ? m.Box >= box && m.Box <= _boxes[box].SubtreeEnd : MarkInRange(m, min, max);
                            float se = 0, ee = 0;
                            if (member)
                            {
                                bool own = box >= 0 ? m.Box == box : m.IsEnd ? _boxes[m.Box].End == max : _boxes[m.Box].Start == min;
                                if (own)
                                {
                                    if (m.IsEnd) ee = m.Width;
                                    else se = m.Width;
                                }
                            }
                            Piece(li, x, m.Width, member, fr.Level, offset, offset, key, m.Seq, se, ee);
                            x += m.Width;
                        }
                        continue;
                    }
                    if (fr.Item < 0)
                    {
                        Piece(li, x, fr.Width, false, fr.Level, 0, 0, 0, 0, 0, 0);   // 省略号
                        continue;
                    }
                    int count = fr.UnitEnd - fr.UnitStart;
                    for (int i = 0; i < count; i++)
                    {
                        int u = rtl ? fr.UnitEnd - 1 - i : fr.UnitStart + i;
                        float w = UnitWidth(l, u);
                        // 折叠掉的空白、换行符与行尾悬挂的空白透明：既不属于片段也不分隔片段（CSS Text 3 §4.1.2 行尾空白移除）
                        if (!fr.Hang && !IsRemovedUnit(u))
                        {
                            ref readonly var unit = ref _units[u];
                            bool member = unit.Start < max && unit.End > min;
                            Piece(li, x, w, member, fr.Level, unit.Start, unit.End, (long)u * 3 + 1, 0, 0, 0);
                        }
                        x += w;
                    }
                }
                Close();
            }

            void Piece(int line, float x, float w, bool member, byte level, int start, int end, long key, int seq, float se, float ee)
            {
                if (!member)
                {
                    if (w != 0) Close();
                    return;
                }
                float a = Math.Min(x, x + w), b = Math.Max(x, x + w);
                if (!open)
                {
                    cur = new FragmentBuilder
                    {
                        Line = line, Left = a, Right = b, RangeMin = start, RangeMax = end, MinLevel = level,
                        MinKey = key, MinSeq = seq, MaxKey = key, MaxSeq = seq,
                    };
                    open = true;
                }
                else
                {
                    cur.Left = Math.Min(cur.Left, a);
                    cur.Right = Math.Max(cur.Right, b);
                    cur.RangeMin = Math.Min(cur.RangeMin, start);
                    cur.RangeMax = Math.Max(cur.RangeMax, end);
                    if (level < cur.MinLevel) cur.MinLevel = level;
                    if (KeyLess(key, seq, cur.MinKey, cur.MinSeq))
                    {
                        cur.MinKey = key;
                        cur.MinSeq = seq;
                    }
                    if (KeyLess(cur.MaxKey, cur.MaxSeq, key, seq))
                    {
                        cur.MaxKey = key;
                        cur.MaxSeq = seq;
                    }
                }
                cur.StartEdge += se;
                cur.EndEdge += ee;
            }

            void Close()
            {
                if (!open) return;
                frags.Add(cur);
                open = false;
            }
        }

        if (frags.Count == 0)
        {
            // 没有可见内容、间距为 0 的行内盒：在它的位置给出一个零宽片段（被截断的部分除外）
            if (box < 0 || _exceeded) return;
            var pos = new TextPosition(min);
            int li = LineIndexOf(pos);
            if (_lines[li].HasEllipsis) return;
            float x = GetCaretRect(pos).X;
            frags.Add(new FragmentBuilder { Line = li, Left = x, Right = x, RangeMin = min, RangeMax = min, MinLevel = _lines[li].ParaLevel });
        }

        int first = 0, last = 0;
        for (int i = 1; i < frags.Count; i++)
        {
            if (KeyLess(frags[i].MinKey, frags[i].MinSeq, frags[first].MinKey, frags[first].MinSeq)) first = i;
            if (KeyLess(frags[last].MaxKey, frags[last].MaxSeq, frags[i].MaxKey, frags[i].MaxSeq)) last = i;
        }
        for (int i = 0; i < frags.Count; i++)
        {
            var c = frags[i];
            ref readonly var l = ref _lines[c.Line];
            float baseline = l.Baseline - shift;
            result.Add(new LineFragment(c.Line, new TextRange(c.RangeMin, c.RangeMax), c.Left, c.Right, c.StartEdge, c.EndEdge, (c.MinLevel & 1) != 0,
                l.Top, l.Top + l.Height, l.Baseline, baseline - above, baseline + below, baseline - ascent, baseline + descent, i == first, i == last));
        }
    }

    /// <summary>区间查询中标记是否属于区间：标记所属行内盒的文本范围在区间内（区间末尾处的空盒除外，空区间时包含该位置的空盒）。</summary>
    bool MarkInRange(in EdgeMark m, int min, int max)
    {
        ref readonly var b = ref _boxes[m.Box];
        return b.Start >= min && b.End <= max && (b.Start < max || min == max);
    }

    /// <summary>（单元、前 / 后）这一组标记在 <see cref="_edgeMarks"/> 中的第一个下标（二分查找）。</summary>
    int FirstMark(int unit, byte side)
    {
        int lo = 0, hi = _edgeMarks.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            ref readonly var m = ref _edgeMarks[mid];
            if (m.Unit < unit || (m.Unit == unit && m.Side < side)) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    int[] BoxMarks()
    {
        var r = EnsureRich();
        if (r.BoxMarks is { } cached) return cached;
        var bm = new int[r.Boxes.Length * 2];
        for (int i = 0; i < r.EdgeMarks.Length; i++) bm[2 * r.EdgeMarks[i].Box + (r.EdgeMarks[i].IsEnd ? 1 : 0)] = i;
        return r.BoxMarks = bm;
    }

    /// <summary>样式的度量信息：段落默认样式、已用于文本的样式直接复用，其余（如空行内盒的样式）现算。</summary>
    StyleInfo InfoForStyle(TextStyle s)
    {
        if (ReferenceEquals(s, _style.TextStyle)) return _strutStyle;
        int k = StyleIndexOf(s);
        return k >= 0 ? _styles[k] : CreateStyleInfo(s);
    }
}
