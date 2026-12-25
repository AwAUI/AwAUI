using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Cascade;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Layout;

namespace AwAUI.UI;

/// <summary>
/// 表格第 1 期的 UI 层（design/27 §5.2 第 4、5 项）：
/// <list type="bullet">
/// <item><b>折叠边框的绘制</b>：布局引擎解决格线冲突（<see cref="LayoutNode.CollapsedBorders"/>）；表格（或生成匿名表格的元素）在画完所有在流子元素之后
/// 按格线绘制各段，颜色与样式取胜出来源元素那条边的计算值。格线交点（近似 Chromium）：交点处四段中按冲突解决规则最优的一段穿过交点、覆盖整个交点方块
/// （横向宽为竖线中最宽者，纵向高为横线中最宽者），其余各段停在方块边上，互不重叠。线宽按设备像素分成两半，起始 / 上侧取较大的一半
/// （线中心在 .5 时对齐规则向后取整，与单元格的边一致）。</item>
/// <item><b>表格部件的盒绘制</b>：折叠边框模型中只画背景，圆角不适用；分离边框模型中行 / 列没有边框；<c>empty-cells: hide</c> 的空单元格（只在分离模型中）
/// 不画背景与边框。空单元格：没有在流的子元素、没有非空白文本（white-space 保留空白时空白也算内容）、没有 ::before / ::after。</item>
/// <item><b>失效</b>：表格部件的边框变化时，折叠边框的表格整体重绘（各段可能易主，延伸部分落在相邻单元格上）；行 / 列的 <c>visibility: collapse</c> 切换时重新布局。</item>
/// </list>
/// </summary>
public sealed partial class RenderPipeline
{
    static bool IsTableTrackDisplay(CssDisplay d) => d is CssDisplay.TableRow or CssDisplay.TableRowGroup or CssDisplay.TableHeaderGroup
        or CssDisplay.TableFooterGroup or CssDisplay.TableColumn or CssDisplay.TableColumnGroup;

    static bool IsTableInternalDisplay(CssDisplay d) => d == CssDisplay.TableCell || IsTableTrackDisplay(d);

    static bool IsTablePartDisplay(CssDisplay d) => d is CssDisplay.Table or CssDisplay.InlineTable || IsTableInternalDisplay(d);

    // ------------------------------------------------------------ 样式变化

    /// <summary>
    /// 表格部件的计算样式变化：行 / 行组 / 列 / 列组的 <c>visibility: collapse</c> 切换要重新映射布局样式并重排（visibility 本身只影响绘制）；
    /// 表格部件的边框变化时标记折叠边框的表格重绘（见类注释）。
    /// </summary>
    void OnTablePartStyleChanged(Element e, RenderBox box, ComputedStyle old, ComputedStyle next)
    {
        var d = next.Display;
        bool part = IsTablePartDisplay(d);
        bool oldPart = IsTablePartDisplay(old.Display);
        if (!part && !oldPart) return;
        if ((old.Visibility == CssVisibility.Collapse) != (next.Visibility == CssVisibility.Collapse) && (IsTableTrackDisplay(d) || IsTableTrackDisplay(old.Display)))
        {
            box.LayoutStyleDirty = true;
            e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
        }
        if (!ReferenceEquals(old.BorderGroup, next.BorderGroup) && !Equals(old.BorderGroup, next.BorderGroup)
            || old.Visibility != next.Visibility || old.BorderCollapse != next.BorderCollapse)
            MarkCollapsedTableForRepaint(e);
    }

    /// <summary>从表格部件向上找到它所属的表格元素（或生成其匿名表格的元素）；折叠边框模型时标记它自身重绘。</summary>
    static void MarkCollapsedTableForRepaint(Element e)
    {
        for (Element? x = e; x is not null; x = x.Parent)
        {
            var st = x.Render?.Style;
            if (st is null) return;
            if (st.Display is CssDisplay.Table or CssDisplay.InlineTable)
            {
                if (!ReferenceEquals(x, e) && st.BorderCollapse == CssBorderCollapse.Collapse) x.MarkDirty(ElementDirtyFlags.Paint);
                return;
            }
            if (IsTableInternalDisplay(st.Display)) continue;
            // 匿名表格：由这个元素绘制它的格线
            if (!ReferenceEquals(x, e) && st.BorderCollapse == CssBorderCollapse.Collapse) x.MarkDirty(ElementDirtyFlags.Paint);
            return;
        }
    }

    /// <summary>表格元素的 width / height 属性变化：表现提示随之变化，重算样式。</summary>
    internal void OnTableSizeAttributeChanged(Element element)
    {
        if (_tableLayout && ElementStyleView.IsTableHintTag(element.Tag)) element.MarkDirty(ElementDirtyFlags.Style);
    }

    // ------------------------------------------------------------ 盒绘制

    /// <summary>
    /// 表格部件的背景与边框（<see cref="PaintDecorations"/> 中代替 <see cref="BoxPainter.PaintBox"/>）。不是表格部件、或按普通盒绘制时返回 false。
    /// </summary>
    bool PaintTablePartBox(DrawingContext dc, RenderBox b, ComputedStyle s, in BackgroundContext bg)
    {
        var d = s.Display;
        bool table = d is CssDisplay.Table or CssDisplay.InlineTable;
        bool cell = d == CssDisplay.TableCell;
        bool track = IsTableTrackDisplay(d);
        if (!table && !cell && !track) return false;
        var node = b.Layout;
        if (node is null) return false;
        bool collapse = table ? node.CollapsedBorders is not null : InCollapsedTable(node);
        if (cell && !collapse && s.EmptyCells == CssEmptyCells.Hide && IsEmptyCell(b.Element)) return true;
        if (!collapse && !track) return false;
        var bw = node.Border;
        var widths = collapse ? new BoxPainter.BorderWidths(bw.Top, bw.Right, bw.Bottom, bw.Left) : default;
        BoxPainter.PaintTablePartBackground(dc, s, b.Border, widths, square: collapse, _scale, bg);
        return true;
    }

    /// <summary>表格内部盒（单元格、行、行组、列、列组）所在的表格是否按折叠边框模型布局。</summary>
    static bool InCollapsedTable(LayoutNode node)
    {
        var p = node.Parent;
        for (int i = 0; i < 4 && p is not null; i++, p = p.Parent)
            if (p.Style.Display == Display.Table) return p.CollapsedBorders is not null;
        return false;
    }

    /// <summary>
    /// 空单元格（CSS 2.1 §17.6.1.1）：没有 ::before / ::after，子节点只有不生成盒或脱离常规流的元素、以及被折叠掉的空白文本。
    /// </summary>
    bool IsEmptyCell(Element cell)
    {
        var (before, after) = GetGenerated(cell);
        if (before is not null || after is not null) return false;
        if (cell is TextElement te && !string.IsNullOrEmpty(te.Content)) return false;
        bool preserve = cell.Render?.Style?.WhiteSpace is CssWhiteSpace.Pre or CssWhiteSpace.PreWrap or CssWhiteSpace.BreakSpaces;
        bool lines = cell.Render?.Style?.WhiteSpace == CssWhiteSpace.PreLine;
        var ch = cell.Children;
        for (int i = 0; i < ch.Count; i++)
        {
            var c = ch[i];
            if (c is TextNodeElement t)
            {
                if (t.Text.Length == 0) continue;
                if (preserve || !IsCssWhitespace(t.Text) || (lines && t.Text.IndexOf('\n') >= 0)) return false;
                continue;
            }
            var cs = c.Render?.Style;
            if (cs is null) return false;
            if (cs.Display == CssDisplay.None || cs.Position is CssPosition.Absolute or CssPosition.Fixed) continue;
            return false;
        }
        return true;
    }

    // ------------------------------------------------------------ 格线

    /// <summary>元素绘制的折叠边框：自身是折叠边框的表格时它的格线，以及它生成的匿名表格的格线。</summary>
    void PaintCollapsedTableBorders(RenderBox b)
    {
        if (_dc is null || _suppress != 0) return;
        var node = b.Layout;
        if (node is null) return;
        var own = node.CollapsedBorders;
        TableBoxes? boxes = null;
        if (_hasTableBoxes) _tableBoxes.TryGetValue(b.Element, out boxes);
        if (own is null && boxes is null) return;
        // 格线在元素的盒局部坐标中录制（与 BoxPainter 的装饰相同）：虚线 / 点线 / 色带的非整数几何不随盒的绝对位置舍入
        var dc = _dc!;
        var border = b.Border;
        dc.Save();
        dc.Translate(border.X, border.Y);
        if (own is not null) PaintCollapsedGrid(own, 0, 0);
        if (boxes is not null) PaintAnonymousTableGrids(node, boxes);
        dc.Restore();
    }

    /// <summary>元素生成的匿名表格的格线（元素的盒局部坐标）。</summary>
    void PaintAnonymousTableGrids(LayoutNode node, TableBoxes boxes)
    {
        for (int i = 0; i < boxes.Used && i < boxes.Pool.Count; i++)
        {
            var t = boxes.Pool[i];
            if (t.Style.Display != Display.Table || t.CollapsedBorders is not { } cb) continue;
            // 匿名表格相对本元素的对齐偏移：沿布局父链累加到本元素的节点
            float ox = 0, oy = 0;
            var q = t;
            while (q is not null && !ReferenceEquals(q, node))
            {
                var r = q.SnappedBorderBox;
                ox += r.X;
                oy += r.Y;
                q = q.Parent;
            }
            if (q is null) continue;
            PaintCollapsedGrid(cb, ox, oy);
        }
    }

    /// <summary>元素绘制的格线（自身与它生成的匿名表格）可能伸出其边框盒的距离上限：最宽的格线宽度。</summary>
    float CollapsedBorderReach(RenderBox b)
    {
        float reach = b.Layout?.CollapsedBorders?.MaxWidth ?? 0;
        if (_hasTableBoxes && _tableBoxes.TryGetValue(b.Element, out var boxes))
            for (int i = 0; i < boxes.Used && i < boxes.Pool.Count; i++)
                if (boxes.Pool[i].CollapsedBorders is { } cb) reach = Math.Max(reach, cb.MaxWidth);
        return reach;
    }

    /// <summary>一段格线参与绘制时的宽度：不可见（none / hidden、来源元素不可见）时为 0。</summary>
    static float PaintedWidth(in CollapsedBorderSegment seg) =>
        seg.IsVisible && seg.Source?.Owner is RenderBox { Style.Visibility: CssVisibility.Visible } ? seg.Width : 0;

    /// <summary>
    /// 交点 (横线 r, 竖线 c) 上胜出的一段：0 = 横线上第 c - 1 列的段、1 = 第 c 列的段、2 = 竖线上第 r - 1 行的段、3 = 第 r 行的段；没有可见的段时为 -1。
    /// 同时给出横线段与竖线段中最宽者（交点方块的高与宽）。
    /// </summary>
    static int JointWinner(TableCollapsedBorders cb, int r, int c, out float hmax, out float vmax)
    {
        int R = cb.RowCount, C = cb.ColumnCount;
        int winner = -1;
        CollapsedBorderSegment best = default;
        hmax = vmax = 0;
        for (int k = 0; k < 4; k++)
        {
            CollapsedBorderSegment seg;
            switch (k)
            {
                case 0: if (c <= 0) continue; seg = cb.Horizontal(r, c - 1); break;
                case 1: if (c >= C) continue; seg = cb.Horizontal(r, c); break;
                case 2: if (r <= 0) continue; seg = cb.Vertical(c, r - 1); break;
                default: if (r >= R) continue; seg = cb.Vertical(c, r); break;
            }
            float w = PaintedWidth(seg);
            if (!(w > 0)) continue;
            if (k < 2) hmax = Math.Max(hmax, w);
            else vmax = Math.Max(vmax, w);
            if (winner < 0 || seg.Beats(best))
            {
                winner = k;
                best = seg;
            }
        }
        return winner;
    }

    /// <summary>线宽在线中心之前（左 / 上）的部分：设备像素的一半向上取整。</summary>
    float Before(float width)
    {
        int dev = (int)Math.Round(width * _scale);
        return (dev + 1) / 2 / _scale;
    }

    /// <summary>线宽在线中心之后（右 / 下）的部分。</summary>
    float After(float width)
    {
        int dev = (int)Math.Round(width * _scale);
        return (dev - (dev + 1) / 2) / _scale;
    }

    /// <summary>
    /// 一段线在交点处的端点：<paramref name="x"/> 是交点的线中心坐标，<paramref name="dir"/> 为 +1 时线段位于交点之后（右 / 下），-1 时之前；
    /// <paramref name="win"/>：本段是交点的胜者（穿过交点方块），否则停在方块边上。<paramref name="extent"/> 是方块在这一方向上的尺寸（垂直方向的最宽线）。
    /// </summary>
    float JointEnd(float x, int dir, bool win, float extent)
    {
        if (!(extent > 0)) return x;
        if (dir > 0) return win ? x - Before(extent) : x + After(extent);
        return win ? x + After(extent) : x - Before(extent);
    }

    void PaintCollapsedGrid(TableCollapsedBorders cb, float ox, float oy)
    {
        int R = cb.RowCount, C = cb.ColumnCount;
        if (R == 0 || C == 0 || !(cb.MaxWidth > 0)) return;
        var dc = _dc!;
        // 横线
        for (int r = 0; r <= R; r++)
        {
            float y = oy + cb.SnappedRowLine(r);
            for (int c = 0; c < C; c++)
            {
                var seg = cb.Horizontal(r, c);
                float w = PaintedWidth(seg);
                if (!(w > 0)) continue;
                float xa = ox + cb.SnappedColumnLine(c), xb = ox + cb.SnappedColumnLine(c + 1);
                // 线段从交点 (r, c) 走向交点 (r, c + 1)：ltr 向右，rtl 向左
                int dir = xb >= xa ? 1 : -1;
                int wa = JointWinner(cb, r, c, out _, out float va);
                int wb = JointWinner(cb, r, c + 1, out _, out float vb);
                float ea = JointEnd(xa, dir, wa == 1, va), eb = JointEnd(xb, -dir, wb == 0, vb);
                float x0 = Math.Min(ea, eb), x1 = Math.Max(ea, eb);
                if (!(x1 > x0)) continue;
                var rect = Rect.FromLTRB(x0, y - Before(w), x1, y + After(w));
                PaintSegment(dc, rect, seg);
            }
        }
        // 竖线
        for (int c = 0; c <= C; c++)
        {
            float x = ox + cb.SnappedColumnLine(c);
            for (int r = 0; r < R; r++)
            {
                var seg = cb.Vertical(c, r);
                float w = PaintedWidth(seg);
                if (!(w > 0)) continue;
                float ya = oy + cb.SnappedRowLine(r), yb = oy + cb.SnappedRowLine(r + 1);
                int wa = JointWinner(cb, r, c, out float ha, out _);
                int wb = JointWinner(cb, r + 1, c, out float hb, out _);
                float y0 = JointEnd(ya, 1, wa == 3, ha), y1 = JointEnd(yb, -1, wb == 2, hb);
                if (!(y1 > y0)) continue;
                var rect = Rect.FromLTRB(x - Before(w), y0, x + After(w), y1);
                PaintSegment(dc, rect, seg);
            }
        }
    }

    void PaintSegment(DrawingContext dc, Rect rect, in CollapsedBorderSegment seg)
    {
        var s = ((RenderBox)seg.Source!.Owner!).Style!;
        CssLineStyle style;
        CssColor color;
        switch (seg.Side)
        {
            case TableBorderSide.Top: style = s.BorderTopStyle; color = s.BorderTopColor; break;
            case TableBorderSide.Right: style = s.BorderRightStyle; color = s.BorderRightColor; break;
            case TableBorderSide.Bottom: style = s.BorderBottomStyle; color = s.BorderBottomColor; break;
            default: style = s.BorderLeftStyle; color = s.BorderLeftColor; break;
        }
        BoxPainter.PaintCollapsedBorderSegment(dc, rect, (int)seg.Side, style, s.ResolveColor(color), _scale);
    }

    // ------------------------------------------------------------ 匿名对象：空白文本的切换

    /// <summary>
    /// 结构未标脏、但子文本节点的内容在「纯空白 / 非空白」之间切换时，匿名表格对象可能变化（空白在表格内被丢弃）：返回 true 让调用方重建布局子节点列表。
    /// 只检查生成过表格对象的元素（<see cref="TableBoxes"/> 记录了上次整理时的纯空白文本）。
    /// </summary>
    bool TableWhitespaceChanged(Element e)
    {
        if ((e.DescendantDirtyFlags & ElementDirtyFlags.Layout) == 0 || !_tableBoxes.TryGetValue(e, out var boxes)) return false;
        var ch = e.Children;
        for (int i = 0; i < ch.Count; i++)
        {
            if (ch[i] is not TextNodeElement t || (t.DirtyFlags & ElementDirtyFlags.Layout) == 0) continue;
            if (IsCssWhitespace(t.Text) != boxes.WhitespaceTexts.Contains(t)) return true;
        }
        return false;
    }
}
