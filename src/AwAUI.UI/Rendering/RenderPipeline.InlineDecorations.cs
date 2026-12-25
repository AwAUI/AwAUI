using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Text;

namespace AwAUI.UI;

// 行内格式化上下文第 2 期（design/27 §3.2、§3.5、§3.6）：行内盒装饰。只在 RenderPipeline.InlineFormattingEnabled 开启时生效。
//
//   - 排版：行内元素（含行内的 ::before / ::after）在行内方向的 margin + border + padding 经 ParagraphBuilder.PushStyle(style, InlineBoxEdges)
//     成为行内盒的起止间距（逻辑起始 / 结束侧按元素自己的 direction 取物理的左 / 右），参与断行与定位；纵向的外边距 / 边框 / 内边距
//     不影响行高（CSS 2.1 §10.6.1），只影响绘制与几何。百分比相对包含块（行内格式化上下文的根）的内容宽度：构建段落时按段落盒上次排版的
//     宽度解析；测量时 TextParagraph 按可用宽度经 TextLayout.WithInlineBoxEdges 取共享整形结果的变体（固有尺寸按 0 解析，与 Chromium 相同），
//     几何遍历按最终宽度换上对应的布局与装饰表（TextParagraph.ApplyPercentBasis），所以结果与历史无关。块中行内拆开的元素只在真正的
//     起止处有间距（续段去掉起始间距、未结束的段去掉结束间距，ParagraphBuilder.SetInlineBoxEdges）。
//   - 绘制（box-decoration-break: slice）：按 TextLayout.GetInlineBoxFragments 的片段。每个片段把元素的边框盒画成「所有片段按元素的行内方向
//     拼成一条」时的整条（Strip，平移到本片段的位置），再裁剪到片段：背景按整条铺放（CSS Backgrounds 3 §5.3 slice 的语义），边框与
//     圆角只出现在整条的两端（起始片段画起始侧、结束片段画结束侧，中间片段两侧开口），box-shadow 在开口一侧被切掉。
//     背景与边框的纵向范围是内容区（ContentTop / ContentBottom）外扩纵向内边距与边框。复用 BoxPainter.PaintBox（背景色 / 渐变 / 背景图、
//     各种边框样式、内外阴影）。
//   - 顺序（近似 CSS 2.1 附录 E 的行内层）：段落中所有行内盒的背景 / 边框 / 阴影（树序）→ 选区 → 文字与装饰线 → 原子行内盒 → 行内盒的
//     outline。与规范的差异：后面元素的背景不会盖住前面元素的文字（文字统一在所有行内背景之上）。
//   - outline 与焦点环（:focus-visible 的 outline）按片段各画一个闭合的矩形，开口一侧不带圆角。
//   - 几何：有间距或纵向内边距 / 边框的元素，BoundingRect 取片段边框盒之并（没有的仍取文字区间的选区矩形之并）；命中测试中点落在片段
//     边框盒内即命中该元素（取最内层）；墨迹与损伤含片段的阴影与 outline 外扩。

/// <summary>行内元素已解析的盒属性（逻辑像素，物理方向；边框宽度已按设备像素对齐，与 <see cref="BoxPainter.GetBorderWidths"/> 相同）。</summary>
internal readonly struct InlineBoxMetrics : IEquatable<InlineBoxMetrics>
{
    public InlineBoxMetrics(float marginLeft, float marginRight, in BoxPainter.BorderWidths border,
        float paddingTop, float paddingRight, float paddingBottom, float paddingLeft)
    {
        MarginLeft = marginLeft;
        MarginRight = marginRight;
        BorderTop = border.Top;
        BorderRight = border.Right;
        BorderBottom = border.Bottom;
        BorderLeft = border.Left;
        PaddingTop = paddingTop;
        PaddingRight = paddingRight;
        PaddingBottom = paddingBottom;
        PaddingLeft = paddingLeft;
    }

    public readonly float MarginLeft, MarginRight;
    public readonly float BorderTop, BorderRight, BorderBottom, BorderLeft;
    public readonly float PaddingTop, PaddingRight, PaddingBottom, PaddingLeft;

    /// <summary>左侧的行内间距（外边距 + 边框 + 内边距）。</summary>
    public float Left => MarginLeft + BorderLeft + PaddingLeft;

    /// <summary>右侧的行内间距。</summary>
    public float Right => MarginRight + BorderRight + PaddingRight;

    /// <summary>边框盒与内容区不重合（有外边距、边框或内边距）：几何与命中测试按片段边框盒计算。</summary>
    public bool HasGeometry =>
        MarginLeft != 0 || MarginRight != 0 || BorderTop != 0 || BorderRight != 0 || BorderBottom != 0 || BorderLeft != 0
        || PaddingTop != 0 || PaddingRight != 0 || PaddingBottom != 0 || PaddingLeft != 0;

    public bool Equals(InlineBoxMetrics o) =>
        MarginLeft.Equals(o.MarginLeft) && MarginRight.Equals(o.MarginRight) && BorderTop.Equals(o.BorderTop) && BorderRight.Equals(o.BorderRight)
        && BorderBottom.Equals(o.BorderBottom) && BorderLeft.Equals(o.BorderLeft) && PaddingTop.Equals(o.PaddingTop) && PaddingRight.Equals(o.PaddingRight)
        && PaddingBottom.Equals(o.PaddingBottom) && PaddingLeft.Equals(o.PaddingLeft);

    public override bool Equals(object? obj) => obj is InlineBoxMetrics m && Equals(m);

    public override int GetHashCode() => HashCodeCompat.Combine(MarginLeft.GetHashCode(), MarginRight.GetHashCode(), PaddingTop.GetHashCode(), BorderTop.GetHashCode());
}

/// <summary>段落中的一个行内盒（<see cref="TextParagraph.Decorations"/> 的一项）。</summary>
internal readonly struct InlineDecoration
{
    public InlineDecoration(Element element, Element owner, int box, int depth, ComputedStyle style, in BoxPainter.BorderWidths border, float basis,
        bool openStart, bool openEnd)
    {
        Element = element;
        Owner = owner;
        Box = box;
        Depth = depth;
        Style = style;
        Border = border;
        Metrics = Resolve(style, border, basis);
        HasSpacing = HasSpacingOf(style, border);
        RightToLeft = style.Direction == CssDirection.Rtl;
        OpenStart = openStart;
        OpenEnd = openEnd;
    }

    InlineDecoration(in InlineDecoration d, in InlineBoxMetrics metrics, bool openEnd)
    {
        Element = d.Element;
        Owner = d.Owner;
        Box = d.Box;
        Depth = d.Depth;
        Style = d.Style;
        Border = d.Border;
        Metrics = metrics;
        HasSpacing = d.HasSpacing;
        RightToLeft = d.RightToLeft;
        OpenStart = d.OpenStart;
        OpenEnd = openEnd;
    }

    /// <summary>构建段落时的计算样式（解析百分比间距用）。</summary>
    public readonly ComputedStyle Style;

    /// <summary>对齐设备像素后的边框宽度。</summary>
    public readonly BoxPainter.BorderWidths Border;

    /// <summary>
    /// 有非零的行内外边距、边框或内边距（按计算值判断，百分比不论包含块宽度都算非零）：只含这样的空行内盒的行也不是空行
    /// （CSS 2.1 §9.2.2.1、§9.4.2）。与解析宽度无关，所以增量与整树重建得到相同的匿名段落。
    /// </summary>
    public readonly bool HasSpacing;

    /// <summary>盒的样式来源：行内元素，或行内的 <c>::before / ::after</c>。</summary>
    public readonly Element Element;

    /// <summary>命中测试的归属：行内元素自身；伪元素取原始元素。</summary>
    public readonly Element Owner;

    /// <summary>在段落 <see cref="TextLayout"/> 中的行内盒序号。</summary>
    public readonly int Box;

    /// <summary>相对段落根的嵌套深度（与 <see cref="InlineRange.Depth"/> 相同；伪元素取原始元素的深度）。</summary>
    public readonly int Depth;

    public readonly InlineBoxMetrics Metrics;

    /// <summary>元素的 direction 为 rtl：逻辑起始侧是物理右侧。</summary>
    public readonly bool RightToLeft;

    /// <summary>块中行内的续段：起始侧在前面的段落中（本段不画起始侧边框，没有起始间距）。</summary>
    public readonly bool OpenStart;

    /// <summary>块中行内：到段尾仍未结束（本段不画结束侧边框，没有结束间距）。</summary>
    public readonly bool OpenEnd;

    /// <summary>逻辑起始侧的行内间距（续段为 0）。</summary>
    public float StartEdge => OpenStart ? 0 : RightToLeft ? Metrics.Right : Metrics.Left;

    /// <summary>逻辑结束侧的行内间距（未结束的段为 0）。</summary>
    public float EndEdge => OpenEnd ? 0 : RightToLeft ? Metrics.Left : Metrics.Right;

    public InlineDecoration WithOpenEnd() => new(this, Metrics, true);

    /// <summary>百分比外边距 / 内边距按包含块宽度 <paramref name="basis"/> 重新解析。</summary>
    public InlineDecoration WithBasis(float basis) => new(this, Resolve(Style, Border, basis), OpenEnd);

    /// <summary>本盒的起止间距（<see cref="ParagraphBuilder.PushStyle(TextStyle, InlineBoxEdges)"/>）。</summary>
    public InlineBoxEdges Edges => new(StartEdge, EndEdge);

    public bool Same(in InlineDecoration o) =>
        ReferenceEquals(Element, o.Element) && ReferenceEquals(Owner, o.Owner) && Box == o.Box && Depth == o.Depth && Metrics.Equals(o.Metrics)
        && RightToLeft == o.RightToLeft && OpenStart == o.OpenStart && OpenEnd == o.OpenEnd;

    /// <summary>外边距（auto 为 0）与内边距（不小于 0）；百分比相对 <paramref name="basis"/>。</summary>
    static InlineBoxMetrics Resolve(ComputedStyle cs, in BoxPainter.BorderWidths border, float basis) => new(
        MarginOf(cs.MarginLeft, basis), MarginOf(cs.MarginRight, basis), border,
        PaddingOf(cs.PaddingTop, basis), PaddingOf(cs.PaddingRight, basis), PaddingOf(cs.PaddingBottom, basis), PaddingOf(cs.PaddingLeft, basis));

    /// <summary>计算值上有非零的行内外边距、边框或内边距（见 <see cref="HasSpacing"/>）。</summary>
    public static bool HasSpacingOf(ComputedStyle style, in BoxPainter.BorderWidths border) =>
        !border.IsZero || NonZero(style.MarginLeft) || NonZero(style.MarginRight) || NonZero(style.PaddingTop) || NonZero(style.PaddingRight)
        || NonZero(style.PaddingBottom) || NonZero(style.PaddingLeft);

    static bool NonZero(SizeValue v) => v.IsLengthPercentage && NonZero(v.Value);

    static bool NonZero(LengthPercentage v) => v.Calc is not null || v.Length != 0 || (v.HasPercentage && v.Percentage != 0);

    static float MarginOf(SizeValue v, float basis) => v.IsLengthPercentage ? LengthOf(v.Value, basis) : 0;

    static float PaddingOf(LengthPercentage v, float basis) => Math.Max(0, LengthOf(v, basis));

    static float LengthOf(LengthPercentage v, float basis)
    {
        float x = v.Resolve(basis);
        if (float.IsNaN(x) || float.IsInfinity(x)) return 0;
        return Math.Max(-InlineBoxEdges.MaxEdge, Math.Min(InlineBoxEdges.MaxEdge, x));
    }

    /// <summary>行内方向的外边距 / 内边距或纵向内边距用到了百分比（随包含块宽度变化）。</summary>
    public static bool HasPercentage(ComputedStyle cs) =>
        (cs.MarginLeft.IsLengthPercentage && !cs.MarginLeft.Value.IsFixed) || (cs.MarginRight.IsLengthPercentage && !cs.MarginRight.Value.IsFixed)
        || !cs.PaddingTop.IsFixed || !cs.PaddingRight.IsFixed || !cs.PaddingBottom.IsFixed || !cs.PaddingLeft.IsFixed;
}

/// <summary>行内盒的一个片段（段落局部坐标，未对齐设备像素）。</summary>
internal readonly struct InlineDecorationFragment
{
    public InlineDecorationFragment(Rect border, Rect strip, bool leftClosed, bool rightClosed, bool extendLeft, bool extendRight)
    {
        Border = border;
        Strip = strip;
        LeftClosed = leftClosed;
        RightClosed = rightClosed;
        ExtendLeft = extendLeft;
        ExtendRight = extendRight;
    }

    /// <summary>片段的边框盒：水平为片段范围去掉闭合一侧的外边距，纵向为内容区外扩纵向内边距与边框。</summary>
    public readonly Rect Border;

    /// <summary>所有片段拼成一条时整条的边框盒，平移到本片段的位置（slice：背景整体铺放，边框与圆角只在两端）。</summary>
    public readonly Rect Strip;

    /// <summary>片段左 / 右侧是元素真正的起止处（画该侧的边框与圆角）；否则开口。</summary>
    public readonly bool LeftClosed, RightClosed;

    /// <summary>整条在该侧的端点落在本片段上、但本片段该侧开口（续段、双向重排）：绘制时把整条向外延长，让边框与圆角落到片段之外。</summary>
    public readonly bool ExtendLeft, ExtendRight;
}

/// <summary>段落中各行内盒的片段（按装饰表的顺序），缓存在 <see cref="TextParagraph.DecorationGeometry"/>。</summary>
internal sealed class InlineDecorationGeometry
{
    public TextLayout? Layout;
    public float Width = float.NaN;
    public InlineDecoration[]? Decorations;

    /// <summary>第 i 个装饰的片段是 <see cref="Fragments"/> 的 [Starts[i], Starts[i + 1])。</summary>
    public int[] Starts = Array.Empty<int>();

    public readonly List<InlineDecorationFragment> Fragments = new();

    /// <summary>
    /// 装饰表换了：作废缓存并放开对旧布局与旧装饰表的引用（新的装饰表可能不再查询片段，缓存不会被覆盖，旧表中的元素——可能已被移除——
    /// 就一直可达）。片段列表的容量保留。
    /// </summary>
    public void Invalidate()
    {
        Layout = null;
        Width = float.NaN;
        Decorations = null;
        Fragments.Clear();
    }
}

public sealed partial class RenderPipeline
{
    /// <summary>构建段落时为行内元素（与行内伪元素）记录行内盒与起止间距（开启行内格式化时的匿名段落与 text 段落）。</summary>
    bool _decorateInline;

    /// <summary>当前段落解析百分比间距的包含块宽度，与是否用到了百分比。</summary>
    float _decoBasis;
    bool _decoPercent;

    /// <summary>当前段落的装饰表（与 <see cref="_segRanges"/> 平行的构建缓冲）。</summary>
    readonly List<InlineDecoration> _segDecos = new();

    readonly List<LineFragment> _lineFragments = new();
    readonly List<int> _fragmentOrder = new();

    // ------------------------------------------------------------ 排版

    /// <summary>
    /// 压入行内元素（或行内伪元素）的样式并开始它的行内盒：起止间距为行内方向的外边距 + 边框 + 内边距（<paramref name="openStart"/> 时
    /// 为续段，没有起始间距），记入装饰表。有间距或内边距 / 边框的空元素也算行内内容（CSS 2.1 §9.2.2.1：行盒不为空）。返回装饰表下标。
    /// </summary>
    int PushInlineBox(ParagraphBuilder builder, Element element, Element owner, ComputedStyle cs, TextStyle style, int depth, bool openStart)
    {
        if (InlineDecoration.HasPercentage(cs)) _decoPercent = true;
        var d = new InlineDecoration(element, owner, builder.InlineBoxCount, depth, cs, BoxPainter.GetBorderWidths(cs, _scale), _decoBasis, openStart, false);
        int box = builder.PushStyle(style, d.Edges);
        System.Diagnostics.Debug.Assert(box == d.Box);
        _segDecos.Add(d);
        return _segDecos.Count - 1;
    }

    /// <summary>块中行内：到段尾仍未结束的行内盒去掉结束间距，本段的结束侧开口。</summary>
    void OpenInlineBoxEnd(ParagraphBuilder builder, int deco)
    {
        var d = _segDecos[deco].WithOpenEnd();
        _segDecos[deco] = d;
        builder.SetInlineBoxEdges(d.Box, d.Edges);
    }

    /// <summary>开始记录一个段落的装饰表：百分比相对 <paramref name="basis"/>。</summary>
    void BeginDecorations(float basis)
    {
        _segDecos.Clear();
        _segGroups.Clear();
        _segGroup = -1;
        _decoBasis = basis;
        _decoPercent = false;
    }

    /// <summary>
    /// 换上本次记录的装饰表（<see cref="UpdateRanges"/> 调用，段落的布局已经换上）。返回装饰表是否变了（行内元素的边界要重算）。
    /// 用到百分比间距的段落记下解析时的包含块宽度，测量与几何遍历按实际宽度取变体（<see cref="TextParagraph.ApplyPercentBasis"/>）。
    /// </summary>
    bool UpdateDecorations(RenderBox b)
    {
        var para = b.Paragraph!;
        var old = para.Decorations;
        var list = _segDecos;
        bool same = (old?.Length ?? 0) == list.Count;
        for (int i = 0; same && i < list.Count; i++) same = old![i].Same(list[i]);
        if (!same)
        {
            para.Decorations = list.Count == 0 ? null : list.ToArray();
            para.DecorationGeometry?.Invalidate();
        }
        para.SetPercentEdges(_decoPercent ? _decoBasis : float.NaN);
        return !same;
    }

    /// <summary>段落盒上次排版的内容宽度（还没有排版时为 0）：构建段落时解析百分比间距的包含块宽度。</summary>
    static float PercentBasisOf(RenderBox? b) => b is { HasBox: true } ? b.ContentWidth : 0;

    /// <summary>
    /// 几何遍历：用到百分比间距的段落按最终的内容宽度（包含块宽度）换上对应的布局与装饰表；变了时段落重绘、行内元素的边界重算。
    /// </summary>
    void ApplyInlinePercentBasis(RenderBox b)
    {
        if (b.Paragraph is not { HasPercentEdges: true } para || !para.ApplyPercentBasis(b.ContentWidth)) return;
        b.Element.MarkDirtyQuiet(ElementDirtyFlags.Paint);
        if (!b.InlineBoundsStale)
        {
            b.InlineBoundsStale = true;
            _inlineBoundsPending.Add(b);
        }
    }

    // ------------------------------------------------------------ 片段几何

    /// <summary>段落（已按 <paramref name="width"/> 断行的宽度）各行内盒的片段几何；布局对象、宽度与装饰表都没变时取缓存。</summary>
    InlineDecorationGeometry DecorationGeometry(TextParagraph para, float width)
    {
        var tl = para.Layout;
        var g = para.DecorationGeometry ??= new InlineDecorationGeometry();
        var decos = para.Decorations;
        if (ReferenceEquals(g.Layout, tl) && g.Width.Equals(width) && ReferenceEquals(g.Decorations, decos)) return g;
        g.Layout = tl;
        g.Width = width;
        g.Decorations = decos;
        g.Fragments.Clear();
        int n = decos?.Length ?? 0;
        if (g.Starts.Length != n + 1) g.Starts = new int[n + 1];
        if (n == 0) return g;
        tl.Layout(width + TextParagraph.WidthSlack);
        var frags = _lineFragments;
        var order = _fragmentOrder;
        for (int i = 0; i < n; i++)
        {
            g.Starts[i] = g.Fragments.Count;
            ref readonly var d = ref decos![i];
            if ((uint)d.Box >= (uint)tl.InlineBoxCount) continue;
            frags.Clear();
            tl.GetInlineBoxFragments(d.Box, frags);
            if (frags.Count == 0) continue;
            AddFragments(g.Fragments, d, frags, order);
        }
        g.Starts[n] = g.Fragments.Count;
        frags.Clear();
        return g;
    }

    /// <summary>
    /// 一个行内盒的片段：边框盒、开口与 slice 的整条。整条按元素在第一个片段上的方向拼接（LTR 自左向右、RTL 自右向左，逐行），
    /// 每个片段的整条是把整条平移到让本片段落在它在整条中的位置；闭合一侧总是整条的端点，开口一侧不是（必要时延长）。
    /// </summary>
    // AddFragments 的复用缓冲（每个片段的边框盒、闭合侧、整条的两端；原来每个行内盒每次重算都分配 5 个数组与一个排序闭包）
    Rect[] _fragBorder = new Rect[8];
    bool[] _fragLeftClosed = new bool[8], _fragRightClosed = new bool[8];
    float[] _fragStripL = new float[8], _fragStripR = new float[8];

    void AddFragments(List<InlineDecorationFragment> result, in InlineDecoration d, List<LineFragment> frags, List<int> order)
    {
        var m = d.Metrics;
        // 起止间距中的外边距（逻辑方向）：闭合一侧去掉该侧间距里的外边距，边框盒从边框开始
        float startMargin = d.RightToLeft ? m.MarginRight : m.MarginLeft, endMargin = d.RightToLeft ? m.MarginLeft : m.MarginRight;
        int count = frags.Count;
        if (_fragBorder.Length < count)
        {
            int cap = Math.Max(count, _fragBorder.Length * 2);
            _fragBorder = new Rect[cap];
            _fragLeftClosed = new bool[cap];
            _fragRightClosed = new bool[cap];
            _fragStripL = new float[cap];
            _fragStripR = new float[cap];
        }
        var border = _fragBorder;
        var lc = _fragLeftClosed;
        var rc = _fragRightClosed;
        bool stripRtl = d.RightToLeft;
        for (int k = 0; k < count; k++)
        {
            var f = frags[k];
            if (f.IsStart) stripRtl = f.IsRightToLeft;
            bool startClosed = f.IsStart && !d.OpenStart, endClosed = f.IsEnd && !d.OpenEnd;
            bool rtl = f.IsRightToLeft;
            lc[k] = rtl ? endClosed : startClosed;
            rc[k] = rtl ? startClosed : endClosed;
            float l = f.Left + (!lc[k] ? 0 : rtl ? endMargin : startMargin), r = f.Right - (!rc[k] ? 0 : rtl ? startMargin : endMargin);
            if (r < l) r = l;
            float top = f.ContentTop - m.PaddingTop - m.BorderTop, bottom = f.ContentBottom + m.PaddingBottom + m.BorderBottom;
            if (bottom < top) bottom = top;
            border[k] = Rect.FromLTRB(l, top, r, bottom);
        }
        // 拼接顺序：按行，行内按元素方向的视觉顺序（插入排序：片段数很少，且不分配比较闭包）
        order.Clear();
        for (int k = 0; k < count; k++)
        {
            int at = order.Count;
            while (at > 0 && FragmentBefore(frags, border, k, order[at - 1], stripRtl)) at--;
            order.Insert(at, k);
        }
        float total = 0;
        for (int k = 0; k < count; k++) total += border[k].Width;
        var stripL = _fragStripL;
        var stripR = _fragStripR;
        float offset = 0;
        foreach (int k in order)
        {
            var bk = border[k];
            if (stripRtl)
            {
                stripR[k] = bk.Right + offset;
                stripL[k] = stripR[k] - total;
            }
            else
            {
                stripL[k] = bk.Left - offset;
                stripR[k] = stripL[k] + total;
            }
            offset += bk.Width;
        }
        for (int k = 0; k < count; k++)
        {
            var bk = border[k];
            float sl = stripL[k], sr = stripR[k];
            bool extendLeft = false, extendRight = false;
            const float eps = 1e-3f;
            if (lc[k]) sl = bk.Left;
            else if (sl >= bk.Left - eps) extendLeft = true;
            if (rc[k]) sr = bk.Right;
            else if (sr <= bk.Right + eps) extendRight = true;
            if (sr < sl) sr = sl;
            result.Add(new InlineDecorationFragment(bk, Rect.FromLTRB(sl, bk.Top, sr, bk.Bottom), lc[k], rc[k], extendLeft, extendRight));
        }
    }

    /// <summary>拼接顺序中片段 <paramref name="a"/> 是否排在 <paramref name="b"/> 之前：先按行，同一行按元素方向的视觉顺序。</summary>
    static bool FragmentBefore(List<LineFragment> frags, Rect[] border, int a, int b, bool rtl)
    {
        int la = frags[a].Line, lb = frags[b].Line;
        if (la != lb) return la < lb;
        int c = border[a].Left.CompareTo(border[b].Left);
        return rtl ? c > 0 : c < 0;
    }

    // ------------------------------------------------------------ 绘制

    /// <summary>行内盒是否有要画的背景、边框或阴影（outline 另算）。</summary>
    static bool PaintsInlineBox(ComputedStyle s)
    {
        if (!s.BoxShadow.IsNone || !s.BackgroundImage.IsNone) return true;
        if (!s.ResolveColor(s.BackgroundColor).IsTransparent) return true;
        return VisibleBorder(s.BorderTopWidth, s.BorderTopStyle) || VisibleBorder(s.BorderRightWidth, s.BorderRightStyle)
            || VisibleBorder(s.BorderBottomWidth, s.BorderBottomStyle) || VisibleBorder(s.BorderLeftWidth, s.BorderLeftStyle);

        static bool VisibleBorder(float width, CssLineStyle style) => width > 0 && style is not (CssLineStyle.None or CssLineStyle.Hidden);
    }

    static bool PaintsInlineOutline(ComputedStyle s) => s.OutlineStyle is not (CssLineStyle.None or CssLineStyle.Hidden) && s.OutlineWidth > 0;

    /// <summary>外阴影伸出边框盒的最大距离。</summary>
    float ShadowReach(ComputedStyle s)
    {
        float grow = 0;
        if (!s.BoxShadow.IsNone)
            foreach (var sh in s.BoxShadow.Shadows)
                if (!sh.Inset && !s.ResolveColor(sh.Color).IsTransparent)
                    grow = Math.Max(grow, BoxShadowReach(in sh, _scale));
        return !(grow >= 0) || float.IsInfinity(grow) ? 1e6f : grow;
    }

    static float OutlineReach(ComputedStyle s)
    {
        if (!PaintsInlineOutline(s)) return 0;
        float grow = Math.Abs(s.OutlineOffset.Resolve(0)) + s.OutlineWidth;
        return !(grow >= 0) || float.IsInfinity(grow) ? 1e6f : grow;
    }

    /// <summary>
    /// 段落局部坐标的矩形四边对齐设备像素（仍为段落局部坐标）。段落原点已对齐设备像素，所以与「加上原点后按绝对坐标对齐」在实数上相同，
    /// 但结果与段落的位置无关：装饰在段落局部坐标中录制，单元平移复用与整树重建逐位相同。
    /// </summary>
    Rect SnapRect(Rect r) => Rect.FromLTRB(Snap(r.Left), Snap(r.Top), Snap(r.Right), Snap(r.Bottom));

    /// <summary>
    /// 段落中各行内盒的背景、边框与 box-shadow（树序，画在文字之下；design/27 §3.5）。<paramref name="origin"/> 是段落对齐后的内容盒原点。
    /// 与文字一样在段落局部坐标中录制（<c>Save → Translate(origin) → … → Restore</c>，见 TextLayout.Paint）：片段的边框盒与整条在局部坐标中对齐，
    /// 宽高因此与段落的绝对位置无关；BoxPainter 再按片段（整条）的原点平移到盒局部坐标。
    /// </summary>
    /// <param name="labels">图层组的标签（第 3 期，见 <see cref="InlineEffects.DecoLabels"/>）：非空时只画标签为 <paramref name="label"/> 的盒。</param>
    void PaintInlineBoxes(RenderBox b, TextParagraph para, Point origin, int[]? labels = null, int label = -1)
    {
        if (para.Decorations is not { Length: > 0 } decos || _dc is not { } dc) return;
        InlineDecorationGeometry? g = null;
        bool opened = false;
        Rect cull = default;
        for (int i = 0; i < decos.Length; i++)
        {
            if (labels is not null && labels[i] != label) continue;
            ref readonly var d = ref decos[i];
            if (d.Element.Render is not { Style: { } s } eb || s.Visibility != CssVisibility.Visible || !PaintsInlineBox(s)) continue;
            g ??= DecorationGeometry(para, b.ContentWidth);
            int from = g.Starts[i], to = g.Starts[i + 1];
            if (from == to) continue;
            var images = BackgroundImagesFor(eb, s);
            if (images is not null && images.NotePainted()) _paintSideEffectSerial++;
            if (!opened)
            {
                opened = true;
                dc.Save();
                dc.Translate(origin.X, origin.Y);
                cull = _cull.Offset(-origin.X, -origin.Y);
            }
            var bw = BoxPainter.GetBorderWidths(s, _scale);
            var m = d.Metrics;
            float reach = ShadowReach(s) + 1;
            // background-clip: text：以元素文字区间的字形为遮罩（RenderPipeline.TextClip.cs），每个片段的整条背景只留在字形内
            bool textClip = BoxPainter.HasTextClip(s);
            if (textClip)
            {
                _inlineMaskLayout = para.Layout;
                _inlineMaskBox = eb;
                _inlineMaskRange = (uint)d.Box < (uint)para.Layout.InlineBoxCount ? para.Layout.GetInlineBoxRange(d.Box) : default;
            }
            for (int k = from; k < to; k++)
            {
                var f = g.Fragments[k];
                var border = SnapRect(f.Border);
                var strip = SnapRect(f.Strip);
                if (f.ExtendLeft || f.ExtendRight)
                {
                    // 开口一侧的端点延长到片段之外：该侧的边框与圆角被裁剪掉
                    float ext = Math.Max(bw.Left, bw.Right) + MaxRadius(BoxPainter.OuterShape(s, strip)) + 1;
                    strip = Rect.FromLTRB(f.ExtendLeft ? strip.Left - ext : strip.Left, strip.Top, f.ExtendRight ? strip.Right + ext : strip.Right, strip.Bottom);
                }
                // 内容盒相对整条的原点（BackgroundContext 的约定）：只由整条的宽高与盒属性得到
                var content = Rect.FromLTRB(bw.Left + m.PaddingLeft, bw.Top + m.PaddingTop,
                    strip.Width - bw.Right - m.PaddingRight, strip.Height - bw.Bottom - m.PaddingBottom);
                var viewport = new Rect(0, 0, _viewport.Width, _viewport.Height).Offset(-origin.X, -origin.Y);
                var bg = new BackgroundContext(content, images, cull, viewport: viewport);
                if (BoxPainter.HasFixedAttachment(s))
                {
                    _fixedBackgroundSerial++;
                    _absoluteContentSerial++;
                }
                if (textClip) bg = bg.WithTextMask(this, eb);
                bool clip = !(f.LeftClosed && f.RightClosed && strip == border);
                if (clip)
                {
                    dc.Save();
                    dc.ClipRect(Rect.FromLTRB(f.LeftClosed ? border.Left - reach : border.Left, border.Top - reach,
                        f.RightClosed ? border.Right + reach : border.Right, border.Bottom + reach));
                }
                BoxPainter.PaintBox(dc, s, strip, _scale, skipBackgroundColor: false, bg);
                if (clip) dc.Restore();
            }
            _inlineMaskLayout = null;
            _inlineMaskBox = null;
        }
        if (opened) dc.Restore();
    }

    static float MaxRadius(in RoundRect r) =>
        Math.Max(Math.Max(r.TopLeft.Width, r.TopRight.Width), Math.Max(r.BottomRight.Width, r.BottomLeft.Width));

    /// <summary>段落中是否有要画 outline 的行内盒。</summary>
    static bool HasInlineOutlines(TextParagraph para)
    {
        if (para.Decorations is not { } decos) return false;
        foreach (var d in decos)
            if (d.Element.Render?.Style is { } s && PaintsInlineOutline(s)) return true;
        return false;
    }

    /// <summary>
    /// 段落中各行内盒的 outline（含 :focus-visible 的焦点环），按片段各画一个闭合的矩形（开口一侧不带圆角）；画在文字与原子行内盒之后。
    /// </summary>
    /// <param name="labels">图层组的标签（第 3 期）：非空时只画标签为 <paramref name="label"/> 的盒。</param>
    void PaintInlineOutlines(RenderBox b, int[]? labels = null, int label = -1)
    {
        if (_suppress != 0 || _dc is not { } dc || b.Paragraph is not { IsEmpty: false, Decorations: { Length: > 0 } decos } para) return;
        var style = b.Kind == BoxKind.AnonymousText ? b.Element.Parent?.Render?.Style : b.Style;
        if (style is null || style.Visibility != CssVisibility.Visible) return;
        var origin = ContentOrigin(b);
        InlineDecorationGeometry? g = null;
        bool opened = false;
        for (int i = 0; i < decos.Length; i++)
        {
            if (labels is not null && labels[i] != label) continue;
            if (decos[i].Element.Render?.Style is not { } s || s.Visibility != CssVisibility.Visible || !PaintsInlineOutline(s)) continue;
            g ??= DecorationGeometry(para, b.ContentWidth);
            for (int k = g.Starts[i]; k < g.Starts[i + 1]; k++)
            {
                // 与行内盒的背景边框相同：在段落局部坐标中录制
                if (!opened)
                {
                    opened = true;
                    dc.Save();
                    dc.Translate(origin.X, origin.Y);
                }
                var f = g.Fragments[k];
                BoxPainter.PaintOutline(dc, s, SnapRect(f.Border), _scale, !f.LeftClosed, !f.RightClosed);
            }
        }
        if (opened) dc.Restore();
    }

    /// <summary>段落中行内盒装饰的墨迹（绝对坐标）：有背景 / 边框 / 阴影 / outline 的盒的片段边框盒，外扩阴影与 outline。</summary>
    Rect InlineDecorationInk(RenderBox b, TextParagraph para)
    {
        if (para.Decorations is not { Length: > 0 } decos) return default;
        var origin = ContentOrigin(b);
        InlineDecorationGeometry? g = null;
        Rect ink = default;
        for (int i = 0; i < decos.Length; i++)
        {
            if (decos[i].Element.Render?.Style is not { } s) continue;
            bool box = PaintsInlineBox(s), outline = PaintsInlineOutline(s);
            if (!box && !outline) continue;
            float grow = Math.Max(box ? ShadowReach(s) : 0, OutlineReach(s)) + 1;
            g ??= DecorationGeometry(para, b.ContentWidth);
            for (int k = g.Starts[i]; k < g.Starts[i + 1]; k++)
                ink = Union(ink, SnapRect(g.Fragments[k].Border).Offset(origin.X, origin.Y).Inflate(grow));
        }
        return ink;
    }

    // ------------------------------------------------------------ 几何与命中

    /// <summary>
    /// 行内元素在段落中的边界（绝对坐标，原点为 (<paramref name="ox"/>, <paramref name="oy"/>)）：有间距或纵向内边距 / 边框的元素取片段边框盒之并，
    /// 其余取文字区间的选区矩形之并。
    /// </summary>
    Rect InlineRangeRect(RenderBox b, TextParagraph para, in InlineRange r, float ox, float oy)
    {
        if (r.Deco >= 0 && para.Decorations is { } decos && r.Deco < decos.Length && decos[r.Deco].Metrics.HasGeometry)
        {
            var g = DecorationGeometry(para, b.ContentWidth);
            int from = g.Starts[r.Deco], to = g.Starts[r.Deco + 1];
            if (from < to)
            {
                var u = g.Fragments[from].Border;
                for (int k = from + 1; k < to; k++) u = Union(u, g.Fragments[k].Border);
                return new Rect(ox + u.X, oy + u.Y, u.Width, u.Height);
            }
        }
        return RangeBounds(para.Layout, r.Start, r.End, ox, oy);
    }

    /// <summary>
    /// 命中测试：段落局部坐标 <paramref name="pt"/> 落在哪个（有间距或纵向内边距 / 边框的）行内盒的片段边框盒内，取比 <paramref name="depth"/> 更深的
    /// 最内层；没有时返回 null。
    /// </summary>
    Element? InlineBoxAt(RenderBox pb, TextParagraph para, Point pt, ref int depth)
    {
        if (para.Decorations is not { Length: > 0 } decos) return null;
        InlineDecorationGeometry? g = null;
        Element? best = null;
        for (int i = 0; i < decos.Length; i++)
        {
            ref readonly var d = ref decos[i];
            if (d.Depth <= depth || !d.Metrics.HasGeometry) continue;
            g ??= DecorationGeometry(para, pb.ContentWidth);
            for (int k = g.Starts[i]; k < g.Starts[i + 1]; k++)
            {
                var r = g.Fragments[k].Border;
                if (pt.X < r.Left || pt.X >= r.Right || pt.Y < r.Top || pt.Y >= r.Bottom) continue;
                best = d.Owner;
                depth = d.Depth;
                break;
            }
        }
        return best;
    }

    /// <summary>段落是否有带几何（间距、纵向内边距或边框）的行内盒。</summary>
    static bool HasInlineBoxGeometry(TextParagraph? para)
    {
        if (para?.Decorations is not { } decos) return false;
        foreach (var d in decos)
            if (d.Metrics.HasGeometry) return true;
        return false;
    }

    /// <summary>
    /// 行内元素（没有自己的盒）的逐片段矩形（绝对坐标，GetClientRects 式；DevTools 高亮用）：有间距或纵向内边距 / 边框的取片段边框盒，
    /// 其余取文字区间的选区矩形。不在任何段落中时什么也不加。
    /// </summary>
    internal void GetInlineFragmentRects(Element inline, List<Rect> result)
    {
        var root = InlineRootOf(inline);
        if (root?.Render is not { } rb || inline.Render is not { Kind: BoxKind.Inline }) return;
        if (rb.Flow is { } flow)
        {
            foreach (var a in flow.Anonymous)
                if (a.Render is { HasBox: true } ab) AddFragmentRects(ab, inline, result);
        }
        else if (rb.HasBox) AddFragmentRects(rb, inline, result);
    }

    /// <summary>
    /// DevTools 盒模型（design/27 §3.6，第 3 期）：行内元素的逐行片段（边框盒，绝对坐标，带起止标记）与行内方向的起止间距；四个盒取片段之并
    /// （外边距只在行内方向）。元素不在任何段落中（或不是行内元素）时返回 null。
    /// </summary>
    internal Diagnostics.Inspection.BoxModelInfo? GetInlineBoxModel(Element inline)
    {
        var root = InlineRootOf(inline);
        if (root?.Render is not { } rb || inline.Render is not { Kind: BoxKind.Inline } || inline.IsTextNode) return null;
        var fragments = new List<Diagnostics.Inspection.InlineFragmentInfo>();
        InlineDecoration? first = null;
        if (rb.Flow is { } flow)
        {
            foreach (var a in flow.Anonymous)
                if (a.Render is { HasBox: true } ab) AddInlineBoxFragments(ab, inline, fragments, ref first);
        }
        else if (rb.HasBox) AddInlineBoxFragments(rb, inline, fragments, ref first);
        if (fragments.Count == 0) return null;
        var border = fragments[0].Border;
        for (int i = 1; i < fragments.Count; i++) border = Union(border, fragments[i].Border);
        var m = first?.Metrics ?? default;
        var margin = Rect.FromLTRB(border.Left - m.MarginLeft, border.Top, border.Right + m.MarginRight, border.Bottom);
        var padding = Deflate(border, m.BorderLeft, m.BorderTop, m.BorderRight, m.BorderBottom);
        var content = Deflate(padding, m.PaddingLeft, m.PaddingTop, m.PaddingRight, m.PaddingBottom);
        bool rtl = first?.RightToLeft ?? false;
        return new Diagnostics.Inspection.BoxModelInfo(margin, border, padding, content)
        {
            InlineFragments = fragments,
            InlineStart = rtl ? m.Right : m.Left,
            InlineEnd = rtl ? m.Left : m.Right,
        };

        static Rect Deflate(Rect r, float l, float t, float right, float bottom) =>
            Rect.FromLTRB(r.Left + l, r.Top + t, Math.Max(r.Left + l, r.Right - right), Math.Max(r.Top + t, r.Bottom - bottom));
    }

    void AddInlineBoxFragments(RenderBox b, Element inline, List<Diagnostics.Inspection.InlineFragmentInfo> result, ref InlineDecoration? first)
    {
        if (b.Paragraph is not { IsEmpty: false, Ranges: { } ranges } para) return;
        var tl = para.Layout;
        tl.Layout(b.ContentWidth + TextParagraph.WidthSlack);
        var o = ContentOrigin(b);
        foreach (var r in ranges)
        {
            if (!ReferenceEquals(r.Element, inline)) continue;
            if (r.Deco >= 0 && para.Decorations is { } decos && r.Deco < decos.Length)
            {
                var d = decos[r.Deco];
                first ??= d;
                var g = DecorationGeometry(para, b.ContentWidth);
                for (int k = g.Starts[r.Deco]; k < g.Starts[r.Deco + 1]; k++)
                {
                    var f = g.Fragments[k];
                    // 闭合的一侧是元素真正的起止处：逻辑起始侧在 RTL 中是右侧
                    bool start = d.RightToLeft ? f.RightClosed : f.LeftClosed, end = d.RightToLeft ? f.LeftClosed : f.RightClosed;
                    result.Add(new Diagnostics.Inspection.InlineFragmentInfo(f.Border.Offset(o.X, o.Y), start, end));
                }
                continue;
            }
            var rects = _rangeRects;
            rects.Clear();
            if (r.End > r.Start) tl.GetSelectionRects(new TextRange(r.Start, r.End), rects);
            for (int i = 0; i < rects.Count; i++) result.Add(new Diagnostics.Inspection.InlineFragmentInfo(rects[i].Offset(o.X, o.Y), i == 0 && !r.Split, i == rects.Count - 1));
            rects.Clear();
        }
    }

    void AddFragmentRects(RenderBox b, Element inline, List<Rect> result)
    {
        if (b.Paragraph is not { IsEmpty: false, Ranges: { } ranges } para) return;
        var tl = para.Layout;
        tl.Layout(b.ContentWidth + TextParagraph.WidthSlack);
        var o = ContentOrigin(b);
        float ox = o.X, oy = o.Y;
        foreach (var r in ranges)
        {
            if (!ReferenceEquals(r.Element, inline)) continue;
            if (r.Deco >= 0 && para.Decorations is { } decos && r.Deco < decos.Length && decos[r.Deco].Metrics.HasGeometry)
            {
                var g = DecorationGeometry(para, b.ContentWidth);
                for (int k = g.Starts[r.Deco]; k < g.Starts[r.Deco + 1]; k++)
                {
                    var f = g.Fragments[k].Border;
                    result.Add(new Rect(ox + f.X, oy + f.Y, f.Width, f.Height));
                }
                continue;
            }
            var rects = _rangeRects;
            rects.Clear();
            if (r.End > r.Start) tl.GetSelectionRects(new TextRange(r.Start, r.End), rects);
            foreach (var x in rects) result.Add(new Rect(ox + x.X, oy + x.Y, x.Width, x.Height));
            rects.Clear();
        }
    }
}
