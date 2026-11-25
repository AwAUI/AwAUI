using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Text;

namespace AwAUI.UI;

// 行内格式化上下文第 3 期（design/27 §3.5、§4 P3）：行内元素上的 opacity / filter / mix-blend-mode / isolation。
// 只在 RenderPipeline.InlineFormattingEnabled 开启时生效（关闭时行内元素是自己的盒，照旧按层叠上下文绘制）。
//
//   - 规范（CSS Color 4 §3.2、Filter Effects 1 §5、Compositing 1 §3.2）：这些属性在非原子行内盒上同样建立层叠上下文，元素的全部片段
//     （背景 / 边框 / 阴影 / outline）、属于它的文字与原子行内后代作为一个整体（图层）合成。
//   - 实现：构建段落时记下每个这样的行内元素在段落中的「组」：文本区间 [Start, End)、装饰表区间、原子行内盒区间与父组（树序，嵌套的组排在
//     父组之后）。绘制时段落先画不属于任何组的部分（行内盒装饰 → 选区 → 文字 → 原子行内盒 → outline），再按树序逐组 PushLayer
//     （不透明度、混合模式、滤镜，滤镜的输入范围是组的内容墨迹），在其中画属于该组的装饰、文字、原子盒与 outline，以及嵌套的子组。
//     文字按组的起止偏移切开（TextLayout.Paint 的断点重载：字形串与装饰线不跨越断点，字形位置与整体绘制完全相同）。
//   - 与规范的出入：组画在段落其余内容（含后面兄弟元素的文字）之后，相当于把它当作 z-index: 0 的层叠项、但只在本段落内提前到其余在流
//     内容之后（规范中它排在整个层叠上下文的在流内容之后，只有与后面的块重叠时才可见差别）；块中行内拆开的元素每段各成一组；
//     定位的或自身是层叠上下文的原子后代仍按所在层叠上下文绘制（不进组）。
//   - transform：非替换的行内盒不是可变换元素（CSS Transforms 1 §1「transformable element」），在行内元素上没有效果；原子行内盒是自己的盒，
//     照常变换。
//   - 损伤与墨迹：组的滤镜外扩计入段落墨迹；组内的原子行内盒按所在各组的滤镜外扩自身墨迹（_inlineFilterAtomics），组变化时这些原子盒
//     随段落一起重绘。命中测试不受影响（组只改变合成方式）。

/// <summary>段落中一个建立图层的行内元素（<see cref="InlineEffects.Groups"/> 的一项）。</summary>
internal readonly struct InlineEffectGroup
{
    public InlineEffectGroup(Element element, int parent, int start, int end, int decoStart, int decoEnd, int atomicStart, int atomicEnd,
        float opacity, BlendMode blend, Filter? filter)
    {
        Element = element;
        Parent = parent;
        Start = start;
        End = end;
        DecoStart = decoStart;
        DecoEnd = decoEnd;
        AtomicStart = atomicStart;
        AtomicEnd = atomicEnd;
        Opacity = opacity;
        Blend = blend;
        Filter = filter;
    }

    /// <summary>行内元素（或行内的 <c>::before / ::after</c>）。</summary>
    public readonly Element Element;

    /// <summary>外层组的下标；不在任何组中时为 -1。</summary>
    public readonly int Parent;

    /// <summary>元素在段落文本中的区间。</summary>
    public readonly int Start, End;

    /// <summary>元素（含后代）在装饰表与原子行内盒表中的区间。</summary>
    public readonly int DecoStart, DecoEnd, AtomicStart, AtomicEnd;

    public readonly float Opacity;
    public readonly BlendMode Blend;
    public readonly Filter? Filter;

    public bool Same(in InlineEffectGroup o) =>
        ReferenceEquals(Element, o.Element) && Parent == o.Parent && Start == o.Start && End == o.End && DecoStart == o.DecoStart && DecoEnd == o.DecoEnd
        && AtomicStart == o.AtomicStart && AtomicEnd == o.AtomicEnd && Opacity.Equals(o.Opacity) && Blend == o.Blend && Equals(Filter, o.Filter);
}

/// <summary>
/// 段落中的图层组（见 RenderPipeline.InlineEffects.cs），挂在 <see cref="TextParagraph.Effects"/> 上；段落中没有这样的行内元素时为 null（零开销）。
/// 标签：每个文字段 / 装饰 / 原子盒所属的最内层组（不在任何组中为 -1）。
/// </summary>
internal sealed class InlineEffects
{
    public InlineEffects(InlineEffectGroup[] groups, int[] breaks, int[] segmentLabels, int[]? decoLabels, int[]? atomicLabels, bool hasFilter)
    {
        Groups = groups;
        Breaks = breaks;
        SegmentLabels = segmentLabels;
        DecoLabels = decoLabels;
        AtomicLabels = atomicLabels;
        HasFilter = hasFilter;
    }

    public readonly InlineEffectGroup[] Groups;

    /// <summary>文字的绘制断点（各组的起止偏移，递增）与各段的标签（<see cref="TextLayout.Paint(DrawingContext, Point, int[], ReadOnlySpan{int}, int, Paint?)"/>）。</summary>
    public readonly int[] Breaks, SegmentLabels;

    public readonly int[]? DecoLabels, AtomicLabels;

    /// <summary>有带滤镜的组（墨迹要外扩）。</summary>
    public readonly bool HasFilter;

    public bool Same(InlineEffects? o)
    {
        if (o is null || o.Groups.Length != Groups.Length) return false;
        for (int i = 0; i < Groups.Length; i++)
            if (!Groups[i].Same(o.Groups[i])) return false;
        return true;
    }
}

public sealed partial class RenderPipeline
{
    /// <summary>构建中的组（与 <see cref="_segDecos"/> 平行的缓冲）：结束前 <c>End</c> 等为 -1。</summary>
    readonly List<InlineEffectGroup> _segGroups = new();

    /// <summary><see cref="UpdateEffects"/> 求文字断点的排序缓冲。</summary>
    readonly List<int> _effectCuts = new();

    /// <summary>当前最内层的未结束组；没有时为 -1。</summary>
    int _segGroup = -1;

    /// <summary>
    /// 在带滤镜的组中的原子行内盒 → 从内到外各组的滤镜：它的墨迹按这些滤镜外扩（<see cref="InflateForInlineGroups"/>）。
    /// 只登记这样的原子盒，段落重建时替换、匿名块丢弃或移出树时释放（上限是这类原子盒的个数）。
    /// </summary>
    readonly Dictionary<RenderBox, Filter[]> _inlineFilterAtomics = new();

    /// <summary>行内元素是否建立图层（opacity &lt; 1、filter、mix-blend-mode 不为 normal、isolation: isolate）。transform 不算（非替换行内盒不可变换）。</summary>
    static bool IsInlineEffect(ComputedStyle cs) =>
        cs.Opacity < 1 || (!cs.Filter.IsNone && !cs.Filter.HasUrl) || cs.MixBlendMode != CssBlendMode.Normal || cs.Isolation == CssIsolation.Isolate;

    /// <summary>开始一个组：<paramref name="deco"/> 是元素自己的装饰下标（组的装饰区间从它开始）。返回组的下标。</summary>
    int BeginInlineGroup(Element element, ComputedStyle cs, int start, int deco)
    {
        var filter = !cs.Filter.IsNone && !cs.Filter.HasUrl ? ToFilter(cs, cs.Filter) : null;
        int index = _segGroups.Count;
        _segGroups.Add(new InlineEffectGroup(element, _segGroup, start, -1, deco >= 0 ? deco : _segDecos.Count, -1, _segAtomics.Count, -1,
            Math.Max(0, Math.Min(1, cs.Opacity)), ToBlendMode(cs.MixBlendMode), filter));
        _segGroup = index;
        return index;
    }

    /// <summary>结束组（元素的区间到 <paramref name="end"/> 为止，块中行内时是段尾）。</summary>
    void EndInlineGroup(int index, int end)
    {
        var g = _segGroups[index];
        _segGroups[index] = new InlineEffectGroup(g.Element, g.Parent, g.Start, end, g.DecoStart, _segDecos.Count, g.AtomicStart, _segAtomics.Count,
            g.Opacity, g.Blend, g.Filter);
        _segGroup = g.Parent;
    }

    /// <summary>
    /// 换上本次记录的组（<see cref="UpdateRanges"/> 调用）：生成文字断点与各项的标签。组变了时组内（新旧）的原子行内盒随段落一起重绘
    /// （它们的像素经过组的图层合成，可能在段落盒之外），带滤镜的组内原子盒重新登记墨迹外扩。
    /// </summary>
    void UpdateEffects(RenderBox b)
    {
        var para = b.Paragraph!;
        var old = para.Effects;
        var groups = _segGroups;
        if (groups.Count == 0)
        {
            _segGroup = -1;
            if (old is null) return;
            para.Effects = null;
            OnEffectsChanged(para, old, null);
            return;
        }
        var array = groups.ToArray();
        groups.Clear();
        _segGroup = -1;
        // 未正常结束的组（不应出现）：到段尾为止
        int length = para.Layout.Text.Length;
        for (int i = 0; i < array.Length; i++)
        {
            ref readonly var g = ref array[i];
            if (g.End < 0)
                array[i] = new InlineEffectGroup(g.Element, g.Parent, g.Start, length, g.DecoStart, _segDecos.Count, g.AtomicStart, _segAtomics.Count, g.Opacity, g.Blend, g.Filter);
        }
        // 断点：各组的起止（去掉 0 与段尾、去重）；排序缓冲复用
        var cuts = _effectCuts;
        cuts.Clear();
        bool hasFilter = false;
        foreach (var g in array)
        {
            if (g.Start > 0 && g.Start < length) cuts.Add(g.Start);
            if (g.End > 0 && g.End < length) cuts.Add(g.End);
            if (g.Filter is not null) hasFilter = true;
        }
        cuts.Sort();
        int n = 0;
        for (int i = 0; i < cuts.Count; i++)
            if (n == 0 || cuts[i] != cuts[n - 1]) cuts[n++] = cuts[i];
        var breaks = new int[n];
        for (int i = 0; i < n; i++) breaks[i] = cuts[i];
        cuts.Clear();
        // 标签：按树序覆盖（嵌套的组排在父组之后，最内层的最后写入）
        var segLabels = new int[n + 1];
        segLabels.AsSpan().Fill(-1);
        var decoCount = para.Decorations?.Length ?? 0;
        int[]? decoLabels = decoCount > 0 ? new int[decoCount] : null;
        decoLabels?.AsSpan().Fill(-1);
        int atomicCount = para.Atomics?.Length ?? 0;
        int[]? atomicLabels = atomicCount > 0 ? new int[atomicCount] : null;
        atomicLabels?.AsSpan().Fill(-1);
        for (int k = 0; k < array.Length; k++)
        {
            ref readonly var g = ref array[k];
            for (int s = 0; s <= n; s++)
            {
                int at = s == 0 ? 0 : breaks[s - 1];
                if (at >= g.Start && at < g.End) segLabels[s] = k;
            }
            if (decoLabels is not null)
                for (int d = Math.Max(0, g.DecoStart); d < Math.Min(decoCount, g.DecoEnd); d++) decoLabels[d] = k;
            if (atomicLabels is not null)
                for (int a = Math.Max(0, g.AtomicStart); a < Math.Min(atomicCount, g.AtomicEnd); a++) atomicLabels[a] = k;
        }
        var fx = new InlineEffects(array, breaks, segLabels, decoLabels, atomicLabels, hasFilter);
        para.Effects = fx;
        if (!fx.Same(old)) OnEffectsChanged(para, old, fx);
    }

    /// <summary>组变了：新旧组内的原子行内盒重绘（经过图层合成的像素变了），带滤镜的组内原子盒重新登记墨迹外扩。</summary>
    void OnEffectsChanged(TextParagraph para, InlineEffects? old, InlineEffects? now)
    {
        var atomics = para.Atomics;
        if (atomics is null) return;
        for (int i = 0; i < atomics.Length; i++)
        {
            var a = atomics[i];
            bool before = _inlineFilterAtomics.Remove(a);
            bool grouped = before || (now?.AtomicLabels is { } nl && i < nl.Length && nl[i] >= 0) || (old?.AtomicLabels is { } ol && i < ol.Length && ol[i] >= 0);
            if (!grouped) continue;
            if (now?.AtomicLabels is { } labels && i < labels.Length && labels[i] >= 0 && now.HasFilter)
            {
                // 从内到外各组的滤镜
                int count = 0;
                for (int g = labels[i]; g >= 0; g = now.Groups[g].Parent)
                    if (now.Groups[g].Filter is not null) count++;
                if (count > 0)
                {
                    var filters = new Filter[count];
                    int k = 0;
                    for (int g = labels[i]; g >= 0; g = now.Groups[g].Parent)
                        if (now.Groups[g].Filter is { } f) filters[k++] = f;
                    _inlineFilterAtomics[a] = filters;
                }
            }
            a.Element.MarkDirtyQuiet(ElementDirtyFlags.Paint);
        }
    }

    /// <summary>匿名段落不再使用（丢弃或移出树）：释放它的原子盒在滤镜外扩表中的登记。</summary>
    void ReleaseInlineEffects(TextParagraph? para)
    {
        if (para?.Effects is not { HasFilter: true } || para.Atomics is not { } atomics || _inlineFilterAtomics.Count == 0) return;
        foreach (var a in atomics) _inlineFilterAtomics.Remove(a);
    }

    /// <summary>原子行内盒的墨迹按它所在各组的滤镜外扩（<see cref="FinishInk"/> 调用；没有登记时不变）。</summary>
    Rect InflateForInlineGroups(RenderBox b, Rect ink)
    {
        if (!_inlineFilterAtomics.TryGetValue(b, out var filters) || (ink.Width <= 0 && ink.Height <= 0)) return ink;
        foreach (var f in filters) ink = InflateForFilter(f, ink);
        return ink;
    }

    // ------------------------------------------------------------ 绘制

    /// <summary>原子行内盒所在的组（-1：不在组中）。<paramref name="cursor"/> 是在段落原子盒表中的查找起点（按序递增，通常一步命中）。</summary>
    static int AtomicLabelOf(TextParagraph para, RenderBox atomic, ref int cursor)
    {
        if (para.Effects?.AtomicLabels is not { } labels || para.Atomics is not { } atomics) return -1;
        int n = atomics.Length;
        for (int k = 0; k < n; k++)
        {
            int i = cursor + k;
            if (i >= n) i -= n;
            if (!ReferenceEquals(atomics[i], atomic)) continue;
            cursor = i + 1;
            return i < labels.Length ? labels[i] : -1;
        }
        return -1;
    }

    /// <summary>
    /// 段落中父组为 <paramref name="parent"/> 的各组（树序），见 <see cref="PaintInlineGroup"/>。只遍历（<see cref="_dc"/> 为 null，重建命中表）
    /// 或在 opacity: 0 之内时也要调用：组内的原子行内盒要登记命中表项。
    /// </summary>
    void PaintInlineGroups(RenderBox b, TextParagraph para, InlineEffects fx, int parent)
    {
        var groups = fx.Groups;
        for (int g = parent + 1; g < groups.Length; g++)
            if (groups[g].Parent == parent) PaintInlineGroup(b, para, fx, g);
    }

    /// <summary>一个组：图层（不透明度、混合模式、滤镜）中依次画属于它的装饰、文字、原子行内盒、outline，再画嵌套的组。</summary>
    void PaintInlineGroup(RenderBox b, TextParagraph para, InlineEffects fx, int index)
    {
        if (!StackGuard.HasSufficientStack()) return;
        ref readonly var g = ref fx.Groups[index];
        var style = b.Kind == BoxKind.AnonymousText ? b.Element.Parent?.Render?.Style : b.Style;
        bool visible = style is { Visibility: CssVisibility.Visible } && !para.IsEmpty;
        if (g.Opacity <= 0) _suppress++;
        bool layer = false;
        try
        {
            if (_suppress == 0 && _dc is { } dc && visible)
            {
                Rect? bounds = g.Filter is not null ? InlineGroupInk(b, para, fx, index) : null;
                dc.PushLayer(new LayerOptions(g.Opacity, g.Blend, bounds, g.Filter));
                // 滤镜图层的输入范围按绝对坐标（见 RenderBox.CacheAbsoluteContent）
                if (bounds is not null) _absoluteContentSerial++;
                layer = true;
                var origin = ContentOrigin(b);
                var tl = para.Layout;
                tl.Layout(b.ContentWidth + TextParagraph.WidthSlack);
                if (para.Decorations is not null) PaintInlineBoxes(b, para, origin, fx.DecoLabels, index);
                tl.Paint(dc, origin, fx.Breaks, fx.SegmentLabels, index);
            }
            if (para.Atomics is { } atomics && fx.AtomicLabels is { } labels)
            {
                for (int i = g.AtomicStart; i < Math.Min(g.AtomicEnd, atomics.Length); i++)
                {
                    if (labels[i] != index) continue;
                    var cb = atomics[i];
                    if (!cb.HasBox || cb.Style is null || IsLayered(cb) || !cb.Element.IsAttached) continue;
                    PaintElement(cb);
                }
            }
            if (visible) PaintInlineOutlines(b, fx.DecoLabels, index);
            PaintInlineGroups(b, para, fx, index);
        }
        finally
        {
            if (layer) _dc?.PopLayer();
            if (g.Opacity <= 0) _suppress--;
        }
    }

    /// <summary>
    /// 组的内容墨迹（绝对坐标）：文字区间的选区矩形外扩字形的悬垂、组内行内盒装饰的墨迹（阴影、outline）与组内原子行内盒的墨迹。
    /// 滤镜的输入范围与段落墨迹的外扩用它。
    /// </summary>
    Rect InlineGroupInk(RenderBox b, TextParagraph para, InlineEffects fx, int index)
    {
        ref readonly var g = ref fx.Groups[index];
        var tl = para.Layout;
        tl.Layout(b.ContentWidth + TextParagraph.WidthSlack);
        var origin = ContentOrigin(b);
        Rect ink = default;
        if (g.End > g.Start)
        {
            var text = RangeBounds(tl, g.Start, g.End, origin.X, origin.Y);
            float em = para.MaxFontSize;
            ink = text.Inflate(GlyphOverhangEm * em + 1, Math.Max(0, (GlyphExtentEm * em - text.Height) / 2) + 1);
        }
        if (para.Decorations is { Length: > 0 } decos)
        {
            InlineDecorationGeometry? geometry = null;
            for (int i = Math.Max(0, g.DecoStart); i < Math.Min(decos.Length, g.DecoEnd); i++)
            {
                if (decos[i].Element.Render?.Style is not { } s) continue;
                bool box = PaintsInlineBox(s), outline = PaintsInlineOutline(s);
                if (!box && !outline) continue;
                float grow = Math.Max(box ? ShadowReach(s) : 0, OutlineReach(s)) + 1;
                geometry ??= DecorationGeometry(para, b.ContentWidth);
                for (int k = geometry.Starts[i]; k < geometry.Starts[i + 1]; k++)
                    ink = Union(ink, SnapRect(geometry.Fragments[k].Border).Offset(origin.X, origin.Y).Inflate(grow));
            }
        }
        if (para.Atomics is { } atomics)
            for (int i = Math.Max(0, g.AtomicStart); i < Math.Min(atomics.Length, g.AtomicEnd); i++)
                if (atomics[i].HasBox) ink = Union(ink, atomics[i].Ink);
        return ink;
    }

    /// <summary>段落中带滤镜的组外扩后的墨迹之并（绝对坐标；段落墨迹的一部分）。</summary>
    Rect InlineEffectsInk(RenderBox b, TextParagraph para)
    {
        if (para.Effects is not { HasFilter: true } fx) return default;
        Rect ink = default;
        for (int i = 0; i < fx.Groups.Length; i++)
        {
            if (fx.Groups[i].Filter is not { } f) continue;
            var r = InlineGroupInk(b, para, fx, i);
            // 外层组的滤镜作用在内层组滤镜之后的结果上
            for (int p = i; p >= 0; p = fx.Groups[p].Parent)
                if (fx.Groups[p].Filter is { } pf) r = InflateForFilter(pf, r);
            ink = Union(ink, r);
        }
        return ink;
    }
}
