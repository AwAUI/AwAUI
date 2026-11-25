using System;

namespace AwAUI.Layout;

/// <summary>
/// 行内内容节点（<see cref="Display.InlineContent"/>，design/27 §3.4）的测量：文本排版留在调用方（引擎不认识文字），
/// 原子子节点（行内块、行内 flex / 网格、替换元素 ...）由引擎布局。
/// <para>
/// 协议：求尺寸时引擎调用 <see cref="MeasureInline"/>，测量方经 <see cref="InlineLayoutContext.MeasureChild"/> 取得各子节点在给定可用宽度下的
/// 收缩适应尺寸与基线（复用引擎的缓存），据此更新占位尺寸、断行并返回内容盒尺寸；基线经 <see cref="GetInlineBaseline"/>；完整布局时
/// 引擎调用 <see cref="ArrangeInline"/>，测量方以内容盒的最终宽度求出每个子节点外边距盒的位置并调用
/// <see cref="InlineLayoutContext.PlaceChild"/>（引擎随即按同样的约束完整布局该子节点）。没有放置的子节点被隐藏（布局结果清零）。
/// </para>
/// <para>
/// 子节点的约束只取决于内容盒的可用宽度（包含块宽度即该宽度，高度不确定），所以引擎按节点的约束缓存的结果在子节点干净时仍然有效；
/// 子节点变化会经 <see cref="LayoutNode.MarkDirty"/> 作废本节点的缓存。测量过程中不得修改布局树。
/// </para>
/// </summary>
public abstract class InlineContentMeasure : LayoutMeasure
{
    /// <summary>
    /// 在约束下测量内容盒尺寸。<paramref name="constraints"/> 的宽度为 min-content / max-content 时，子节点按对应的固有宽度贡献参与
    /// （<see cref="InlineLayoutContext.MeasureChild"/> 传入同样的可用空间）。<see cref="InlineLayoutContext.WidthOnly"/> 为 true 时
    /// 引擎只使用返回的宽度。
    /// </summary>
    public abstract Size MeasureInline(LayoutNode node, in MeasureConstraints constraints, InlineLayoutContext context);

    /// <summary>
    /// 内容盒宽度为 <paramref name="contentSize"/>.Width 时第一条（<paramref name="last"/> 为 false）或最后一条基线到内容盒顶部的距离；
    /// 没有时返回 NaN。
    /// </summary>
    public abstract float GetInlineBaseline(LayoutNode node, Size contentSize, InlineLayoutContext context, bool last);

    /// <summary>完整布局：按最终内容盒尺寸放置子节点（<see cref="InlineLayoutContext.PlaceChild"/>）。</summary>
    public abstract void ArrangeInline(LayoutNode node, Size contentSize, InlineLayoutContext context);
}

/// <summary>原子行内子节点的测量结果（<see cref="InlineLayoutContext.MeasureChild"/>）。</summary>
public readonly struct InlineChildMetrics
{
    internal InlineChildMetrics(float width, float height, BoxEdges margin, float baseline, float lastBaseline)
    {
        Width = width;
        Height = height;
        Margin = margin;
        Baseline = baseline;
        LastBaseline = lastBaseline;
    }

    /// <summary>边框盒宽度。</summary>
    public float Width { get; }

    /// <summary>边框盒高度；只求宽度时为 NaN。</summary>
    public float Height { get; }

    /// <summary>解析后的外边距（<c>auto</c> 按 0；百分比相对可用宽度，可用宽度不确定时按 0）。</summary>
    public BoxEdges Margin { get; }

    /// <summary>外边距盒宽度。</summary>
    public float OuterWidth => Width + Margin.Left + Margin.Right;

    /// <summary>外边距盒高度。</summary>
    public float OuterHeight => Height + Margin.Top + Margin.Bottom;

    /// <summary>第一条基线到边框盒顶部的距离；没有基线或只求宽度时为 NaN。</summary>
    public float Baseline { get; }

    /// <summary>最后一条基线到边框盒顶部的距离（只在请求时计算，否则为 NaN；没有单独的最后基线时等于 <see cref="Baseline"/>）。</summary>
    public float LastBaseline { get; }
}

/// <summary>
/// <see cref="InlineContentMeasure"/> 回调中引擎提供的子节点查询与放置。只在回调期间有效（引擎复用实例），不能跨回调保存。
/// </summary>
public sealed class InlineLayoutContext
{
    internal LayoutEngine? _engine;
    internal LayoutNode? _node;
    internal bool _widthOnly, _arranging;
    internal float _contentWidth, _contentLeft, _contentTop;
    internal bool[] _placed = Array.Empty<bool>();
    internal float _extentRight, _extentBottom;

    internal InlineLayoutContext() { }

    LayoutNode Node => _node ?? throw new InvalidOperationException("InlineLayoutContext 只在 InlineContentMeasure 的回调期间有效。");

    /// <summary>原子子节点数（与布局子节点一一对应）。</summary>
    public int ChildCount => Node.ChildCount;

    public LayoutNode GetChild(int index) => Node.GetChild(index);

    /// <summary>引擎本次只需要宽度（固有宽度查询）：测量方可以不排出高度。</summary>
    public bool WidthOnly => _widthOnly;

    /// <summary>
    /// 第 <paramref name="index"/> 个子节点在可用宽度 <paramref name="width"/>（内容盒的宽度，也是子节点的包含块宽度；min-content /
    /// max-content 求固有宽度贡献）下的收缩适应尺寸、外边距与基线。
    /// </summary>
    /// <param name="widthOnly">只需要宽度（不求高度与基线）。</param>
    /// <param name="lastBaseline">同时求最后一条基线（行内块）。</param>
    public InlineChildMetrics MeasureChild(int index, AvailableSpace width, bool widthOnly = false, bool lastBaseline = false)
    {
        var node = Node;
        return _engine!.MeasureInlineChild(node.GetChild(index), width, widthOnly, lastBaseline);
    }

    /// <summary>
    /// 完整布局（<see cref="InlineContentMeasure.ArrangeInline"/> 中）：把第 <paramref name="index"/> 个子节点的外边距盒左上角放在相对内容盒原点的
    /// (<paramref name="x"/>, <paramref name="y"/>) 处，并以内容盒的最终宽度完整布局它（尺寸与 <see cref="MeasureChild"/> 在该宽度下的结果相同）。
    /// </summary>
    public void PlaceChild(int index, float x, float y)
    {
        var node = Node;
        if (!_arranging) throw new InvalidOperationException("PlaceChild 只能在 ArrangeInline 中调用。");
        _placed[index] = true;
        _engine!.PlaceInlineChild(this, node.GetChild(index), x, y);
    }
}
