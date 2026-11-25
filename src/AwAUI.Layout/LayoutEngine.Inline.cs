using System;
using System.Collections.Generic;
using static AwAUI.Layout.LayoutMath;

namespace AwAUI.Layout;

// 行内内容节点（Display.InlineContent，design/27 §3.4）：节点本身按叶子处理（尺寸、min/max、宽高比与 ComputeLeaf 相同），
// 测量与基线经 InlineContentMeasure 回调；回调经 InlineLayoutContext 查询原子子节点的收缩适应尺寸（与块流中收缩适应的子节点相同的输入：
// 宽度未知、可用宽度 = 内容盒宽度、包含块宽度 = 内容盒宽度、高度不确定）。完整布局时回调给出子节点外边距盒的位置，引擎按同一输入
// 完整布局子节点（尺寸与测量时相同）。
//
// 缓存：子节点的输入只取决于内容盒的可用宽度，后者完全由本节点的约束决定，所以本节点按约束缓存的结果在子节点干净时有效；
// 子节点变脏时 MarkDirty 沿父链作废本节点。叶子测量的二级缓存（_mk0 / _mk1）不随子节点变脏而失效，行内内容节点不使用它。
public sealed partial class LayoutEngine
{
    readonly Stack<InlineLayoutContext> _inlineContexts = new();

    static bool IsInlineContent(LayoutNode node) => node.Style.Display == Display.InlineContent && node.Measure is InlineContentMeasure;

    InlineLayoutContext RentInlineContext(LayoutNode node, bool widthOnly)
    {
        var ctx = _inlineContexts.Count > 0 ? _inlineContexts.Pop() : new InlineLayoutContext();
        ctx._engine = this;
        ctx._node = node;
        ctx._widthOnly = widthOnly;
        ctx._arranging = false;
        return ctx;
    }

    void ReturnInlineContext(InlineLayoutContext ctx)
    {
        ctx._node = null;
        ctx._arranging = false;
        _inlineContexts.Push(ctx);
    }

    /// <summary>行内内容的测量（不经叶子测量缓存，见文件头）。</summary>
    Size MeasureInlineContent(LayoutNode node, in MeasureConstraints c, bool widthOnly)
    {
        var ctx = RentInlineContext(node, widthOnly);
        Size size;
        try
        {
            size = ((InlineContentMeasure)node.Measure!).MeasureInline(node, c, ctx);
        }
        finally
        {
            ReturnInlineContext(ctx);
        }
        float mw = size.Width, mh = size.Height;
        if (!(mw >= 0) || float.IsInfinity(mw)) mw = 0;
        if (!(mh >= 0) || float.IsInfinity(mh)) mh = 0;
        return new Size(Lim(mw), Lim(mh));
    }

    float InlineContentBaseline(LayoutNode node, Size contentSize, bool last)
    {
        var ctx = RentInlineContext(node, false);
        try
        {
            return ((InlineContentMeasure)node.Measure!).GetInlineBaseline(node, contentSize, ctx, last);
        }
        finally
        {
            ReturnInlineContext(ctx);
        }
    }

    /// <summary>
    /// 完整布局：回调放置子节点；没有放置的子节点隐藏。返回子节点在本节点边框盒坐标中的右 / 下延伸（可滚动溢出）。
    /// </summary>
    void ArrangeInlineContent(LayoutNode node, Size contentSize, in BoxEdges pad, in BoxEdges bor, out float extentRight, out float extentBottom)
    {
        var ctx = RentInlineContext(node, false);
        var children = node.ChildList;
        if (ctx._placed.Length < children.Count) ctx._placed = new bool[Math.Max(children.Count, ctx._placed.Length * 2)];
        Array.Clear(ctx._placed, 0, children.Count);
        ctx._arranging = true;
        ctx._contentWidth = contentSize.Width;
        ctx._contentLeft = bor.Left + pad.Left;
        ctx._contentTop = bor.Top + pad.Top;
        ctx._extentRight = ctx._extentBottom = 0;
        try
        {
            ((InlineContentMeasure)node.Measure!).ArrangeInline(node, contentSize, ctx);
            for (int i = 0; i < children.Count; i++)
                if (!ctx._placed[i]) HideSubtree(children[i]);
            extentRight = ctx._extentRight;
            extentBottom = ctx._extentBottom;
        }
        finally
        {
            ReturnInlineContext(ctx);
        }
    }

    /// <summary>原子子节点的输入：与块流中宽度为 auto、收缩适应的子节点相同（宽度未知，可用宽度与包含块宽度都是内容盒宽度）。</summary>
    static LayoutInput InlineChildInput(AvailableSpace width, RunMode mode, bool widthOnly, bool lastBaseline) => new()
    {
        KnownWidth = float.NaN,
        KnownHeight = float.NaN,
        ParentWidth = width.IsDefinite ? width.Value : float.NaN,
        ParentHeight = float.NaN,
        AvailableWidth = width,
        AvailableHeight = AvailableSpace.MaxContent,
        Mode = mode,
        Sizing = SizingMode.Inherent,
        RequestBaseline = mode == RunMode.ComputeSize && !widthOnly,
        RequestLastBaseline = mode == RunMode.ComputeSize && !widthOnly && lastBaseline,
        WidthOnly = widthOnly,
    };

    internal InlineChildMetrics MeasureInlineChild(LayoutNode child, AvailableSpace width, bool widthOnly, bool lastBaseline)
    {
        var cs = child.Style;
        if (cs.Display == Display.None) return new InlineChildMetrics(0, widthOnly ? float.NaN : 0, default, float.NaN, float.NaN);
        // 行内级盒的 auto 外边距按 0（CSS 2.1 §10.3.9）
        var margin = ResolveMargin(cs, width.IsDefinite ? width.Value : float.NaN, out _);
        var o = ComputeNode(child, InlineChildInput(width, RunMode.ComputeSize, widthOnly, lastBaseline));
        if (widthOnly) return new InlineChildMetrics(o.Width, float.NaN, margin, float.NaN, float.NaN);
        return new InlineChildMetrics(o.Width, o.Height, margin, o.Baseline, lastBaseline ? o.Last : float.NaN);
    }

    internal void PlaceInlineChild(InlineLayoutContext ctx, LayoutNode child, float x, float y)
    {
        var cs = child.Style;
        if (cs.Display == Display.None)
        {
            HideSubtree(child);
            return;
        }
        float cw = ctx._contentWidth;
        var margin = ResolveMargin(cs, cw, out _);
        ComputeNode(child, InlineChildInput(AvailableSpace.Definite(cw), RunMode.PerformLayout, false, false));
        var parent = ctx._node!;
        RelativeOffset(cs, cw, float.NaN, parent.Style.Direction == Direction.Rtl, out float dx, out float dy);
        float px = Or(x, 0), py = Or(y, 0);
        child._x = ctx._contentLeft + px + margin.Left + dx;
        child._y = ctx._contentTop + py + margin.Top + dy;
        child._margin = margin;
        AccumulateExtent(child, ref ctx._extentRight, ref ctx._extentBottom);
    }
}
