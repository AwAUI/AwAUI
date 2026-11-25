using System;

namespace AwAUI.Layout;

/// <summary>
/// 折叠边框模型的一段格线：冲突解决（CSS 2.1 §17.6.2.1）胜出的边框。<see cref="Source"/> 是提供它的节点（单元格、行、行组、列、列组或表格），
/// <see cref="Side"/> 是该节点的哪条物理边——绘制时按来源元素那条边的颜色与样式画出。
/// </summary>
public readonly struct CollapsedBorderSegment
{
    internal CollapsedBorderSegment(float width, TableBorderStyle style, LayoutNode? source, TableBorderSide side, TableBorderOrigin origin)
    {
        Width = width;
        Style = style;
        Source = source;
        Side = side;
        Origin = origin;
    }

    /// <summary>格线宽度（逻辑像素；hidden / none 为 0）。</summary>
    public float Width { get; }
    public TableBorderStyle Style { get; }
    public LayoutNode? Source { get; }
    public TableBorderSide Side { get; }
    public TableBorderOrigin Origin { get; }

    /// <summary>是否需要绘制：宽度大于 0 且样式不是 none / hidden。</summary>
    public bool IsVisible => Width > 0 && Style is not (TableBorderStyle.None or TableBorderStyle.Hidden);

    /// <summary>
    /// 按冲突解决的顺序是否优于 <paramref name="other"/>：更宽者胜；同宽按样式优先级（double &gt; solid &gt; dashed &gt; dotted &gt; ridge &gt; outset
    /// &gt; groove &gt; inset &gt; none）；再按来源（单元格 &gt; 行 &gt; 行组 &gt; 列 &gt; 列组 &gt; 表格）。完全相同时返回 false（先出现者——靠左 / 靠上——胜）。
    /// hidden 不经这里比较（它压制所有边框）。
    /// </summary>
    public bool Beats(in CollapsedBorderSegment other) =>
        Width > other.Width || (Width == other.Width && (Style > other.Style || (Style == other.Style && Origin > other.Origin)));
}

/// <summary>
/// 折叠边框模型的表格（<see cref="LayoutStyle.BorderCollapse"/>）解决后的格线（design/27 §5.2 第 4 项，表格第 1 期）。
/// 网格有 <see cref="RowCount"/> 行、<see cref="ColumnCount"/> 列：横线 <c>0..RowCount</c>（第 r 条在第 r 行之上），每条横线按列分为
/// <see cref="ColumnCount"/> 段；竖线 <c>0..ColumnCount</c>（第 c 条在逻辑第 c 列的起始侧，rtl 时在右），每条竖线按行分为 <see cref="RowCount"/> 段。
/// 跨行 / 跨列单元格内部的段不存在（宽度 0、样式 none）。格线位置是线的中心，相对表格边框盒；
/// <see cref="SnappedColumnLine"/> / <see cref="SnappedRowLine"/> 是与单元格的边一样按绝对坐标对齐后、相对表格对齐边框盒的位置。
/// </summary>
public sealed class TableCollapsedBorders
{
    internal int _rows, _cols;
    internal float[] _colLines = Array.Empty<float>(), _rowLines = Array.Empty<float>();
    internal float[] _snapCols = Array.Empty<float>(), _snapRows = Array.Empty<float>();
    internal CollapsedBorderSegment[] _h = Array.Empty<CollapsedBorderSegment>(), _v = Array.Empty<CollapsedBorderSegment>();
    internal float _maxWidth;
    internal bool _snapValid;

    public int RowCount => _rows;
    public int ColumnCount => _cols;

    /// <summary>所有格线中最宽的宽度（绘制溢出表格边框盒的估计上限：后面的行可能有更宽的两侧格线）。</summary>
    public float MaxWidth => _maxWidth;

    /// <summary>第 <paramref name="line"/> 条竖线中心的 x（表格边框盒坐标，未对齐）。</summary>
    public float ColumnLine(int line) => _colLines[line];

    /// <summary>第 <paramref name="line"/> 条横线中心的 y（表格边框盒坐标，未对齐）。</summary>
    public float RowLine(int line) => _rowLines[line];

    /// <summary>第 <paramref name="line"/> 条竖线中心对齐到设备像素后的 x（相对表格对齐后的边框盒；<see cref="LayoutEngine.RoundToPixels"/> 之后有效）。</summary>
    public float SnappedColumnLine(int line) => _snapCols[line];

    /// <summary>第 <paramref name="line"/> 条横线中心对齐到设备像素后的 y（相对表格对齐后的边框盒）。</summary>
    public float SnappedRowLine(int line) => _snapRows[line];

    /// <summary>横线 <paramref name="line"/>（0..RowCount）上第 <paramref name="column"/> 列的一段。</summary>
    public CollapsedBorderSegment Horizontal(int line, int column) => _h[line * _cols + column];

    /// <summary>竖线 <paramref name="line"/>（0..ColumnCount）上第 <paramref name="row"/> 行的一段。</summary>
    public CollapsedBorderSegment Vertical(int line, int row) => _v[line * _rows + row];

    /// <summary>
    /// 按表格的绝对位置对齐格线（与 <c>RoundNode</c> 对单元格的处理相同：相对表格边框盒的位置由设备像素序号之差换算，与表格的绝对位置无关）；
    /// <paramref name="devLeft"/> / <paramref name="devTop"/> 是表格边框盒左上角对齐到的设备像素序号。返回对齐结果是否变化。
    /// </summary>
    internal bool Snap(float absX, float absY, float devLeft, float devTop, float scale)
    {
        bool changed = !_snapValid;
        _snapValid = true;
        if (_snapCols.Length != _colLines.Length)
        {
            _snapCols = new float[_colLines.Length];
            changed = true;
        }
        if (_snapRows.Length != _rowLines.Length)
        {
            _snapRows = new float[_rowLines.Length];
            changed = true;
        }
        for (int i = 0; i < _colLines.Length; i++)
        {
            float v = (LayoutEngine.DevicePixel(absX + _colLines[i], scale) - devLeft) / scale;
            if (_snapCols[i] != v) { _snapCols[i] = v; changed = true; }
        }
        for (int i = 0; i < _rowLines.Length; i++)
        {
            float v = (LayoutEngine.DevicePixel(absY + _rowLines[i], scale) - devTop) / scale;
            if (_snapRows[i] != v) { _snapRows[i] = v; changed = true; }
        }
        return changed;
    }
}

/// <summary>
/// 折叠边框模型（CSS 2.1 §17.6.2，design/27 §5.2 第 4 项）。
/// <list type="bullet">
/// <item><b>冲突解决</b>（§17.6.2.1）：每段格线收集相邻的单元格边，以及位于该线上的行、行组、列、列组、表格的边；任一为 <c>hidden</c> 时该段没有边框；
/// 否则按宽度、样式优先级、来源的顺序取胜，完全相同时靠起始侧（ltr 为左）/ 靠上者胜（候选按此顺序加入，只有严格更优才替换）。
/// <c>&lt;col span=n&gt;</c> 的边框作用于它覆盖的每一列；列组只在其两端的线上。</item>
/// <item><b>布局</b>：单元格的边框宽度为它所在各段格线（跨行 / 跨列时取最宽的一段）宽度的一半，内边距不变；单元格之间没有 border-spacing，
/// 单元格边框盒的边落在格线中心。表格自身的边框：起始 / 末端为第一行起始 / 末端格线宽度的一半，上 / 下为第一条 / 最后一条横线上最宽一段的一半
/// （§17.6.2：其余行更宽的两侧格线溢出到外边距区域）；表格的内边距不生效。</item>
/// <item>网格位置过多（行数 × 列数超过 <see cref="MaxCollapsedSlots"/>）时不做冲突解决，按间距为 0、边框为 0 的分离模型布局（防御）。</item>
/// </list>
/// </summary>
public sealed partial class LayoutEngine
{
    /// <summary>折叠边框模型的网格位置数上限（行数 × 列数）。</summary>
    const long MaxCollapsedSlots = 1 << 22;

    /// <summary>节点的边框：折叠边框模型中的单元格用表格写入的一半格线宽度，其余按样式。</summary>
    static BoxEdges ResolveBorder(LayoutNode n) =>
        n._hasCollapsedBorder && n.Style.Display == Display.TableCell ? n._collapsedBorder : ResolveBorder(n.Style);

    /// <summary>设置单元格的布局边框；变化时作废单元格自身的布局缓存（它的子节点只看内容盒尺寸，不受影响）。</summary>
    static void SetCollapsedBorder(LayoutNode cell, in BoxEdges edges)
    {
        if (cell._hasCollapsedBorder && cell._collapsedBorder.Equals(edges)) return;
        cell._collapsedBorder = edges;
        cell._hasCollapsedBorder = true;
        cell._cacheCount = 0;
        cell._hasFinal = false;
    }

    /// <summary>分离边框模型：清除单元格上残留的折叠边框（表格切换了模型，或单元格从折叠边框的表格移来）。</summary>
    static void ClearCollapsedCellBorders(TableGrid g)
    {
        for (int i = 0; i < g.CellCount; i++)
        {
            var cell = g.Cells[i].Node;
            if (!cell._hasCollapsedBorder) continue;
            cell._hasCollapsedBorder = false;
            cell._collapsedBorder = default;
            cell._cacheCount = 0;
            cell._hasFinal = false;
        }
    }

    /// <summary>候选边框的累积：当前胜出者，以及是否出现过 hidden。</summary>
    struct BorderCandidate
    {
        public CollapsedBorderSegment Best;
        public bool Any, Hidden;

        public void Consider(LayoutNode? node, TableBorderSide side, TableBorderOrigin origin)
        {
            if (node is null || Hidden) return;
            var s = node.Style;
            var style = s.TableBorderStyles[side];
            if (style == TableBorderStyle.Hidden)
            {
                Hidden = true;
                return;
            }
            var b = s.Border;
            float width = style == TableBorderStyle.None ? 0 : Pos(side switch
            {
                TableBorderSide.Top => b.Top,
                TableBorderSide.Right => b.Right,
                TableBorderSide.Bottom => b.Bottom,
                _ => b.Left,
            });
            var candidate = new CollapsedBorderSegment(width, style, node, side, origin);
            if (!Any || candidate.Beats(Best))
            {
                Best = candidate;
                Any = true;
            }
        }

        public readonly CollapsedBorderSegment Result =>
            Hidden ? new CollapsedBorderSegment(0, TableBorderStyle.Hidden, null, default, default)
            : Any ? Best : default;
    }

    /// <summary>
    /// 解决所有格线的冲突，写入 <see cref="TableGrid.HSeg"/> / <see cref="TableGrid.VSeg"/>、单元格的布局边框与表格的布局边框
    /// （<see cref="TableGrid.CollapsedTableBorder"/>）。网格过大时返回 false（调用方按分离模型布局）。
    /// </summary>
    bool ResolveCollapsedBorders(LayoutNode table, TableGrid g, bool rtl)
    {
        int R = g.RowCount, C = g.NCols;
        if ((long)R * C > MaxCollapsedSlots) return false;
        var start = rtl ? TableBorderSide.Right : TableBorderSide.Left;
        var end = rtl ? TableBorderSide.Left : TableBorderSide.Right;
        float maxW = 0;
        if (R == 0 || C == 0)
        {
            // 没有网格：表格的边框取自身边框宽度的一半（没有格线可画）
            var own = ResolveBorder(table.Style);
            g.CollapsedTableBorder = new BoxEdges(own.Left / 2, own.Top / 2, own.Right / 2, own.Bottom / 2);
            g.CollapsedMaxWidth = 0;
            if (g.HSeg.Length > 0) Array.Clear(g.HSeg, 0, g.HSeg.Length);
            if (g.VSeg.Length > 0) Array.Clear(g.VSeg, 0, g.VSeg.Length);
            for (int i = 0; i < g.CellCount; i++) SetCollapsedBorder(g.Cells[i].Node, default);
            return true;
        }

        // 每个网格位置上的单元格（重叠时先放置者占有）
        int slots = R * C;
        if (g.Slot.Length < slots) g.Slot = new int[Math.Max(slots, g.Slot.Length * 2)];
        var slot = g.Slot;
        for (int i = 0; i < slots; i++) slot[i] = -1;
        for (int i = 0; i < g.CellCount; i++)
        {
            ref var c = ref g.Cells[i];
            int r1 = Math.Min(R, c.Row + Math.Max(1, c.RowSpan)), c1 = Math.Min(C, c.Col + c.ColSpan);
            for (int r = c.Row; r < r1; r++)
                for (int k = c.Col; k < c1; k++)
                    if (slot[r * C + k] < 0) slot[r * C + k] = i;
        }
        // 各列的列节点与列组节点
        for (int i = 0; i < C; i++) g.ColNodeOf[i] = g.ColGroupOf[i] = -1;
        for (int k = 0; k < g.ColNodeCount; k++)
        {
            ref var cn = ref g.ColNodes[k];
            bool group = cn.Node.Style.Display == Display.TableColumnGroup;
            for (int i = cn.Start; i < cn.Start + cn.Span && i < C; i++)
            {
                if (group) g.ColGroupOf[i] = k;
                else g.ColNodeOf[i] = k;
            }
        }

        int hCount = (R + 1) * C, vCount = (C + 1) * R;
        if (g.HSeg.Length < hCount) g.HSeg = new CollapsedBorderSegment[Math.Max(hCount, g.HSeg.Length * 2)];
        if (g.VSeg.Length < vCount) g.VSeg = new CollapsedBorderSegment[Math.Max(vCount, g.VSeg.Length * 2)];
        var hseg = g.HSeg;
        var vseg = g.VSeg;

        // 竖线：第 c 条线、第 r 行（下标 c * R + r）
        for (int c = 0; c <= C; c++)
        {
            int ga = c > 0 ? g.ColGroupOf[c - 1] : -1, gb = c < C ? g.ColGroupOf[c] : -1;
            for (int r = 0; r < R; r++)
            {
                int a = c > 0 ? slot[r * C + c - 1] : -1, b = c < C ? slot[r * C + c] : -1;
                if (a >= 0 && a == b)
                {
                    vseg[c * R + r] = default;
                    continue;
                }
                var cand = default(BorderCandidate);
                if (a >= 0) cand.Consider(g.Cells[a].Node, end, TableBorderOrigin.Cell);
                if (b >= 0) cand.Consider(g.Cells[b].Node, start, TableBorderOrigin.Cell);
                if (c == 0 || c == C)
                {
                    var side = c == 0 ? start : end;
                    cand.Consider(g.Rows[r].Node, side, TableBorderOrigin.Row);
                    cand.Consider(g.Groups[g.Rows[r].Group].Node, side, TableBorderOrigin.RowGroup);
                }
                if (c > 0 && g.ColNodeOf[c - 1] >= 0) cand.Consider(g.ColNodes[g.ColNodeOf[c - 1]].Node, end, TableBorderOrigin.Column);
                if (c < C && g.ColNodeOf[c] >= 0) cand.Consider(g.ColNodes[g.ColNodeOf[c]].Node, start, TableBorderOrigin.Column);
                if (ga >= 0 && ga != gb) cand.Consider(g.ColNodes[ga].Node, end, TableBorderOrigin.ColumnGroup);
                if (gb >= 0 && ga != gb) cand.Consider(g.ColNodes[gb].Node, start, TableBorderOrigin.ColumnGroup);
                if (c == 0) cand.Consider(table, start, TableBorderOrigin.Table);
                if (c == C) cand.Consider(table, end, TableBorderOrigin.Table);
                var seg = cand.Result;
                vseg[c * R + r] = seg;
                if (seg.Width > maxW) maxW = seg.Width;
            }
        }

        // 横线：第 r 条线、第 c 列（下标 r * C + c）
        for (int r = 0; r <= R; r++)
        {
            // 行组的上 / 下边：第 r 行是所在行组的第一行、第 r - 1 行是所在行组的最后一行
            LayoutNode? groupAbove = null, groupBelow = null;
            if (r > 0)
            {
                ref var ga = ref g.Groups[g.Rows[r - 1].Group];
                if (ga.First + ga.Count - 1 == r - 1) groupAbove = ga.Node;
            }
            if (r < R)
            {
                ref var gb = ref g.Groups[g.Rows[r].Group];
                if (gb.First == r) groupBelow = gb.Node;
            }
            for (int c = 0; c < C; c++)
            {
                int a = r > 0 ? slot[(r - 1) * C + c] : -1, b = r < R ? slot[r * C + c] : -1;
                if (a >= 0 && a == b)
                {
                    hseg[r * C + c] = default;
                    continue;
                }
                var cand = default(BorderCandidate);
                if (a >= 0) cand.Consider(g.Cells[a].Node, TableBorderSide.Bottom, TableBorderOrigin.Cell);
                if (b >= 0) cand.Consider(g.Cells[b].Node, TableBorderSide.Top, TableBorderOrigin.Cell);
                if (r > 0) cand.Consider(g.Rows[r - 1].Node, TableBorderSide.Bottom, TableBorderOrigin.Row);
                if (r < R) cand.Consider(g.Rows[r].Node, TableBorderSide.Top, TableBorderOrigin.Row);
                cand.Consider(groupAbove, TableBorderSide.Bottom, TableBorderOrigin.RowGroup);
                cand.Consider(groupBelow, TableBorderSide.Top, TableBorderOrigin.RowGroup);
                if (r == 0 || r == R)
                {
                    var side = r == 0 ? TableBorderSide.Top : TableBorderSide.Bottom;
                    if (g.ColNodeOf[c] >= 0) cand.Consider(g.ColNodes[g.ColNodeOf[c]].Node, side, TableBorderOrigin.Column);
                    if (g.ColGroupOf[c] >= 0) cand.Consider(g.ColNodes[g.ColGroupOf[c]].Node, side, TableBorderOrigin.ColumnGroup);
                    cand.Consider(table, side, TableBorderOrigin.Table);
                }
                var seg = cand.Result;
                hseg[r * C + c] = seg;
                if (seg.Width > maxW) maxW = seg.Width;
            }
        }
        g.CollapsedMaxWidth = maxW;

        // 单元格的布局边框：所在各段格线中最宽者的一半
        for (int i = 0; i < g.CellCount; i++)
        {
            ref var cell = ref g.Cells[i];
            int r0 = cell.Row, r1 = Math.Min(R, cell.Row + Math.Max(1, cell.RowSpan));
            int c0 = cell.Col, c1 = Math.Min(C, cell.Col + cell.ColSpan);
            float top = 0, bottom = 0, s0 = 0, s1 = 0;
            for (int k = c0; k < c1; k++)
            {
                top = Math.Max(top, hseg[r0 * C + k].Width);
                bottom = Math.Max(bottom, hseg[r1 * C + k].Width);
            }
            for (int r = r0; r < r1; r++)
            {
                s0 = Math.Max(s0, vseg[c0 * R + r].Width);
                s1 = Math.Max(s1, vseg[c1 * R + r].Width);
            }
            float left = rtl ? s1 : s0, right = rtl ? s0 : s1;
            SetCollapsedBorder(cell.Node, new BoxEdges(left / 2, top / 2, right / 2, bottom / 2));
        }

        // 表格的布局边框：起始 / 末端取第一行的两侧格线，上 / 下取首末横线上最宽的一段（CSS 2.1 §17.6.2）
        float tTop = 0, tBottom = 0;
        for (int k = 0; k < C; k++)
        {
            tTop = Math.Max(tTop, hseg[k].Width);
            tBottom = Math.Max(tBottom, hseg[R * C + k].Width);
        }
        float tStart = vseg[0].Width, tEnd = vseg[C * R].Width;
        g.CollapsedTableBorder = new BoxEdges((rtl ? tEnd : tStart) / 2, tTop / 2, (rtl ? tStart : tEnd) / 2, tBottom / 2);
        return true;
    }

    /// <summary>完整布局：把格线位置（线中心，表格边框盒坐标）与各段边框保存到表格节点上供绘制。</summary>
    static void StoreCollapsedBorders(LayoutNode table, TableGrid g, bool rtl)
    {
        int R = g.RowCount, C = g.NCols;
        var cb = table._collapsedBorders ??= new TableCollapsedBorders();
        cb._rows = R;
        cb._cols = C;
        cb._maxWidth = g.CollapsedMaxWidth;
        cb._snapValid = false;
        int nc = C > 0 ? C + 1 : 0, nr = R > 0 ? R + 1 : 0;
        if (cb._colLines.Length != nc) cb._colLines = new float[nc];
        if (cb._rowLines.Length != nr) cb._rowLines = new float[nr];
        for (int c = 0; c < C; c++) cb._colLines[c] = rtl ? g.ColX[c] + g.ColW[c] : g.ColX[c];
        if (C > 0) cb._colLines[C] = rtl ? g.ColX[C - 1] : g.ColX[C - 1] + g.ColW[C - 1];
        for (int r = 0; r < R; r++) cb._rowLines[r] = g.RowY[r];
        if (R > 0) cb._rowLines[R] = g.RowY[R - 1] + g.RowH[R - 1];
        int hCount = R > 0 && C > 0 ? (R + 1) * C : 0, vCount = R > 0 && C > 0 ? (C + 1) * R : 0;
        if (cb._h.Length != hCount) cb._h = new CollapsedBorderSegment[hCount];
        if (cb._v.Length != vCount) cb._v = new CollapsedBorderSegment[vCount];
        Array.Copy(g.HSeg, cb._h, hCount);
        Array.Copy(g.VSeg, cb._v, vCount);
    }
}
