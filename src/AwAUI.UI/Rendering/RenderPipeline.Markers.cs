using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Layout;
using AwAUI.Text;

namespace AwAUI.UI;

// 列表标记（CSS Lists 3 §3）：display: list-item 的元素生成 ::marker。它与 ::before / ::after 一样是帧管线私有的
// GeneratedContentElement（Parent 是列表项，命中报告列表项，不在 Children 中，文本选择不收集它）。文字由计数器阶段求出
// （RenderPipeline.Counters.cs：content: normal 时按 list-style-type 表示 list-item 计数器），放置方式取决于 list-style-position：
//
//   - outside：不进入布局树（不影响列表项的布局）。标记是一段不换行的文字，按自身的 max-content 宽度排版；
//     几何遍历访问列表项时把它放在列表项边框盒的行内起始边之外（LTR 在左、RTL 在右），基线与列表项第一行的基线对齐
//     （列表项没有基线时与内容盒顶边对齐）。列表项内部布局变化而列表项自身几何不变时，布局阶段末尾按登记补放。
//   - inside：作为列表项的第一个行内内容——第一个布局子节点是段落（裸文本、text / span、带文字的 ::before）时把标记文字
//     以 ::marker 的样式加进该段落开头；否则（第一个子节点是块级盒或没有子节点）标记作为第一个块级布局子节点单独成行。
//     列表项自身是段落时加进它自己的段落。
public sealed partial class RenderPipeline
{
    readonly HashSet<GeneratedContentElement> _markers = new();
    readonly List<Element> _markerFixups = new();

    /// <summary>当前存在的 <c>::marker</c> 数目（测试用）。</summary>
    internal int MarkerCount => _markers.Count;

    /// <summary>元素的 <c>::marker</c>（没有时为 null）。</summary>
    internal GeneratedContentElement? GetMarker(Element e)
    {
        if (_markers.Count == 0 || e is GeneratedContentElement or AnonymousBlockElement || e.IsTextNode || e.Render is not { } box) return null;
        return box.GetView(this).Marker;
    }

    /// <summary>生成自己的盒的标记（outside，或没有行内承载段落的 inside）；<see cref="LayoutMapper.PaintOrder"/> 用。</summary>
    internal static GeneratedContentElement? MarkerBoxOf(Element e) =>
        e.Root?.Pipeline is RenderPipeline p && p.GetMarker(e) is { } m && (m.Outside || m.Host is null) ? m : null;

    // ------------------------------------------------------------ 样式

    /// <summary>
    /// ::marker 是否生成：content 为 none 时不生成；normal 时取决于 list-style-type 或 list-style-image（图像不可用时回退到类型，
    /// 类型也是 none 时标记为空，见 RenderPipeline.MarkerImages.cs）。
    /// </summary>
    static bool MarkerGenerates(ComputedStyle markerStyle, ComputedStyle item) => markerStyle.Content.Kind switch
    {
        CssContentKind.None => false,
        CssContentKind.List => true,
        _ => !item.ListStyleType.IsNone || HasListImage(item),
    };

    /// <summary>列表项的样式重算之后：解析 ::marker 的样式，创建、更新或移除标记。</summary>
    void UpdateMarker(Element e, RenderBox box, ComputedStyle style)
    {
        var view = box.GetView(this);
        ComputedStyle? ms = null;
        // list-style-type: none 且没有带 content 的 ::marker 规则时一定没有标记，不必解析
        if (style.Display == CssDisplay.ListItem && e is not ReplacedElement
            && (!style.ListStyleType.IsNone || HasListImage(style) || _invalidation.UsesMarkerContent))
        {
            ms = ResolvePseudo(view, style, PseudoElementKind.Marker);
            if (ms is not null && !MarkerGenerates(ms, style)) ms = null;
        }
        var m = view.Marker;
        if (ms is null)
        {
            if (m is not null)
            {
                RemoveMarker(e, m);
                view.Marker = null;
            }
            return;
        }
        bool created = false;
        if (m is null)
        {
            m = view.Marker = new GeneratedContentElement(e, PseudoElementKind.Marker) { UsesCounters = true };
            _markers.Add(m);
            created = true;
        }
        m._root = e._root;
        var gb = RenderBox.Get(m);
        var old = gb.Style;
        bool outside = style.ListStylePosition == CssListStylePosition.Outside;
        if (created || m.Outside != outside)
        {
            m.Outside = outside;
            m.LayoutDirty = true;
        }
        // 文字由计数器阶段求出：新标记或 content 变化时要重算
        if (old is null || !Equals(old.Content, ms.Content)) _countersDirty = true;
        gb.Style = ms;
        var diff = ComputedStyle.Diff(old, ms);
        if ((diff & (StyleDifference.Structure | StyleDifference.Layout)) != 0)
        {
            gb.LayoutStyleDirty = true;
            m.LayoutDirty = true;
        }
        else if ((diff & (StyleDifference.Paint | StyleDifference.Composite)) != 0 || (old is not null && DecorationChanged(old, ms)))
            m.PaintDirty = true;
        // list-style-image：登记 / 释放图片缓存项；可用的图像变化（含从无到有）时重新排版
        if (m.ListImage is not null || HasListImage(style))
        {
            ReconcileMarkerImage(e, m, style);
            var use = MarkerImageFor(m);
            if (!ReferenceEquals(use, m.ImageUse) && !(use?.SameAs(m.ImageUse) ?? false)) m.LayoutDirty = true;
        }
        if (m.LayoutDirty || m.PaintDirty) MarkerChanged(e, m);
    }

    void RemoveMarker(Element e, GeneratedContentElement m)
    {
        _markers.Remove(m);
        m.ListImage?.Release();
        m.ListImage = null;
        m.ImageUse = null;
        MarkHostDirty(m.Host);
        m.Host = null;
        if (m.Render is { } gb)
        {
            if (gb.HasBox)
            {
                DamageBox(gb);
                InvalidateCache(gb);
            }
            gb.HasBox = false;
            gb.Geometry = default;
            gb.Layout?.Parent?.RemoveChild(gb.Layout);
        }
        m._root = null;
        e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    /// <summary>标记的文字或样式变化：标脏列表项与承载段落，登记补放 outside 标记。</summary>
    void MarkerChanged(Element e, GeneratedContentElement m)
    {
        e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
        MarkHostDirty(m.Host);
        QueueMarkerFixup(e);
        if (m.Render is { HasBox: true } gb)
        {
            DamageBox(gb);
            InvalidateCache(gb);
        }
    }

    void QueueMarkerFixup(Element e)
    {
        var b = RenderBox.Get(e);
        if (b.MarkerStale) return;
        b.MarkerStale = true;
        _markerFixups.Add(e);
    }

    static void MarkHostDirty(Element? host)
    {
        if (host is GeneratedContentElement g) g.LayoutDirty = true;
        else host?.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    // ------------------------------------------------------------ 布局

    /// <summary>
    /// inside 标记的承载段落：列表项的第一个在流内容是段落（带文字的行内 ::before、裸文本、<c>text</c> / <c>span</c>）时为它，
    /// 否则为 null（标记单独成为第一个块级布局子节点）。<c>display: none</c> 与绝对 / 固定定位的子节点跳过。
    /// </summary>
    static Element? InlineMarkerHost(Element e, GeneratedContentElement? before)
    {
        if (before?.Render?.Style is { } bs && !OutOfFlow(bs) && bs.Display != CssDisplay.None)
        {
            if (before.Text.Length > 0) return bs.Display == CssDisplay.Inline ? before : null;
            if (bs.Display != CssDisplay.Inline) return null;
        }
        var ch = e.Children;
        for (int i = 0; i < ch.Count; i++)
        {
            var c = ch[i];
            if (c.IsTextNode) return c;
            var cs = c.Render?.Style;
            if (cs is null) return null;
            if (cs.Display == CssDisplay.None || OutOfFlow(cs)) continue;
            return (c is TextElement || string.Equals(c.Tag, "span", StringComparison.Ordinal)) && c is not InputElement ? c : null;
        }
        return null;

        static bool OutOfFlow(ComputedStyle s) => s.Position is CssPosition.Absolute or CssPosition.Fixed;
    }

    /// <summary>容器列表项同步布局子节点时：确定 inside 标记的承载段落；需要单独成行时把标记加进布局子节点列表。</summary>
    void SyncMarkerChild(Element e, GeneratedContentElement? before, List<LayoutNode> desired)
    {
        if (GetMarker(e) is not { } m) return;
        var host = m.Outside ? null : InlineMarkerHost(e, before);
        if (!ReferenceEquals(m.Host, host))
        {
            MarkHostDirty(m.Host);
            m.Host = host;
            MarkHostDirty(host);
        }
        if (host is not null) HideMarkerBox(m);
        else if (!m.Outside) AddGeneratedNode(m, desired);
    }

    /// <summary>标记并入段落（inside）：不再有自己的盒。</summary>
    void HideMarkerBox(GeneratedContentElement m)
    {
        if (m.Render is not { } gb) return;
        if (gb.HasBox)
        {
            DamageBox(gb);
            InvalidateCache(gb);
        }
        gb.HasBox = false;
        gb.Geometry = default;
        gb.Paragraph = null;
    }

    /// <summary>段落 <paramref name="paragraph"/> 是否承载 <paramref name="owner"/> 的 inside 标记（是则返回标记）。</summary>
    GeneratedContentElement? InlineMarkerFor(Element? owner, Element paragraph) =>
        owner is not null && GetMarker(owner) is { Outside: false } m && ReferenceEquals(m.Host, paragraph) ? m : null;

    /// <summary>列表项布局同步时：outside 标记的段落（不进入布局树）、inside 单独成行的标记（与 ::before 一样同步）。</summary>
    int SyncMarker(Element e, bool force)
    {
        if (GetMarker(e) is not { } m) return 0;
        if (!m.Outside) return m.Host is null ? SyncGenerated(m, force) : 0;
        if (m.Render is not { Style: not null } gb) return 0;
        gb.Kind = BoxKind.Paragraph;
        // 由 inside 改为 outside：布局节点已在列表项同步子节点时移出，这里确保它不再挂在任何父节点上
        if (gb.Layout?.Parent is { } parent) parent.RemoveChild(gb.Layout);
        int paragraphs = 0;
        if (gb.Paragraph is null || force || m.LayoutDirty || m.PaintDirty)
        {
            paragraphs = 1;
            var tl = BuildParagraph(gb, force ? null : gb.Paragraph?.Layout, out bool empty, out float maxFont);
            if (gb.Paragraph is null) gb.Paragraph = new TextParagraph(tl, empty);
            else
            {
                gb.Paragraph.Layout = tl;
                gb.Paragraph.IsEmpty = empty;
            }
            gb.Paragraph.MaxFontSize = maxFont;
        }
        m.LayoutDirty = m.PaintDirty = false;
        // 列表项内部的布局变化可能移动第一行的基线而不改变列表项的盒：布局之后补放
        QueueMarkerFixup(e);
        return paragraphs;
    }

    // ------------------------------------------------------------ 几何

    /// <summary>
    /// 放置 outside 标记：宽度取标记文字的 max-content 宽度，行内方向紧贴列表项边框盒的起始边之外，
    /// 基线与列表项的第一条基线对齐。<paramref name="scrollOnly"/> 与 <see cref="WalkGeometry"/> 的含义相同。
    /// </summary>
    void PlaceOutsideMarker(Element e, RenderBox box, bool scrollOnly)
    {
        box.MarkerStale = false;
        if (box.GetView(this).Marker is not { Outside: true } m || m.Render is not { Style: not null } gb) return;
        if (!box.HasBox || gb.Paragraph is not { } para)
        {
            if (gb.HasBox) HideMarkerBox(m);
            return;
        }
        float w = 0, h = 0, ascent = 0;
        if (!para.IsEmpty)
        {
            var tl = para.Layout;
            tl.Layout(float.PositiveInfinity);
            w = tl.MaxIntrinsicWidth;
            tl.Layout(w + TextParagraph.WidthSlack);
            h = tl.Height;
            ascent = tl.FirstBaseline;
            if (!(ascent >= 0) || float.IsInfinity(ascent)) ascent = 0;
        }
        bool rtl = box.Style?.Direction == CssDirection.Rtl;
        float baseline = box.Layout?.Baseline ?? float.NaN;
        float top = float.IsNaN(baseline) || float.IsInfinity(baseline) ? box.ContentY : box.Border.Y + baseline - ascent;
        float x = rtl ? box.Border.Right : box.Border.X - w;
        float left = Snap(x), right = Snap(x + w), y = Snap(top);
        var abs = new Rect(left, y, right - left, Snap(top + h) - y);
        if (scrollOnly && gb.HasBox)
        {
            float ddx = abs.X - gb.Border.X, ddy = abs.Y - gb.Border.Y;
            if ((ddx != 0 || ddy != 0) && (gb.Ink.Width > 0 || gb.Ink.Height > 0)) gb.Ink = gb.Ink.Offset(ddx, ddy);
        }
        bool had = gb.HasBox;
        gb.Border = abs;
        gb.HasBox = true;
        gb.ContentX = abs.X;
        gb.ContentY = abs.Y;
        gb.ContentWidth = w;
        gb.ContentHeight = h;
        m.BoundingRect = abs;
        // 局部几何与位置无关（见 LocalGeometry）：内容盒与对齐后的标记盒重合
        var geometry = new PaintGeometry(abs.Width, abs.Height, 0, 0, w, h, abs.Width, abs.Height, 0);
        if (!geometry.Equals(gb.Geometry))
        {
            gb.Geometry = geometry;
            if (scrollOnly) InvalidateCache(gb);
            else OnGeometryChanged(gb, self: true);
        }
        float offX = abs.X - box.Border.X, offY = abs.Y - box.Border.Y;
        if (!had || offX != gb.OffsetX || offY != gb.OffsetY)
        {
            bool noise = had && ToleratesOffsetNoise(gb) && SameDeviceOffset(gb.OffsetX, gb.OffsetY, offX, offY, abs.X, abs.Y, box.Border.X, box.Border.Y);
            gb.OffsetX = offX;
            gb.OffsetY = offY;
            if (noise) OnOffsetNoise(box);
            else if (!scrollOnly) OnGeometryChanged(gb, self: false);
            else InvalidateCache(box);
        }
    }

    // ------------------------------------------------------------ 绘制

    readonly List<Rect> _symbolRects = new();

    /// <summary>
    /// disc / circle / square 标记画成图形：直径约 0.33em，水平居中于符号字符所占的位置，垂直中心在基线之上约 0.3em
    /// （与浏览器按字体上伸部算出的位置相近）。实心圆、1px 左右的空心圆与实心方块，颜色取 ::marker 的 color。
    /// </summary>
    void PaintMarkerSymbol(TextLayout tl, Point origin, ComputedStyle style, byte symbol)
    {
        if (_dc is not { } dc) return;
        float fs = style.FontSize;
        float d = Math.Max(1f / _scale, fs * 0.33f);
        _symbolRects.Clear();
        tl.GetSelectionRects(new TextRange(0, 1), _symbolRects);
        // 与段落文字一样在局部坐标中录制（原点已对齐设备像素）：圆点的抗锯齿边缘不随标记的绝对位置舍入
        float cx = _symbolRects.Count > 0 ? _symbolRects[0].X + _symbolRects[0].Width / 2 : d / 2;
        float cy = tl.FirstBaseline - fs * 0.3f;
        var rect = new Rect(cx - d / 2, cy - d / 2, d, d);
        var color = style.ResolveColor(style.Color);
        dc.Save();
        dc.Translate(origin.X, origin.Y);
        switch (symbol)
        {
            case 1:
                dc.FillEllipse(rect, color);
                break;
            case 2:
            {
                float w = Math.Max(1f / _scale, d / 5);
                dc.StrokeRoundRect(new RoundRect(rect.Inflate(-w / 2), (d - w) / 2), color, new Stroke(w));
                break;
            }
            default:
                dc.FillRect(rect, color);
                break;
        }
        dc.Restore();
    }

    /// <summary>布局阶段末尾：放置几何遍历没有访问到的、需要重新放置的 outside 标记。</summary>
    void FixupMarkers()
    {
        if (_markerFixups.Count == 0) return;
        foreach (var e in _markerFixups)
            if (e.Render is { MarkerStale: true } b && e.IsAttached && ReferenceEquals(e.Root, _root)) PlaceOutsideMarker(e, b, scrollOnly: false);
            else if (e.Render is { } stale) stale.MarkerStale = false;
        _markerFixups.Clear();
    }
}
