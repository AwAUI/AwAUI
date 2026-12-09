using System;
using System.Collections.Generic;
using static AwAUI.Layout.LayoutMath;

namespace AwAUI.Layout;

/// <summary>
/// 表格布局（CSS 2.1 §17、CSS Tables 3；design/27 §5，第 0 期）。
/// <list type="bullet">
/// <item><b>盒</b>：<see cref="Display.TableWrapper"/> 承载外边距、定位与标题；<see cref="Display.Table"/> 承载边框、内边距、
/// <c>border-spacing</c> 与网格。没有标题时可以只用表格盒。</item>
/// <item><b>网格</b>：表头组（第一个）最前、表尾组（第一个）最后，其余行组与散行按文档顺序；单元格按「跳过被上方跨行占用的列」放置，
/// <c>rowspan</c> 截断到所在行组的末尾（0 表示延伸到末尾），<c>colspan</c> / <c>rowspan</c> 夹取到 HTML 的上限。
/// 缺失的结构按匿名对象处理（UI 层通常已生成匿名盒，这里是兜底）：表格或行组中的单元格 / 其他内容组成匿名行，行中的非单元格当作单元格。</item>
/// <item><b>列宽</b>：<c>table-layout: fixed</c> 且宽度不是 auto 时只看列与第一行；否则按自动布局：单格单元格贡献 min / max 内容宽度
/// （指定的固定宽度 W 使最小宽度为 max(内容最小宽度, W)，CSS 2.1 §17.5.2.2），跨列单元格按跨度从小到大把超出部分按各列 max 宽度的比例分配；
/// 表格宽度在 [min, max] 之间时按 CSS Tables 3 §3.10 的四个尺寸猜测（min、min+百分比、min+百分比+固定、max）线性插值，超过 max 时
/// 依次分给 auto 列（按 max 比例）、固定列、百分比列。</item>
/// <item><b>行高</b>：单行单元格的高度（内容高度与 <c>height</c> 取大）、基线对齐（行基线 = 基线对齐单元格的最大基线）、行的 <c>height</c>（最小值）；
/// 跨行单元格的超出量加到它覆盖的最后一行；表格的 <c>height</c> 大于内容时按行高比例分给各行。</item>
/// <item><b>单元格</b>：宽为所跨列宽之和加内部间距，高为所跨行高之和；内容按 <c>vertical-align</c>（baseline / top / middle / bottom）纵向偏移
/// （<see cref="LayoutNode._cellShift"/>，在单元格的完整布局中施加，结果随缓存一致）。</item>
/// <item>行、行组、列、列组不经 <see cref="ComputeNode"/>：表格的完整布局直接写入它们的几何（行与行组覆盖所有列；列与列组覆盖所有行），
/// 它们的内边距与边框不参与布局。</item>
/// <item><b>折叠边框</b>（第 1 期，<see cref="LayoutStyle.BorderCollapse"/>）：格线冲突解决、单元格与表格的半宽边框见 LayoutEngine.TableCollapse.cs。</item>
/// <item><b>visibility: collapse</b>（第 1 期）：折叠的行高度为 0、折叠的列宽度为 0 且不参与列宽（跨列单元格的贡献只分给未折叠的列），
/// 两者都不占 border-spacing；跨越它们的单元格尺寸缩短并标记 <see cref="LayoutNode.TableCellClipped"/>（内容由绘制裁剪）。</item>
/// </list>
/// 未实现：列的背景分层（列盒按其覆盖的区域布局，绘制顺序由 UI 决定）。<c>empty-cells</c> 只影响绘制（UI 层）。
/// </summary>
public sealed partial class LayoutEngine
{
    /// <summary>HTML 对 <c>colspan</c> 的上限。</summary>
    public const int MaxTableColumnSpan = 1000;

    /// <summary>HTML 对 <c>rowspan</c> 的上限。</summary>
    public const int MaxTableRowSpan = 65534;

    /// <summary>网格中的列数上限（防御：极端的 colspan 组合不让列数组无限增长）。</summary>
    const int MaxTableColumns = 1 << 16;

    struct TCell
    {
        public LayoutNode Node;
        public int Row, Col, RowSpan, ColSpan, Group;
        /// <summary>宽度贡献（边框盒）：最小、最大、百分比（0–100）、是否为固定宽度。</summary>
        public float Min, Max, Pct;
        public bool Fixed;
        /// <summary>固定表格布局使用的指定宽度（边框盒；非固定为 NaN）与百分比。</summary>
        public float SpecW, SpecPct;
        /// <summary>行高计算：布局高度（内容高度与指定高度取大）、内容高度（对齐用）、基线（相对边框盒顶部）。</summary>
        public float H, ContentH, Baseline;
        public CellVerticalAlign Align;
    }

    struct TRow
    {
        /// <summary>行节点；匿名行为 null（单元格直接是行组或表格的子节点）。</summary>
        public LayoutNode? Node;
        public int Group;
        /// <summary>行的指定高度（最小值）。</summary>
        public float MinH;
    }

    struct TGroup
    {
        /// <summary>行组节点；散行组成的匿名行组为 null。</summary>
        public LayoutNode? Node;
        public int First, Count;
    }

    struct TColNode
    {
        public LayoutNode Node;
        public int Start, Span;
        /// <summary>所在列组在 <see cref="TableGrid.ColNodes"/> 中的下标；不在列组中为 -1。</summary>
        public int Parent;
        /// <summary>列组：是否有列子节点（有则列宽由子列决定，列组自身的 width 不用）。</summary>
        public bool HasColumns;
    }

    /// <summary>一次表格计算的临时数据（按嵌套深度池化：单元格中的表格会重入）。</summary>
    sealed class TableGrid
    {
        public TCell[] Cells = new TCell[16];
        public int CellCount;
        public TRow[] Rows = new TRow[8];
        public int RowCount;
        public TGroup[] Groups = new TGroup[4];
        public int GroupCount;
        public TColNode[] ColNodes = new TColNode[4];
        public int ColNodeCount;
        public int NCols;
        /// <summary>按列：被上方跨行单元格占用到的行（不含）。</summary>
        public int[] Occ = new int[16];
        public float[] ColMin = new float[16], ColMax = new float[16], ColPct = new float[16], ColW = new float[16], ColX = new float[16], ColSpec = new float[16];
        public bool[] ColFixed = new bool[16];
        public float[] RowH = new float[8], RowY = new float[8], RowB = new float[8], RowD = new float[8];
        public bool[] RowHasB = new bool[8];
        /// <summary>visibility: collapse 的列 / 行（<see cref="MarkCollapsedTracks"/>）与可见的列数 / 行数。</summary>
        public bool[] ColCollapsed = new bool[16], RowCollapsed = new bool[8];
        public bool AnyColCollapsed, AnyRowCollapsed;
        public int VisibleCols, VisibleRows;
        /// <summary>折叠边框模型（LayoutEngine.TableCollapse.cs）：每个网格位置的单元格下标、各列的列 / 列组节点下标、各段格线的胜出边框。</summary>
        public int[] Slot = Array.Empty<int>();
        public int[] ColNodeOf = new int[16], ColGroupOf = new int[16];
        public CollapsedBorderSegment[] HSeg = Array.Empty<CollapsedBorderSegment>(), VSeg = Array.Empty<CollapsedBorderSegment>();
        /// <summary>折叠边框模型中表格盒自身的边框（外侧格线宽度的一半）与最宽的格线。</summary>
        public BoxEdges CollapsedTableBorder;
        public float CollapsedMaxWidth;
        public readonly List<LayoutNode> OutOfFlow = new();
        public readonly List<LayoutNode> Captions = new();

        public void Reset()
        {
            // 释放节点引用，避免池中的网格让已删除的子树存活
            for (int i = 0; i < CellCount; i++) Cells[i].Node = null!;
            for (int i = 0; i < RowCount; i++) Rows[i].Node = null;
            for (int i = 0; i < GroupCount; i++) Groups[i].Node = null;
            for (int i = 0; i < ColNodeCount; i++) ColNodes[i].Node = null!;
            // 格线边框引用来源节点：同样释放
            Array.Clear(HSeg, 0, HSeg.Length);
            Array.Clear(VSeg, 0, VSeg.Length);
            CellCount = RowCount = GroupCount = ColNodeCount = NCols = 0;
            AnyColCollapsed = AnyRowCollapsed = false;
            OutOfFlow.Clear();
            Captions.Clear();
        }

        public void EnsureCols(int n)
        {
            if (Occ.Length >= n) return;
            int size = Math.Max(n, Occ.Length * 2);
            Array.Resize(ref Occ, size);
            Array.Resize(ref ColMin, size);
            Array.Resize(ref ColMax, size);
            Array.Resize(ref ColPct, size);
            Array.Resize(ref ColW, size);
            Array.Resize(ref ColX, size);
            Array.Resize(ref ColSpec, size);
            Array.Resize(ref ColFixed, size);
            Array.Resize(ref ColCollapsed, size);
            Array.Resize(ref ColNodeOf, size);
            Array.Resize(ref ColGroupOf, size);
        }

        public void EnsureRowArrays()
        {
            if (RowH.Length >= RowCount) return;
            int size = Math.Max(RowCount, RowH.Length * 2);
            Array.Resize(ref RowH, size);
            Array.Resize(ref RowY, size);
            Array.Resize(ref RowB, size);
            Array.Resize(ref RowD, size);
            Array.Resize(ref RowHasB, size);
            Array.Resize(ref RowCollapsed, size);
        }

        public ref TCell AddCell()
        {
            if (CellCount == Cells.Length) Array.Resize(ref Cells, Cells.Length * 2);
            return ref Cells[CellCount++];
        }

        public int AddRow(LayoutNode? node, int group, float minH)
        {
            if (RowCount == Rows.Length) Array.Resize(ref Rows, Rows.Length * 2);
            Rows[RowCount] = new TRow { Node = node, Group = group, MinH = minH };
            return RowCount++;
        }

        public int AddGroup(LayoutNode? node)
        {
            if (GroupCount == Groups.Length) Array.Resize(ref Groups, Groups.Length * 2);
            Groups[GroupCount] = new TGroup { Node = node, First = RowCount, Count = 0 };
            return GroupCount++;
        }

        public int AddColNode(LayoutNode node, int start, int span, int parent)
        {
            if (ColNodeCount == ColNodes.Length) Array.Resize(ref ColNodes, ColNodes.Length * 2);
            ColNodes[ColNodeCount] = new TColNode { Node = node, Start = start, Span = span, Parent = parent };
            return ColNodeCount++;
        }
    }

    readonly Stack<TableGrid> _tablePool = new();

    TableGrid RentTableGrid() => _tablePool.Count > 0 ? _tablePool.Pop() : new TableGrid();

    void ReturnTableGrid(TableGrid g)
    {
        g.Reset();
        _tablePool.Push(g);
    }

    static bool IsRowGroup(Display d) => d is Display.TableRowGroup or Display.TableHeaderGroup or Display.TableFooterGroup;

    static float Spacing(float v) => v > 0 && !float.IsInfinity(v) ? Lim(v) : 0;

    static int ClampSpan(int v, int max) => v < 1 ? 1 : v > max ? max : v;

    // ======================================================================
    // 表格包装盒
    // ======================================================================

    /// <summary>
    /// 表格包装盒：宽度 = 表格盒宽度（不小于标题的最小内容宽度，CSS Tables 3 的 CAPMIN）；标题按 caption-side 放在表格盒上方 / 下方，宽度为表格宽度。
    /// 包装盒自身没有内边距与边框；包含块尺寸（百分比基准）原样传给表格盒。
    /// </summary>
    LayoutOutput ComputeTableWrapper(LayoutNode node, in LayoutInput input)
    {
        var s = node.Style;
        bool perform = input.IsPerform;
        var children = RentList();
        CollectChildren(node, children, perform);
        LayoutNode? table = null;
        for (int i = 0; i < children.Count; i++)
            if (children[i].Style.Display == Display.Table && !children[i].Style.IsOutOfFlow) { table = children[i]; break; }
        if (table is null)
        {
            ReturnList(children);
            return ComputeBlock(node, input);
        }

        var margin = ResolveMargin(s, input.ParentWidth, out _);
        // CAPMIN：标题的最小内容贡献（含外边距）
        float capMin = 0;
        for (int i = 0; i < children.Count; i++)
        {
            var c = children[i];
            if (ReferenceEquals(c, table) || c.Style.IsOutOfFlow) continue;
            var cm = ResolveMargin(c.Style, float.NaN, out _);
            var o = MeasureNode(c, float.NaN, float.NaN, float.NaN, float.NaN, AvailableSpace.MinContent, AvailableSpace.MaxContent,
                SizingMode.Inherent, widthOnly: true);
            capMin = Math.Max(capMin, o.Width + cm.Horizontal);
        }

        var tin = new LayoutInput
        {
            KnownWidth = input.KnownWidth,
            KnownHeight = float.NaN,
            ParentWidth = input.ParentWidth,
            ParentHeight = input.ParentHeight,
            AvailableWidth = input.AvailableWidth.Shrink(margin.Horizontal),
            AvailableHeight = AvailableSpace.MaxContent,
            Mode = RunMode.ComputeSize,
            Sizing = input.Sizing,
            WidthOnly = true,
        };
        float w = Math.Max(ComputeNode(table, tin).Width, capMin);
        if (input.WidthOnly)
        {
            ReturnList(children);
            return new LayoutOutput(w, float.NaN, float.NaN);
        }

        // 标题：块级，宽度 auto 时撑满表格宽度
        float topH = 0, bottomH = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < children.Count; i++)
            {
                var c = children[i];
                var cs = c.Style;
                if (ReferenceEquals(c, table) || cs.IsOutOfFlow) continue;
                bool top = cs.CaptionSide == CaptionSide.Top;
                if (top != (pass == 0)) continue;
                float h = LayoutCaption(c, w, input, perform, pass == 0 ? topH : float.NaN);
                if (top) topH += h;
                else bottomH += h;
            }
        }

        float knownTableH = IsDef(input.KnownHeight) ? Math.Max(0, input.KnownHeight - topH - bottomH) : float.NaN;
        var ti = new LayoutInput
        {
            KnownWidth = w,
            KnownHeight = knownTableH,
            ParentWidth = input.ParentWidth,
            ParentHeight = input.ParentHeight,
            AvailableWidth = AvailableSpace.Definite(w),
            AvailableHeight = AvailableSpace.MaxContent,
            Mode = input.Mode,
            Sizing = input.Sizing,
            RequestBaseline = !perform && input.RequestBaseline,
        };
        var to = ComputeNode(table, ti);
        float total = topH + to.Height + bottomH;
        float baseline = IsDef(to.Baseline) ? topH + to.Baseline : float.NaN;

        if (perform)
        {
            table._x = 0;
            table._y = topH;
            table._margin = default;
            float extentR = 0, extentB = 0;
            AccumulateExtent(table, ref extentR, ref extentB);
            // 下方的标题：接在表格盒之后
            float y = topH + to.Height;
            for (int i = 0; i < children.Count; i++)
            {
                var c = children[i];
                var cs = c.Style;
                if (ReferenceEquals(c, table)) continue;
                if (cs.IsOutOfFlow)
                {
                    c._staticX = 0;
                    c._staticY = 0;
                    c._staticW = w;
                    c._staticH = 0;
                    c._staticAlignX = s.Direction == Direction.Rtl ? AlignEnd : AlignStart;
                    c._staticAlignY = AlignStart;
                    continue;
                }
                if (cs.CaptionSide == CaptionSide.Bottom)
                    y += LayoutCaption(c, w, input, true, y);
                AccumulateExtent(c, ref extentR, ref extentB);
            }
            FinishContainer(node, w, total, baseline, default, default, extentR, extentB);
        }
        ReturnList(children);
        return new LayoutOutput(w, total, baseline);
    }

    /// <summary>
    /// 计算（<paramref name="y"/> 确定且为完整布局时放置）一个标题，返回它占用的高度（含上下外边距）。
    /// 下方标题在第一遍只求高度（<paramref name="y"/> 为 NaN），完整布局时由调用方在表格盒之后再放置一次。
    /// </summary>
    float LayoutCaption(LayoutNode c, float w, in LayoutInput input, bool perform, float y)
    {
        var cs = c.Style;
        var cm = ResolveMargin(cs, w, out int autos);
        var cpad = ResolvePadding(cs, w);
        var cbor = ResolveBorder(cs);
        ResolveSizes(c, w, float.NaN, cpad.Horizontal + cbor.Horizontal, cpad.Vertical + cbor.Vertical, out var csz);
        float cw = csz.ClampedWidth;
        if (!IsDef(cw)) cw = Clamp(w - cm.Horizontal, csz.MinWidth, csz.MaxWidth);
        bool place = perform && IsDef(y);
        var ci = new LayoutInput
        {
            KnownWidth = cw,
            KnownHeight = float.NaN,
            ParentWidth = w,
            ParentHeight = float.NaN,
            AvailableWidth = AvailableSpace.Definite(w),
            AvailableHeight = AvailableSpace.MaxContent,
            Mode = place ? RunMode.PerformLayout : RunMode.ComputeSize,
            Sizing = SizingMode.Inherent,
        };
        var o = ComputeNode(c, ci);
        if (place)
        {
            float ml = cm.Left, mr = cm.Right;
            if ((autos & (AutoLeft | AutoRight)) != 0)
            {
                float free = Math.Max(0, w - o.Width - ml - mr);
                if ((autos & AutoLeft) != 0 && (autos & AutoRight) != 0) { ml += free / 2; mr += free / 2; }
                else if ((autos & AutoLeft) != 0) ml += free;
                else mr += free;
            }
            RelativeOffset(cs, w, float.NaN, cs.Direction == Direction.Rtl, out float dx, out float dy);
            c._x = ml + dx;
            c._y = y + cm.Top + dy;
            c._margin = new BoxEdges(ml, cm.Top, mr, cm.Bottom);
        }
        return o.Height + cm.Vertical;
    }

    // ======================================================================
    // 单元格
    // ======================================================================

    /// <summary>单元格：按块布局；完整布局时把在流子节点按表格算出的纵向对齐偏移下移。</summary>
    LayoutOutput ComputeTableCell(LayoutNode node, in LayoutInput input)
    {
        var o = ComputeBlock(node, input);
        if (!input.IsPerform) return o;
        float shift = node._cellShift;
        if (shift == 0 || node.Parent is not { } p
            || p.Style.Display is not (Display.TableRow or Display.Table or Display.TableRowGroup or Display.TableHeaderGroup or Display.TableFooterGroup))
            return o;
        var list = RentList();
        CollectChildren(node, list, false);
        float extentR = 0, extentB = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var c = list[i];
            if (c.Style.IsOutOfFlow) c._staticY += shift;
            else
            {
                c._y += shift;
                AccumulateExtent(c, ref extentR, ref extentB);
            }
        }
        ReturnList(list);
        node._scrollH = Math.Max(node._scrollH, extentB + node._padding.Bottom - node._border.Top);
        if (IsDef(o.Baseline))
        {
            o.Baseline += shift;
            node._baseline = o.Baseline;
        }
        return o;
    }

    // ======================================================================
    // 表格盒
    // ======================================================================

    LayoutOutput ComputeTable(LayoutNode node, in LayoutInput input)
    {
        var s = node.Style;
        bool perform = input.IsPerform;
        bool rtl = s.Direction == Direction.Rtl;
        var g = RentTableGrid();
        try
        {
            BuildTableGrid(node, g, perform);
            g.EnsureRowArrays();
            MarkCollapsedTracks(g);
            // 折叠边框模型：先解决格线冲突，单元格与表格的布局边框取格线宽度的一半，表格的内边距与 border-spacing 不生效
            bool collapse = s.BorderCollapse && ResolveCollapsedBorders(node, g, rtl);
            if (!collapse) ClearCollapsedCellBorders(g);
            if (perform && !collapse) node._collapsedBorders = null;
            var pad = collapse ? default : ResolvePadding(s, input.ParentWidth);
            var bor = collapse ? g.CollapsedTableBorder : ResolveBorder(s);
            float pbW = pad.Horizontal + bor.Horizontal, pbH = pad.Vertical + bor.Vertical;
            bool inherent = input.Sizing == SizingMode.Inherent;
            StyleSizes sz;
            if (inherent) ResolveSizes(node, input.ParentWidth, input.ParentHeight, pbW, pbH, out sz);
            else sz = StyleSizes.Unconstrained(pbW, pbH);

            float hs = collapse ? 0 : Spacing(s.BorderSpacingX), vs = collapse ? 0 : Spacing(s.BorderSpacingY);
            int n = g.NCols;
            // 折叠（visibility: collapse）的列不占间距
            float spacingW = n > 0 ? (g.VisibleCols + 1) * hs : 0;

            // ---- 列约束与表格宽度
            bool fixedLayout = s.TableLayout == TableLayout.Fixed && inherent && !s.Width.IsAuto && IsDef(sz.Width);
            float gridMin, gridMax;
            if (fixedLayout)
            {
                FixedColumnSpecs(g, hs);
                float sum = 0;
                for (int i = 0; i < n; i++)
                    if (IsDef(g.ColSpec[i])) sum += g.ColSpec[i];
                gridMin = gridMax = Lim(sum + spacingW + pbW);
            }
            else
            {
                AutoColumnConstraints(g, hs);
                float sumMin = 0, sumMax = 0, totalPct = 0, nonPctMax = 0, pctMax = 0;
                for (int i = 0; i < n; i++)
                {
                    sumMin += g.ColMin[i];
                    sumMax += g.ColMax[i];
                    float p = g.ColPct[i];
                    if (p > 0)
                    {
                        totalPct += p;
                        // 百分比列要得到它的 max 宽度，表格至少要 max / p（CSS Tables 3 §3.9.3 的「百分比列的最大宽度贡献」）
                        pctMax = Math.Max(pctMax, g.ColMax[i] * 100 / p);
                    }
                    else nonPctMax += g.ColMax[i];
                }
                float max = Math.Max(sumMax, pctMax);
                if (totalPct > 0 && totalPct < 100) max = Math.Max(max, nonPctMax * 100 / (100 - totalPct));
                gridMin = Lim(sumMin + spacingW + pbW);
                gridMax = Lim(Math.Max(max, sumMin) + spacingW + pbW);
            }

            float w = Or(input.KnownWidth, sz.ClampedWidth);
            if (IsDef(w)) w = Math.Max(w, gridMin);
            else
            {
                var margin = ResolveMargin(s, input.ParentWidth, out _);
                var avail = input.AvailableWidth.Shrink(margin.Horizontal);
                float fit = avail.Kind switch
                {
                    AvailableSpaceKind.MinContent => gridMin,
                    AvailableSpaceKind.MaxContent => gridMax,
                    _ => Math.Min(gridMax, Math.Max(gridMin, avail.Value)),
                };
                w = Math.Max(Clamp(fit, sz.MinWidth, sz.MaxWidth), gridMin);
            }
            if (input.WidthOnly) return new LayoutOutput(w, float.NaN, float.NaN);

            float innerW = Math.Max(0, w - pbW);
            float assignable = Math.Max(0, innerW - spacingW);
            if (fixedLayout) DistributeFixed(g, assignable);
            else DistributeAuto(g, assignable);

            // ---- 行高
            int nRows = g.RowCount;
            for (int r = 0; r < nRows; r++)
            {
                g.RowH[r] = g.Rows[r].MinH;
                g.RowB[r] = g.RowD[r] = 0;
                g.RowHasB[r] = false;
            }
            for (int i = 0; i < g.CellCount; i++)
            {
                ref var c = ref g.Cells[i];
                float cw = SpanWidth(g, c.Col, c.ColSpan, hs);
                MeasureCell(ref c, cw, innerW);
                if (c.Align == CellVerticalAlign.Baseline)
                {
                    int r = c.Row;
                    g.RowHasB[r] = true;
                    g.RowB[r] = Math.Max(g.RowB[r], c.Baseline);
                    if (c.RowSpan == 1) g.RowD[r] = Math.Max(g.RowD[r], c.H - c.Baseline);
                }
                else if (c.RowSpan == 1) g.RowH[c.Row] = Math.Max(g.RowH[c.Row], c.H);
            }
            for (int r = 0; r < nRows; r++)
                if (g.RowHasB[r]) g.RowH[r] = Math.Max(g.RowH[r], g.RowB[r] + g.RowD[r]);
            // 折叠的行高度为 0（其中单元格仍参与列宽）
            if (g.AnyRowCollapsed)
                for (int r = 0; r < nRows; r++)
                    if (g.RowCollapsed[r]) g.RowH[r] = 0;
            DistributeRowSpans(g, vs);

            float rowsH = 0;
            for (int r = 0; r < nRows; r++) rowsH += g.RowH[r];
            float contentH = nRows > 0 ? rowsH + (g.VisibleRows + 1) * vs : 0;
            float h = contentH + pbH;
            float targetH = Or(input.KnownHeight, sz.ClampedHeight);
            if (!IsDef(targetH)) targetH = sz.MinHeight;
            if (targetH > h && g.VisibleRows > 0)
            {
                // 表格的 height 大于内容：多出的高度按行高比例分给各（未折叠的）行（都为 0 时平分）
                float extra = targetH - h;
                for (int r = 0; r < nRows; r++)
                {
                    if (g.AnyRowCollapsed && g.RowCollapsed[r]) continue;
                    g.RowH[r] += rowsH > 0 ? extra * g.RowH[r] / rowsH : extra / g.VisibleRows;
                }
            }
            h = Lim(Math.Max(h, targetH));

            // 行的位置
            float contentLeft = bor.Left + pad.Left, contentTop = bor.Top + pad.Top;
            float y = contentTop + vs;
            for (int r = 0; r < nRows; r++)
            {
                g.RowY[r] = y;
                y += g.RowH[r] + (g.AnyRowCollapsed && g.RowCollapsed[r] ? 0 : vs);
            }

            // 表格基线：第一行的基线（没有基线对齐的单元格时取第一行单元格内容盒底边的最大值）
            float baseline = float.NaN;
            if (nRows > 0)
            {
                if (g.RowHasB[0]) baseline = g.RowY[0] + g.RowB[0];
                else
                {
                    for (int i = 0; i < g.CellCount; i++)
                        if (g.Cells[i].Row == 0) baseline = Math.Max(IsDef(baseline) ? baseline : float.MinValue, g.RowY[0] + g.Cells[i].Baseline);
                }
            }

            if (perform) PlaceTable(node, g, w, h, innerW, contentLeft, contentTop, hs, vs, rtl, baseline, in pad, in bor, collapse);
            return new LayoutOutput(w, h, baseline);
        }
        finally
        {
            ReturnTableGrid(g);
        }
    }

    /// <summary>[col, col + span) 列的总宽（含其间的间距；折叠的列不占间距）。</summary>
    static float SpanWidth(TableGrid g, int col, int span, float hs)
    {
        if (!g.AnyColCollapsed)
        {
            float sw = (span - 1) * hs;
            for (int i = col; i < col + span; i++) sw += g.ColW[i];
            return sw;
        }
        float w = 0;
        int visible = 0;
        for (int i = col; i < col + span; i++)
        {
            w += g.ColW[i];
            if (!g.ColCollapsed[i]) visible++;
        }
        return w + Math.Max(0, visible - 1) * hs;
    }

    /// <summary>[r0, r1) 行的总高（含其间的间距；折叠的行不占间距）。</summary>
    static float SpanHeight(TableGrid g, int r0, int r1, float vs)
    {
        float h = 0;
        int visible = 0;
        for (int r = r0; r < r1; r++)
        {
            h += g.RowH[r];
            if (!g.AnyRowCollapsed || !g.RowCollapsed[r]) visible++;
        }
        return h + Math.Max(0, visible - 1) * vs;
    }

    /// <summary>
    /// <c>visibility: collapse</c>（CSS 2.1 §17.5.5）：行（或其所在行组）、列（或其所在列组）折叠时记入 <see cref="TableGrid.RowCollapsed"/> /
    /// <see cref="TableGrid.ColCollapsed"/>。折叠的列不参与列宽（宽度为 0，表格随之变窄），折叠的行高度为 0；两者都不占间距。
    /// </summary>
    static void MarkCollapsedTracks(TableGrid g)
    {
        int n = g.NCols, nRows = g.RowCount;
        g.AnyColCollapsed = g.AnyRowCollapsed = false;
        for (int i = 0; i < n; i++) g.ColCollapsed[i] = false;
        for (int k = 0; k < g.ColNodeCount; k++)
        {
            ref var cn = ref g.ColNodes[k];
            if (!cn.Node.Style.VisibilityCollapse) continue;
            for (int i = cn.Start; i < cn.Start + cn.Span && i < n; i++)
            {
                g.ColCollapsed[i] = true;
                g.AnyColCollapsed = true;
            }
        }
        for (int r = 0; r < nRows; r++)
        {
            ref var row = ref g.Rows[r];
            bool collapsed = row.Node is { Style.VisibilityCollapse: true } || g.Groups[row.Group].Node is { Style.VisibilityCollapse: true };
            g.RowCollapsed[r] = collapsed;
            if (collapsed) g.AnyRowCollapsed = true;
        }
        int vc = n, vr = nRows;
        if (g.AnyColCollapsed)
            for (int i = 0; i < n; i++)
                if (g.ColCollapsed[i]) vc--;
        if (g.AnyRowCollapsed)
            for (int r = 0; r < nRows; r++)
                if (g.RowCollapsed[r]) vr--;
        g.VisibleCols = vc;
        g.VisibleRows = vr;
    }

    // ---------------- 建网格

    void BuildTableGrid(LayoutNode table, TableGrid g, bool perform)
    {
        var children = RentList();
        CollectChildren(table, children, perform);
        var order = RentList();
        LayoutNode? header = null, footer = null;
        int colCursor = 0;
        for (int i = 0; i < children.Count; i++)
        {
            var c = children[i];
            var cs = c.Style;
            if (cs.IsOutOfFlow)
            {
                g.OutOfFlow.Add(c);
                continue;
            }
            switch (cs.Display)
            {
                case Display.TableColumnGroup:
                    colCursor = AddColumnGroup(g, c, colCursor, perform);
                    break;
                case Display.TableColumn:
                    colCursor = AddColumn(g, c, colCursor, perform, -1);
                    break;
                case Display.TableCaption:
                    // 标题属于包装盒；直接放在表格盒里时不参与布局
                    if (perform) HideSubtree(c);
                    break;
                case Display.TableHeaderGroup when header is null:
                    header = c;
                    break;
                case Display.TableFooterGroup when footer is null:
                    footer = c;
                    break;
                default:
                    order.Add(c);
                    break;
            }
        }
        g.EnsureCols(Math.Max(colCursor, 1));
        g.NCols = colCursor;

        if (header is not null) AddRowGroup(g, header, perform);
        int implicitGroup = -1;
        // 正在填充的匿名行（-1 表示没有）与它的列游标：同一行组中连续的非行子节点进入同一个匿名行
        int implicitRow = -1, implicitCursor = 0;
        for (int i = 0; i < order.Count; i++)
        {
            var c = order[i];
            if (IsRowGroup(c.Style.Display))
            {
                if (implicitGroup >= 0) EndGroup(g, implicitGroup);
                implicitGroup = implicitRow = -1;
                AddRowGroup(g, c, perform);
                continue;
            }
            // 散行与散单元格：连续的一段组成匿名行组
            if (implicitGroup < 0)
            {
                implicitGroup = g.AddGroup(null);
                implicitRow = -1;
                ResetOcc(g);
            }
            AddGroupChild(g, implicitGroup, c, perform, ref implicitRow, ref implicitCursor);
        }
        if (implicitGroup >= 0) EndGroup(g, implicitGroup);
        if (footer is not null) AddRowGroup(g, footer, perform);
        ReturnList(order);
        ReturnList(children);
    }

    void AddRowGroup(TableGrid g, LayoutNode groupNode, bool perform)
    {
        int gi = g.AddGroup(groupNode);
        ResetOcc(g);
        int implicitRow = -1, implicitCursor = 0;
        var rows = RentList();
        CollectChildren(groupNode, rows, perform);
        for (int i = 0; i < rows.Count; i++)
        {
            var c = rows[i];
            if (c.Style.IsOutOfFlow)
            {
                SetPartStaticPosition(c);
                continue;
            }
            AddGroupChild(g, gi, c, perform, ref implicitRow, ref implicitCursor);
        }
        ReturnList(rows);
        EndGroup(g, gi);
    }

    /// <summary>行组（或匿名行组）中的一个子节点：行，或进入匿名行的单元格 / 其他内容。</summary>
    void AddGroupChild(TableGrid g, int gi, LayoutNode c, bool perform, ref int implicitRow, ref int implicitCursor)
    {
        var d = c.Style.Display;
        if (d == Display.TableRow)
        {
            implicitRow = -1;
            int r = g.AddRow(c, gi, RowMinHeight(c));
            g.Groups[gi].Count++;
            var cells = RentList();
            CollectChildren(c, cells, perform);
            int cursor = 0;
            for (int i = 0; i < cells.Count; i++)
            {
                var cell = cells[i];
                if (cell.Style.IsOutOfFlow)
                {
                    SetPartStaticPosition(cell);
                    continue;
                }
                cursor = PlaceCell(g, gi, r, cell, cursor);
            }
            ReturnList(cells);
            return;
        }
        if (d is Display.TableColumn or Display.TableColumnGroup or Display.TableCaption || IsRowGroup(d))
        {
            // 行组中错位的列 / 标题 / 嵌套行组：不参与布局（UI 层生成匿名对象时不会出现）
            if (perform) HideSubtree(c);
            return;
        }
        if (implicitRow < 0)
        {
            implicitRow = g.AddRow(null, gi, 0);
            g.Groups[gi].Count++;
            implicitCursor = 0;
        }
        implicitCursor = PlaceCell(g, gi, implicitRow, c, implicitCursor);
    }

    static float RowMinHeight(LayoutNode row)
    {
        var hgt = row.Style.Height;
        if (hgt.Kind != DimensionKind.Length) return 0;
        float v = hgt.Resolve(float.NaN);
        return IsDef(v) && v > 0 ? v : 0;
    }

    static void ResetOcc(TableGrid g)
    {
        for (int i = 0; i < g.NCols; i++) g.Occ[i] = 0;
    }

    /// <summary>把单元格放进第 <paramref name="row"/> 行从 <paramref name="cursor"/> 起第一个未被占用的列；返回下一个单元格的起始列。</summary>
    static int PlaceCell(TableGrid g, int gi, int row, LayoutNode cell, int cursor)
    {
        var cs = cell.Style;
        while (cursor < g.NCols && g.Occ[cursor] > row) cursor++;
        if (cursor >= MaxTableColumns) return cursor; // 防御：列数上限之外的单元格不参与布局（尺寸为零）
        int colSpan = ClampSpan(cs.ColumnSpan, MaxTableColumnSpan);
        if (cursor + colSpan > MaxTableColumns) colSpan = MaxTableColumns - cursor;
        int rowSpan = cs.RowSpan <= 0 ? 0 : Math.Min(cs.RowSpan, MaxTableRowSpan);
        int end = cursor + colSpan;
        if (end > g.NCols)
        {
            g.EnsureCols(end);
            for (int i = g.NCols; i < end; i++) g.Occ[i] = 0;
            g.NCols = end;
        }
        // 跨行：rowspan = 0 先占到行组末尾（EndGroup 中按行组的实际行数截断）
        int until = rowSpan == 0 ? int.MaxValue : row + rowSpan;
        if (rowSpan != 1)
            for (int i = cursor; i < end; i++) g.Occ[i] = Math.Max(g.Occ[i], until);
        ref var c = ref g.AddCell();
        c = default;
        c.Node = cell;
        c.Row = row;
        c.Col = cursor;
        c.ColSpan = colSpan;
        c.RowSpan = rowSpan;
        c.Group = gi;
        return end;
    }

    /// <summary>行组结束：跨行截断到行组末尾（rowspan = 0 延伸到末尾）。</summary>
    static void EndGroup(TableGrid g, int gi)
    {
        int end = g.Groups[gi].First + g.Groups[gi].Count;
        for (int i = g.CellCount - 1; i >= 0; i--)
        {
            ref var c = ref g.Cells[i];
            if (c.Group != gi) break;
            if (c.RowSpan == 0 || c.Row + c.RowSpan > end) c.RowSpan = end - c.Row;
        }
    }

    int AddColumnGroup(TableGrid g, LayoutNode cg, int cursor, bool perform)
    {
        int start = cursor;
        int gi = g.AddColNode(cg, start, 0, -1);
        var cols = RentList();
        CollectChildren(cg, cols, perform);
        bool any = false;
        for (int i = 0; i < cols.Count; i++)
        {
            var c = cols[i];
            if (c.Style.Display == Display.TableColumn && !c.Style.IsOutOfFlow)
            {
                cursor = AddColumn(g, c, cursor, perform, gi);
                any = true;
            }
            else if (perform) HideSubtree(c);
        }
        ReturnList(cols);
        if (!any) cursor += ClampSpan(cg.Style.ColumnSpan, MaxTableColumnSpan);
        if (cursor > MaxTableColumns) cursor = MaxTableColumns;
        g.ColNodes[gi].Span = cursor - start;
        g.ColNodes[gi].HasColumns = any;
        return cursor;
    }

    int AddColumn(TableGrid g, LayoutNode col, int cursor, bool perform, int parent)
    {
        int span = ClampSpan(col.Style.ColumnSpan, MaxTableColumnSpan);
        if (cursor + span > MaxTableColumns) span = Math.Max(0, MaxTableColumns - cursor);
        g.AddColNode(col, cursor, span, parent);
        if (perform)
        {
            // 列的子节点不生成盒
            var ch = col.ChildList;
            for (int i = 0; i < ch.Count; i++) HideSubtree(ch[i]);
        }
        return cursor + span;
    }

    void SetPartStaticPosition(LayoutNode c)
    {
        c._staticX = 0;
        c._staticY = 0;
        c._staticW = 0;
        c._staticH = 0;
        c._staticAlignX = AlignStart;
        c._staticAlignY = AlignStart;
    }

    // ---------------- 列宽

    /// <summary>单元格的宽度贡献：内容的 min / max（忽略自身尺寸属性），再按指定的 width / min-width / max-width 调整（CSS 2.1 §17.5.2.2）。</summary>
    void CellWidthContribution(ref TCell c)
    {
        var node = c.Node;
        var s = node.Style;
        float cmin = MeasureNode(node, float.NaN, float.NaN, float.NaN, float.NaN, AvailableSpace.MinContent, AvailableSpace.MaxContent,
            SizingMode.Content, widthOnly: true).Width;
        float cmax = MeasureNode(node, float.NaN, float.NaN, float.NaN, float.NaN, AvailableSpace.MaxContent, AvailableSpace.MaxContent,
            SizingMode.Content, widthOnly: true).Width;
        var pad = ResolvePadding(s, float.NaN);
        var bor = ResolveBorder(node);
        ResolveSizes(node, float.NaN, float.NaN, pad.Horizontal + bor.Horizontal, pad.Vertical + bor.Vertical, out var sz);
        float min = Math.Max(cmin, sz.MinWidth);
        c.Fixed = IsDef(sz.Width);
        if (c.Fixed)
        {
            // 固定宽度 W：最小宽度为 max(内容最小宽度, W)，最大宽度与之相同（受约束的列）
            min = Math.Max(min, Math.Min(sz.Width, Math.Max(sz.MaxWidth, sz.MinWidth)));
            c.Min = c.Max = min;
        }
        else
        {
            c.Min = min;
            c.Max = Math.Max(min, Math.Min(cmax, sz.MaxWidth));
        }
        c.Pct = s.Width.Kind == DimensionKind.Percent && s.Width.Value > 0 ? Math.Min(100, s.Width.Value) : 0;
        c.Align = s.VerticalAlign;
    }

    void AutoColumnConstraints(TableGrid g, float hs)
    {
        int n = g.NCols;
        for (int i = 0; i < n; i++)
        {
            g.ColMin[i] = g.ColMax[i] = g.ColPct[i] = 0;
            g.ColFixed[i] = false;
        }
        // 列与列组的 width
        for (int k = 0; k < g.ColNodeCount; k++)
        {
            ref var cn = ref g.ColNodes[k];
            if (cn.HasColumns) continue;
            var wd = cn.Node.Style.Width;
            for (int i = cn.Start; i < cn.Start + cn.Span && i < n; i++)
            {
                if (wd.Kind == DimensionKind.Length)
                {
                    float v = Math.Max(0, wd.Resolve(float.NaN));
                    g.ColFixed[i] = true;
                    g.ColMin[i] = Math.Max(g.ColMin[i], v);
                    g.ColMax[i] = Math.Max(g.ColMax[i], v);
                }
                else if (wd.Kind == DimensionKind.Percent && wd.Value > 0) g.ColPct[i] = Math.Max(g.ColPct[i], wd.Value);
            }
        }
        // 单格单元格
        bool anySpan = false;
        for (int i = 0; i < g.CellCount; i++)
        {
            ref var c = ref g.Cells[i];
            CellWidthContribution(ref c);
            if (c.ColSpan != 1)
            {
                anySpan = true;
                continue;
            }
            int col = c.Col;
            g.ColMin[col] = Math.Max(g.ColMin[col], c.Min);
            g.ColMax[col] = Math.Max(g.ColMax[col], c.Max);
            if (c.Fixed) g.ColFixed[col] = true;
            if (c.Pct > g.ColPct[col]) g.ColPct[col] = c.Pct;
        }
        for (int i = 0; i < n; i++) g.ColMax[i] = Math.Max(g.ColMax[i], g.ColMin[i]);

        // 折叠的列（visibility: collapse）不参与列宽：跨列单元格的贡献只分给其中未折叠的列
        bool[]? skip = null;
        if (g.AnyColCollapsed)
        {
            skip = g.ColCollapsed;
            for (int i = 0; i < n; i++)
                if (skip[i])
                {
                    g.ColMin[i] = g.ColMax[i] = g.ColPct[i] = 0;
                    g.ColFixed[i] = false;
                }
        }

        // 跨列单元格：按跨度从小到大，把超出所跨列之和的部分按各列 max 宽度的比例分配（CSS Tables 3 §3.9）
        if (anySpan)
        {
            int spanCount = 0;
            for (int i = 0; i < g.CellCount; i++)
                if (g.Cells[i].ColSpan > 1) spanCount++;
            Span<long> packed = spanCount <= 128 ? stackalloc long[spanCount] : new long[spanCount];
            int p = 0;
            for (int i = 0; i < g.CellCount; i++)
                if (g.Cells[i].ColSpan > 1)
                    packed[p++] = ((long)g.Cells[i].ColSpan << 32) | (uint)i;
            // 稳定排序：(跨度, 文档顺序)，打包进 64 位整数后直接无闭包栈排序
            packed.Sort();
            for (int k = 0; k < packed.Length; k++)
            {
                ref var c = ref g.Cells[(int)(uint)packed[k]];
                int c0 = c.Col, c1 = c.Col + c.ColSpan;
                int visible = c.ColSpan;
                if (skip is not null)
                {
                    for (int i = c0; i < c1; i++)
                        if (skip[i]) visible--;
                    if (visible == 0) continue;
                }
                float inner = (visible - 1) * hs;
                // 百分比：超出所跨列百分比之和的部分分给其中的非百分比列（按 max 比例）
                if (c.Pct > 0)
                {
                    float sumPct = 0, weight = 0;
                    int nonPct = 0;
                    for (int i = c0; i < c1; i++)
                    {
                        sumPct += g.ColPct[i];
                        if (g.ColPct[i] <= 0 && skip?[i] != true) { nonPct++; weight += g.ColMax[i]; }
                    }
                    float excess = c.Pct - sumPct;
                    if (excess > 0 && nonPct > 0)
                        for (int i = c0; i < c1; i++)
                            if (g.ColPct[i] <= 0 && skip?[i] != true) g.ColPct[i] = weight > 0 ? excess * g.ColMax[i] / weight : excess / nonPct;
                }
                float sumMin = inner, sumMax = inner, maxWeight = 0;
                for (int i = c0; i < c1; i++)
                {
                    sumMin += g.ColMin[i];
                    sumMax += g.ColMax[i];
                    maxWeight += g.ColMax[i];
                }
                if (c.Min > sumMin) Spread(g.ColMin, g.ColMax, c0, c1, c.Min - sumMin, maxWeight, skip, visible);
                if (c.Max > sumMax) Spread(g.ColMax, g.ColMax, c0, c1, c.Max - sumMax, maxWeight, skip, visible);
                for (int i = c0; i < c1; i++) g.ColMax[i] = Math.Max(g.ColMax[i], g.ColMin[i]);
            }
        }

        // 百分比之和不超过 100%：按列顺序截断
        float total = 0;
        for (int i = 0; i < n; i++)
        {
            float p = g.ColPct[i];
            if (p <= 0) continue;
            if (total + p > 100) p = Math.Max(0, 100 - total);
            g.ColPct[i] = p;
            total += p;
        }
    }

    /// <summary>
    /// 把 <paramref name="amount"/> 加到 [c0, c1) 列：按 <paramref name="weights"/>（分配前的值，总和 <paramref name="weightSum"/>）的比例，
    /// 总和为 0 时在 <paramref name="visible"/> 个未折叠的列之间平分。
    /// </summary>
    static void Spread(float[] target, float[] weights, int c0, int c1, float amount, float weightSum, bool[]? skip, int visible)
    {
        // target 与 weights 可以是同一个数组：每列只读自己的权重，再写自己的值；折叠的列（skip）不分（它们的权重为 0）
        for (int i = c0; i < c1; i++)
        {
            if (skip is not null && skip[i]) continue;
            target[i] += weightSum > 0 ? amount * weights[i] / weightSum : amount / visible;
        }
    }

    /// <summary>
    /// 自动表格布局的列宽分配（CSS Tables 3 §3.10）：可分配宽度在四个尺寸猜测之间时线性插值；超过 max 猜测时
    /// 依次分给 auto 列（按 max 比例，都为 0 时平分）、固定列（按 max 比例）、百分比列（按百分比比例）、所有列（平分）。
    /// </summary>
    static void DistributeAuto(TableGrid g, float assignable)
    {
        int n = g.NCols;
        if (n == 0) return;
        float sMin = 0, sPct = 0, sSpec = 0, sMax = 0;
        for (int i = 0; i < n; i++)
        {
            float min = g.ColMin[i];
            float pctW = g.ColPct[i] > 0 ? Math.Max(min, g.ColPct[i] * 0.01f * assignable) : float.NaN;
            sMin += min;
            sPct += IsDef(pctW) ? pctW : min;
            sSpec += IsDef(pctW) ? pctW : g.ColFixed[i] ? g.ColMax[i] : min;
            sMax += IsDef(pctW) ? pctW : g.ColMax[i];
        }
        if (assignable <= sMax)
        {
            int lo;
            float sLo, sHi;
            if (assignable <= sMin) { lo = -1; sLo = sHi = sMin; }
            else if (assignable <= sPct) { lo = 0; sLo = sMin; sHi = sPct; }
            else if (assignable <= sSpec) { lo = 1; sLo = sPct; sHi = sSpec; }
            else { lo = 2; sLo = sSpec; sHi = sMax; }
            float t = sHi > sLo ? (assignable - sLo) / (sHi - sLo) : 0;
            for (int i = 0; i < n; i++)
            {
                if (lo < 0) { g.ColW[i] = g.ColMin[i]; continue; }
                float a = Guess(g, i, lo, assignable), b = Guess(g, i, lo + 1, assignable);
                g.ColW[i] = a + (b - a) * t;
            }
            return;
        }
        for (int i = 0; i < n; i++) g.ColW[i] = Guess(g, i, 3, assignable);
        float excess = assignable - sMax;
        float autoW = 0, fixedW = 0, pctW2 = 0;
        int autos = 0, fixeds = 0, pcts = 0;
        for (int i = 0; i < n; i++)
        {
            if (g.AnyColCollapsed && g.ColCollapsed[i]) continue;
            if (g.ColPct[i] > 0) { pcts++; pctW2 += g.ColPct[i]; }
            else if (g.ColFixed[i]) { fixeds++; fixedW += g.ColMax[i]; }
            else { autos++; autoW += g.ColMax[i]; }
        }
        for (int i = 0; i < n; i++)
        {
            // 折叠的列不分得多余的宽度
            if (g.AnyColCollapsed && g.ColCollapsed[i]) continue;
            bool pct = g.ColPct[i] > 0, fix = !pct && g.ColFixed[i], auto = !pct && !fix;
            float add;
            if (autos > 0) add = !auto ? 0 : autoW > 0 ? excess * g.ColMax[i] / autoW : excess / autos;
            else if (fixeds > 0) add = !fix ? 0 : fixedW > 0 ? excess * g.ColMax[i] / fixedW : excess / fixeds;
            else if (pcts > 0) add = !pct ? 0 : excess * g.ColPct[i] / pctW2;
            else add = g.VisibleCols > 0 ? excess / g.VisibleCols : 0;
            g.ColW[i] += add;
        }
    }

    /// <summary>第 <paramref name="kind"/> 个尺寸猜测中第 <paramref name="i"/> 列的宽度：0 min、1 min+百分比、2 再加固定列、3 max。</summary>
    static float Guess(TableGrid g, int i, int kind, float assignable)
    {
        float min = g.ColMin[i];
        if (kind == 0) return min;
        if (g.ColPct[i] > 0) return Math.Max(min, g.ColPct[i] * 0.01f * assignable);
        if (kind == 1) return min;
        if (kind == 2) return g.ColFixed[i] ? g.ColMax[i] : min;
        return g.ColMax[i];
    }

    /// <summary>
    /// 固定表格布局的列规格（CSS 2.1 §17.5.2.1）：列元素的 width，其次第一行单元格的 width（跨列时平分）。
    /// 结果：<see cref="TableGrid.ColSpec"/>（固定宽度，没有为 NaN）与 <see cref="TableGrid.ColPct"/>。
    /// </summary>
    void FixedColumnSpecs(TableGrid g, float hs)
    {
        int n = g.NCols;
        for (int i = 0; i < n; i++)
        {
            g.ColSpec[i] = float.NaN;
            g.ColPct[i] = 0;
            g.ColMin[i] = g.ColMax[i] = 0;
            g.ColFixed[i] = false;
        }
        for (int k = 0; k < g.ColNodeCount; k++)
        {
            ref var cn = ref g.ColNodes[k];
            if (cn.HasColumns) continue;
            var wd = cn.Node.Style.Width;
            for (int i = cn.Start; i < cn.Start + cn.Span && i < n; i++)
            {
                if (wd.Kind == DimensionKind.Length) g.ColSpec[i] = Math.Max(0, wd.Resolve(float.NaN));
                else if (wd.Kind == DimensionKind.Percent && wd.Value > 0) g.ColPct[i] = wd.Value;
            }
        }
        nextCell:
        for (int k = 0; k < g.CellCount; k++)
        {
            ref var c = ref g.Cells[k];
            c.Align = c.Node.Style.VerticalAlign;
            if (c.Row != 0) continue;
            var node = c.Node;
            var s = node.Style;
            var pad = ResolvePadding(s, float.NaN);
            var bor = ResolveBorder(node);
            ResolveSizes(node, float.NaN, float.NaN, pad.Horizontal + bor.Horizontal, pad.Vertical + bor.Vertical, out var sz);
            float pct = s.Width.Kind == DimensionKind.Percent && s.Width.Value > 0 ? s.Width.Value : 0;
            if (!IsDef(sz.Width) && pct <= 0) continue;
            int c0 = c.Col, c1 = c.Col + c.ColSpan;
            for (int i = c0; i < c1; i++)
                if (IsDef(g.ColSpec[i]) || g.ColPct[i] > 0) continue nextCell;
            for (int i = c0; i < c1; i++)
            {
                if (IsDef(sz.Width)) g.ColSpec[i] = Math.Max(0, (sz.Width - (c.ColSpan - 1) * hs) / c.ColSpan);
                else g.ColPct[i] = pct / c.ColSpan;
            }
        }
        // 折叠的列宽度为 0
        if (g.AnyColCollapsed)
            for (int i = 0; i < n; i++)
                if (g.ColCollapsed[i])
                {
                    g.ColSpec[i] = 0;
                    g.ColPct[i] = 0;
                }
    }

    static void DistributeFixed(TableGrid g, float assignable)
    {
        int n = g.NCols;
        if (n == 0) return;
        float fixedSum = 0, pctSum = 0;
        int autos = 0;
        for (int i = 0; i < n; i++)
        {
            if (IsDef(g.ColSpec[i])) fixedSum += g.ColSpec[i];
            else if (g.ColPct[i] > 0) pctSum += g.ColPct[i] * 0.01f * assignable;
            else autos++;
        }
        float rest = assignable - fixedSum - pctSum;
        float pctScale = rest < 0 && pctSum > 0 ? Math.Max(0, assignable - fixedSum) / pctSum : 1;
        float grow = rest > 0 && autos == 0 && fixedSum + pctSum > 0 ? assignable / (fixedSum + pctSum) : 1;
        for (int i = 0; i < n; i++)
        {
            float w;
            if (IsDef(g.ColSpec[i])) w = g.ColSpec[i] * grow;
            else if (g.ColPct[i] > 0) w = g.ColPct[i] * 0.01f * assignable * pctScale * grow;
            else w = rest > 0 ? rest / autos : 0;
            g.ColW[i] = w;
        }
    }

    // ---------------- 行高

    /// <summary>按列宽测量单元格：布局高度、内容高度与基线。</summary>
    void MeasureCell(ref TCell c, float cw, float innerW)
    {
        var node = c.Node;
        var s = node.Style;
        bool baselineAligned = c.Align == CellVerticalAlign.Baseline;
        var o = MeasureNode(node, cw, float.NaN, innerW, float.NaN, AvailableSpace.Definite(cw), AvailableSpace.MaxContent,
            SizingMode.Inherent, requestBaseline: baselineAligned);
        float contentH = o.Height;
        // 指定的高度只是最小值：内容更高时单元格随之变高；对齐按内容本身的高度
        if (!s.Height.IsAuto || !s.MinHeight.IsAuto || s.AspectRatio is not null)
            contentH = MeasureNode(node, cw, float.NaN, innerW, float.NaN, AvailableSpace.Definite(cw), AvailableSpace.MaxContent,
                SizingMode.Content).Height;
        c.ContentH = contentH;
        c.H = Math.Max(o.Height, contentH);
        float baseline = baselineAligned ? o.Baseline : float.NaN;
        if (!IsDef(baseline))
        {
            // 没有基线：内容盒底边（CSS 2.1 §17.5.3）
            var pad = ResolvePadding(s, innerW);
            var bor = ResolveBorder(node);
            baseline = Math.Max(0, contentH - pad.Bottom - bor.Bottom);
        }
        c.Baseline = baseline;
    }

    /// <summary>跨行单元格按跨度从小到大：超出所跨行高之和（含内部间距）的部分加到它覆盖的最后一行。</summary>
    static void DistributeRowSpans(TableGrid g, float vs)
    {
        int spanCount = 0;
        for (int i = 0; i < g.CellCount; i++)
            if (g.Cells[i].RowSpan > 1) spanCount++;
        if (spanCount == 0) return;
        Span<long> packed = spanCount <= 128 ? stackalloc long[spanCount] : new long[spanCount];
        int p = 0;
        for (int i = 0; i < g.CellCount; i++)
            if (g.Cells[i].RowSpan > 1)
                packed[p++] = ((long)g.Cells[i].RowSpan << 32) | (uint)i;
        packed.Sort();
        for (int k = 0; k < packed.Length; k++)
        {
            ref var c = ref g.Cells[(int)(uint)packed[k]];
            int r0 = c.Row, r1 = c.Row + c.RowSpan;
            float need = c.H;
            if (c.Align == CellVerticalAlign.Baseline && g.RowHasB[r0]) need += g.RowB[r0] - c.Baseline;
            float cur = SpanHeight(g, r0, r1, vs);
            // 超出量加到覆盖的最后一个未折叠的行（全部折叠时不加）
            int last = r1 - 1;
            if (g.AnyRowCollapsed)
                while (last >= r0 && g.RowCollapsed[last]) last--;
            if (need > cur && last >= r0) g.RowH[last] += need - cur;
        }
    }

    // ---------------- 完整布局：写入几何

    void PlaceTable(LayoutNode node, TableGrid g, float w, float h, float innerW, float contentLeft, float contentTop, float hs, float vs,
        bool rtl, float baseline, in BoxEdges pad, in BoxEdges bor, bool collapse)
    {
        int n = g.NCols, nRows = g.RowCount;
        // 列的位置（表格边框盒坐标；rtl 时第一列在右）；折叠的列不占间距
        float x = contentLeft + hs;
        for (int i = 0; i < n; i++)
        {
            g.ColX[i] = x;
            x += g.ColW[i] + (g.AnyColCollapsed && g.ColCollapsed[i] ? 0 : hs);
        }
        if (rtl)
            for (int i = 0; i < n; i++) g.ColX[i] = contentLeft + innerW - (g.ColX[i] - contentLeft) - g.ColW[i];
        float gridLeft = n > 0 ? Math.Min(g.ColX[0], g.ColX[n - 1]) : contentLeft;
        float gridW = n > 0 ? SpanWidth(g, 0, n, hs) : 0;
        float innerH = Math.Max(0, h - pad.Vertical - bor.Vertical);

        float extentR = 0, extentB = 0;
        float firstRowY = nRows > 0 ? g.RowY[0] : contentTop + vs;
        float rowsBottom = nRows > 0 ? g.RowY[nRows - 1] + g.RowH[nRows - 1] : firstRowY;

        // 行组与行
        float runningY = contentTop + vs;
        for (int gi = 0; gi < g.GroupCount; gi++)
        {
            ref var grp = ref g.Groups[gi];
            float gy = grp.Count > 0 ? g.RowY[grp.First] : runningY;
            float gh = grp.Count > 0 ? g.RowY[grp.First + grp.Count - 1] + g.RowH[grp.First + grp.Count - 1] - gy : 0;
            if (grp.Count > 0) runningY = gy + gh + vs;
            if (grp.Count > 0 && g.AnyRowCollapsed && g.RowCollapsed[grp.First + grp.Count - 1]) runningY -= vs;
            if (grp.Node is { } gn) PlacePart(gn, gridLeft, gy, gridW, gh, innerW, innerH, rtl);
            for (int r = grp.First; r < grp.First + grp.Count; r++)
            {
                if (g.Rows[r].Node is not { } rn) continue;
                float ox = grp.Node is null ? 0 : gridLeft, oy = grp.Node is null ? 0 : gy;
                PlacePart(rn, gridLeft - ox, g.RowY[r] - oy, gridW, g.RowH[r], innerW, innerH, rtl);
            }
        }

        // 单元格
        for (int i = 0; i < g.CellCount; i++)
        {
            ref var c = ref g.Cells[i];
            var cell = c.Node;
            int r0 = c.Row, r1 = c.Row + Math.Max(1, c.RowSpan);
            float cw = SpanWidth(g, c.Col, c.ColSpan, hs);
            float ch = SpanHeight(g, r0, r1, vs);
            // 跨越折叠的行 / 列：尺寸已缩短，内容由绘制裁剪到单元格
            cell._tableCellClipped = (g.AnyRowCollapsed && AnyCollapsed(g.RowCollapsed, r0, r1))
                || (g.AnyColCollapsed && AnyCollapsed(g.ColCollapsed, c.Col, c.Col + c.ColSpan));
            float cx = Math.Min(g.ColX[c.Col], g.ColX[c.Col + c.ColSpan - 1]);
            float cy = g.RowY[r0];
            float shift = c.Align switch
            {
                CellVerticalAlign.Top => 0,
                CellVerticalAlign.Middle => (ch - c.ContentH) / 2,
                CellVerticalAlign.Bottom => ch - c.ContentH,
                _ => g.RowHasB[r0] ? g.RowB[r0] - c.Baseline : 0,
            };
            shift = Math.Max(0, shift);
            if (cell._cellShift != shift)
            {
                cell._cellShift = shift;
                cell._hasFinal = false;
            }
            var ci = new LayoutInput
            {
                KnownWidth = cw,
                KnownHeight = ch,
                ParentWidth = innerW,
                ParentHeight = float.NaN,
                AvailableWidth = AvailableSpace.Definite(cw),
                AvailableHeight = AvailableSpace.MaxContent,
                Mode = RunMode.PerformLayout,
                Sizing = SizingMode.Inherent,
            };
            ComputeNode(cell, ci);
            // 单元格的父节点：行；匿名行时为行组或表格
            ref var row = ref g.Rows[r0];
            ref var grp = ref g.Groups[row.Group];
            float px = 0, py = 0;
            if (row.Node is not null)
            {
                px = gridLeft;
                py = g.RowY[r0];
            }
            else if (grp.Node is not null)
            {
                px = gridLeft;
                py = grp.Count > 0 ? g.RowY[grp.First] : 0;
            }
            RelativeOffset(cell.Style, innerW, innerH, rtl, out float dx, out float dy);
            cell._x = cx - px + dx;
            cell._y = cy - py + dy;
            cell._margin = default;
        }

        // 列与列组：覆盖所有行
        float colsTop = firstRowY, colsH = Math.Max(0, rowsBottom - firstRowY);
        for (int k = 0; k < g.ColNodeCount; k++)
        {
            ref var cn = ref g.ColNodes[k];
            float cx, cw;
            if (cn.Span <= 0 || cn.Start >= n) { cx = gridLeft; cw = 0; }
            else
            {
                int end = Math.Min(n, cn.Start + cn.Span);
                cw = SpanWidth(g, cn.Start, end - cn.Start, hs);
                cx = Math.Min(g.ColX[cn.Start], g.ColX[end - 1]);
            }
            float ox = 0, oy = 0;
            if (cn.Parent >= 0)
            {
                // 列组中的列：相对列组（列组先于它的列登记，位置已经写入）
                var pn = g.ColNodes[cn.Parent].Node;
                ox = pn._x;
                oy = pn._y;
            }
            PlacePart(cn.Node, cx - ox, colsTop - oy, cw, colsH, innerW, innerH, rtl);
        }

        // 折叠边框：记录格线位置（表格边框盒坐标）与各段的胜出边框
        if (collapse) StoreCollapsedBorders(node, g, rtl);

        // 行与行组的可滚动溢出（单元格可能超出行，例如跨行单元格）
        for (int r = 0; r < nRows; r++)
            if (g.Rows[r].Node is { } rn) FinishPart(rn);
        for (int gi = 0; gi < g.GroupCount; gi++)
            if (g.Groups[gi].Node is { } gn) FinishPart(gn);

        // 绝对定位的子节点：静态位置为内容盒起点
        for (int i = 0; i < g.OutOfFlow.Count; i++)
        {
            var c = g.OutOfFlow[i];
            c._staticX = contentLeft;
            c._staticY = contentTop;
            c._staticW = innerW;
            c._staticH = 0;
            c._staticAlignX = rtl ? AlignEnd : AlignStart;
            c._staticAlignY = AlignStart;
        }

        var top = RentList();
        CollectChildren(node, top, false);
        for (int i = 0; i < top.Count; i++)
        {
            var c = top[i];
            if (c.Style.IsOutOfFlow || c._hidden) continue;
            AccumulateExtent(c, ref extentR, ref extentB);
        }
        ReturnList(top);
        FinishContainer(node, w, h, baseline, pad, bor, extentR, extentB);
    }

    static bool AnyCollapsed(bool[] collapsed, int from, int to)
    {
        for (int i = from; i < to; i++)
            if (collapsed[i]) return true;
        return false;
    }

    /// <summary>行、行组、列、列组：由表格直接写入几何（不经 <see cref="ComputeNode"/>）。</summary>
    void PlacePart(LayoutNode n, float x, float y, float w, float h, float cbW, float cbH, bool rtl)
    {
        RelativeOffset(n.Style, cbW, cbH, rtl, out float dx, out float dy);
        n._x = x + dx;
        n._y = y + dy;
        n._w = w;
        n._h = h;
        n._margin = default;
        n._padding = default;
        n._border = default;
        n._baseline = float.NaN;
        n._scrollW = w;
        n._scrollH = h;
        n._isDirty = false;
        n._hidden = false;
        n._hasFinal = false;
        n._subtreeNeedsRound = true;
        n.ClearUsedTracks();
    }

    /// <summary>行 / 行组的收尾：可滚动溢出包含子节点；已定位时布局归属它的绝对定位后代。</summary>
    void FinishPart(LayoutNode n)
    {
        float extentR = 0, extentB = 0;
        var list = RentList();
        CollectChildren(n, list, false);
        for (int i = 0; i < list.Count; i++)
        {
            var c = list[i];
            if (c.Style.IsOutOfFlow || c._hidden) continue;
            AccumulateExtent(c, ref extentR, ref extentB);
        }
        ReturnList(list);
        if (n.Style.Position != Position.Static) LayoutOutOfFlow(n, ref extentR, ref extentB);
        n._scrollW = Math.Max(n._w, extentR);
        n._scrollH = Math.Max(n._h, extentB);
    }
}
