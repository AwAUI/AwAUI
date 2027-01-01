using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics.Text;
using AwAUI.Layout;
using AwAUI.Text;
using TextLineHeight = AwAUI.Text.LineHeight;
using TextDecorationStyle = AwAUI.Text.TextDecorationStyle;
using TextWrapStyle = AwAUI.Text.TextWrapStyle;

namespace AwAUI.UI;

/// <summary>
/// 段落叶子的测量（design/07「文本测量」）：内容盒约束 → <see cref="TextLayout.Layout"/>；min-content / max-content 用
/// <see cref="TextLayout.MinIntrinsicWidth"/> / <see cref="TextLayout.MaxIntrinsicWidth"/>（不触发断行）；基线用
/// <see cref="TextLayout.FirstBaseline"/>。同一个 <see cref="TextLayout"/> 在内容与样式不变时跨帧复用，绘制直接使用它。
/// <para>
/// 含原子行内盒的匿名段落（design/27 P1，布局节点为 <see cref="Display.InlineContent"/>）：原子盒在段落中是占位（序号与布局子节点一一对应；段落开头的 inside 列表标记图像是前导占位，原子盒的序号排在它之后），
/// 占位尺寸来自引擎对子节点的测量（外边距盒与基线），按可用宽度经 <see cref="TextLayout.WithPlaceholderSizes"/> 得到共享整形结果的布局
/// （不重新整形）；完整布局时子节点的位置取 <see cref="TextLayout.GetPlaceholderRect"/>，最终宽度下的布局成为 <see cref="Layout"/>（绘制、命中、几何用它）。
/// </para>
/// </summary>
internal sealed class TextParagraph : InlineContentMeasure
{
    /// <summary>
    /// 断行宽度的余量：测量得到的 max-content 宽度回传为盒宽后再按该宽度断行时，浮点累加误差可能让最后一个词换到下一行。
    /// </summary>
    internal const float WidthSlack = 0.01f;

    public TextParagraph(TextLayout layout, bool isEmpty)
    {
        _layout = _plain = layout;
        IsEmpty = isEmpty;
    }

    TextLayout _layout, _plain;
    TextParagraphRare? _rare;
    TextParagraphRare Rare => _rare ??= new TextParagraphRare();
    internal bool HasRareState => _rare is not null;

    /// <summary>上次完整构建段落时的计算样式（用于纯文本内容更新直通快路径；祖先装饰变化时清空）。</summary>
    internal ComputedStyle? LastBuiltStyle;

    // 间接动态文本字形槽（用于高频 BindFormatted / BindContent 文本零重录快路径）
    internal uint LiveTextSlotId;
    internal uint LiveTextSlotGeneration;
    internal Point LiveTextOrigin;

    sealed class TextParagraphRare
    {
        public FirstLineStyler? FirstLine;
        public float PercentBasis = float.NaN;
        public TextLayout? EdgeBase;
        public InlineDecoration[]? EdgeDecos;
        public List<(float Basis, TextLayout Layout, InlineDecoration[] Decorations)>? EdgeVariants;
        public RenderBox[]? Atomics;
        public TextLayout? Base;
        public PlaceholderSize[] BaseSizes = Array.Empty<PlaceholderSize>();
        public List<(PlaceholderSize[] Sizes, float Basis, TextLayout Layout)>? Variants;
        public List<RenderBox>? ReflowSink;
        public RenderBox? Box;
        public int Leading;
        public PlaceholderSize[]? SizesScratch;
        public InlineRange[]? Ranges;
        public InlineDecoration[]? Decorations;
        public InlineDecorationGeometry? DecorationGeometry;
        public InlineEffects? Effects;
    }

    /// <summary>
    /// 当前段落。只有绘制属性（颜色）变化时宿主原地换成新段落而不标脏布局节点：新旧段落的度量相同，引擎缓存的测量结果仍然有效。
    /// 有首行样式（<see cref="FirstLine"/>）时是按最终宽度换上首行样式的布局；赋值时同时作为不含首行样式的布局。
    /// </summary>
    public TextLayout Layout
    {
        get => _layout;
        set => _layout = _plain = value;
    }

    /// <summary>不含首行样式的布局（没有首行样式时就是 <see cref="Layout"/>）：重建段落时作为复用整形结果的上一次布局。</summary>
    public TextLayout PlainLayout => _plain;

    // ------------------------------------------------------------ 首行样式（design/27 P3）

    /// <summary>
    /// 段落是容器的首行段落且有 <c>::first-line</c> 时的首行样式（RenderPipeline.FirstLine.cs）：各个宽度下的布局在不含首行样式的布局上
    /// 换上首行样式（第一行的断点按首行样式求出）。没有时为 null。
    /// </summary>
    public FirstLineStyler? FirstLine
    {
        get => _rare?.FirstLine;
        set { if (_rare is not null || value is not null) Rare.FirstLine = value; }
    }

    /// <summary>不含首行样式的布局 <paramref name="plain"/> 在内容宽度 <paramref name="width"/> 下实际使用的布局。</summary>
    TextLayout Styled(TextLayout plain, float width) => _rare?.FirstLine is { } fl ? fl.Apply(plain, width) : plain;

    /// <summary>几何遍历与段落重建：按内容宽度换上首行布局。返回 <see cref="Layout"/> 是否变了（段落要重绘）。</summary>
    public bool ApplyFirstLine(float width)
    {
        var tl = Styled(_plain, width);
        if (ReferenceEquals(tl, _layout)) return false;
        _layout = tl;
        return true;
    }

    /// <summary>没有任何文本（空的 <c>text</c> 元素）：与浏览器一样不产生行盒，尺寸为 0。</summary>
    public bool IsEmpty { get; set; }

    /// <summary>
    /// 段落中最大的字号（段落自身与行内后代）。字形可能伸出行盒（<c>line-height</c> 小于字体的内容区、斜体悬垂），
    /// 墨迹范围（损伤区域与剔除）按它外扩。
    /// </summary>
    public float MaxFontSize { get; set; }

    /// <summary>
    /// 内容不决定行内尺寸（输入框的 <c>field-sizing: fixed</c>，CSS 的默认值）：测量宽度为 0，盒宽只由 <c>width</c> / <c>min-width</c>
    /// 等决定，较长的文字在框内水平滚动。为 false 时（<c>field-sizing: content</c>）宽度随文字（或占位文字）增长。
    /// </summary>
    public bool FixedInlineSize { get; set; }

    public override bool SupportsFastWidthMeasure => true;

    public override float MeasureWidth(LayoutNode node, AvailableSpace width)
    {
        if (IsEmpty || FixedInlineSize) return 0;
        switch (width.Kind)
        {
            case AvailableSpaceKind.Definite:
            {
                var tl = Styled(At(width.Value), width.Value);
                tl.Layout(width.Value + WidthSlack);
                return Math.Min(tl.Width, width.Value);
            }
            case AvailableSpaceKind.MinContent:
                return Styled(At(0), 0).MinIntrinsicWidth;
            default:
                return Styled(At(0), float.PositiveInfinity).MaxIntrinsicWidth;
        }
    }

    public override Size Measure(LayoutNode node, in MeasureConstraints constraints)
    {
        if (IsEmpty) return default;
        var tl = Layout;
        if (FixedInlineSize)
        {
            tl.Layout(float.PositiveInfinity);
            return new Size(0, tl.Height);
        }
        switch (constraints.Width.Kind)
        {
            case AvailableSpaceKind.Definite:
                // 百分比间距相对包含块宽度（行内格式化上下文根的内容宽度，即这里的可用宽度）
                tl = Styled(At(constraints.Width.Value), constraints.Width.Value);
                tl.Layout(constraints.Width.Value + WidthSlack);
                return new Size(Math.Min(tl.Width, constraints.Width.Value), tl.Height);
            case AvailableSpaceKind.MinContent:
            {
                // 固有尺寸：百分比间距按 0 解析（循环依赖的百分比，CSS Sizing 3 §5.2.1）；首行按宽度 0 时的第一行（第一个不可断的片段）
                var plain = At(0);
                tl = Styled(plain, 0);
                float w = tl.MinIntrinsicWidth;
                tl = Styled(plain, w);
                tl.Layout(w + WidthSlack);
                return new Size(w, tl.Height);
            }
            default:
            {
                tl = Styled(At(0), float.PositiveInfinity);
                tl.Layout(float.PositiveInfinity);
                return new Size(tl.MaxIntrinsicWidth, tl.Height);
            }
        }
    }

    public override float GetBaseline(LayoutNode node, Size contentSize)
    {
        if (IsEmpty) return float.NaN;
        var tl = Styled(At(contentSize.Width), contentSize.Width);
        tl.Layout(contentSize.Width + WidthSlack);
        return tl.FirstBaseline;
    }

    public override float GetLastBaseline(LayoutNode node, Size contentSize)
    {
        if (IsEmpty) return float.NaN;
        var tl = Styled(At(contentSize.Width), contentSize.Width);
        tl.Layout(contentSize.Width + WidthSlack);
        return tl.LastBaseline;
    }

    // ------------------------------------------------------------ 百分比间距（design/27 P2）

    /// <summary>
    /// 段落构建时解析行内盒百分比间距所用的包含块宽度；没有百分比间距时为 NaN。各个宽度下的布局由构建时的布局经
    /// <see cref="TextLayout.WithInlineBoxEdges"/> 得到（共享整形结果），装饰表随之重新解析。
    /// </summary>
    public float PercentBasis
    {
        get => _rare is { } r ? r.PercentBasis : float.NaN;
        private set { if (_rare is not null || !float.IsNaN(value)) Rare.PercentBasis = value; }
    }

    public bool HasPercentEdges => _rare is { } r && !float.IsNaN(r.PercentBasis);

    /// <summary>
    /// 段落（与 <see cref="Decorations"/>）重建之后：记下百分比间距的解析宽度（没有时传 NaN）。须在换上新的布局之后调用。
    /// </summary>
    public void SetPercentEdges(float basis)
    {
        if (_rare is null && float.IsNaN(basis)) return;
        var r = Rare;
        r.EdgeVariants?.Clear();
        r.PercentBasis = r.Decorations is null ? float.NaN : basis;
        bool has = !float.IsNaN(r.PercentBasis);
        r.EdgeBase = has ? (r.Atomics is not null ? r.Base : _plain) : null;
        r.EdgeDecos = has ? r.Decorations : null;
    }

    /// <summary>包含块宽度为 <paramref name="basis"/> 时的构建布局（尚未换占位尺寸）与装饰表。</summary>
    (TextLayout Layout, InlineDecoration[] Decorations) EdgesAt(float basis)
    {
        var r = _rare!;
        if (basis.Equals(r.PercentBasis)) return (r.EdgeBase!, r.EdgeDecos!);
        var variants = r.EdgeVariants ??= new();
        for (int i = 0; i < variants.Count; i++)
        {
            var v = variants[i];
            if (!v.Basis.Equals(basis)) continue;
            if (i > 0)
            {
                variants.RemoveAt(i);
                variants.Insert(0, v);
            }
            return (v.Layout, v.Decorations);
        }
        var src = r.EdgeDecos!;
        var decos = new InlineDecoration[src.Length];
        var edges = new InlineBoxEdges[r.EdgeBase!.InlineBoxCount];
        for (int i = 0; i < src.Length; i++)
        {
            decos[i] = src[i].WithBasis(basis);
            if ((uint)decos[i].Box < (uint)edges.Length) edges[decos[i].Box] = decos[i].Edges;
        }
        var tl = r.EdgeBase.WithInlineBoxEdges(edges);
        if (variants.Count >= MaxVariants) variants.RemoveAt(variants.Count - 1);
        variants.Insert(0, (basis, tl, decos));
        return (tl, decos);
    }

    /// <summary>没有原子行内盒的段落在包含块宽度 <paramref name="basis"/> 下的布局（没有百分比间距时就是 <see cref="Layout"/>）。</summary>
    TextLayout At(float basis) => HasPercentEdges && Atomics is null ? EdgesAt(basis).Layout : _plain;

    /// <summary>
    /// 几何遍历：按段落盒最终的内容宽度换上对应的布局（没有原子行内盒时；有时已在 <see cref="ArrangeInline"/> 中换上）与装饰表。
    /// 返回是否有变化（段落要重绘）。
    /// </summary>
    public bool ApplyPercentBasis(float width)
    {
        if (!HasPercentEdges) return false;
        var (tl, decos) = EdgesAt(width);
        bool changed = !ReferenceEquals(Decorations, decos);
        Decorations = decos;
        if (Atomics is null && !ReferenceEquals(_plain, tl))
        {
            Layout = tl;
            ApplyFirstLine(width);
            changed = true;
        }
        return changed;
    }

    // ------------------------------------------------------------ 原子行内盒（design/27 P1）

    /// <summary>段落中的原子行内盒，按占位序号（与布局子节点一一对应）；没有时为 null（按普通段落叶子测量）。</summary>
    public RenderBox[]? Atomics => _rare?.Atomics;

    const int MaxVariants = 4;

    /// <summary>完整布局后 <see cref="Layout"/> 换成了别的布局（原子盒尺寸变了而重新断行）：登记到这里，帧管线随后重绘段落、重算行内元素的边界。</summary>
    public List<RenderBox>? ReflowSink
    {
        get => _rare?.ReflowSink;
        set { if (_rare is not null || value is not null) Rare.ReflowSink = value; }
    }

    /// <summary>段落所属的盒（<see cref="ReflowSink"/> 登记的对象）。</summary>
    public RenderBox? Box
    {
        get => _rare?.Box;
        set { if (_rare is not null || value is not null) Rare.Box = value; }
    }

    /// <summary>
    /// 换上重建的段落：<paramref name="atomics"/> 为空时是普通段落；否则 <paramref name="layout"/> 的占位按 <paramref name="sizes"/>
    /// （各原子盒上次排版的尺寸）构建，内容不变时它就是上次完整布局的结果，不需要再排一次。<paramref name="sizes"/> 比原子盒多出的
    /// 前几项是段落开头不属于原子盒的占位（列表标记图像）的固定尺寸。
    /// </summary>
    public void SetLayout(TextLayout layout, RenderBox[]? atomics, PlaceholderSize[]? sizes)
    {
        Layout = layout;
        if (atomics is null || atomics.Length == 0)
        {
            if (_rare is { } r)
            {
                r.Variants?.Clear();
                r.Atomics = null;
                r.Base = null;
                r.BaseSizes = Array.Empty<PlaceholderSize>();
                r.Leading = 0;
            }
            return;
        }
        var rare = Rare;
        rare.Variants?.Clear();
        rare.Atomics = atomics;
        rare.Base = layout;
        rare.BaseSizes = sizes ?? new PlaceholderSize[atomics.Length];
        rare.Leading = rare.BaseSizes.Length - atomics.Length;
        if (rare.SizesScratch is not null && rare.SizesScratch.Length != rare.Leading + atomics.Length) rare.SizesScratch = null;
    }

    bool HasAtomics => _rare is { Atomics: not null, Base: not null } && !IsEmpty;

    /// <summary>
    /// 原子盒的基线：替换元素与 overflow 不为 visible 的行内块取下外边距沿（CSS 2.1 §10.8.1）；inline-flex / inline-grid / inline-table 与输入框
    /// 取第一条基线（Flexbox / Grid / Tables）；其余（行内块、text）取最后一个行盒的基线，没有行盒时也是下外边距沿。
    /// </summary>
    enum BaselineSource : byte { MarginBottom, First, Last }

    static BaselineSource SourceOf(RenderBox b)
    {
        if (b.Kind == BoxKind.Replaced || b.Style is not { } s) return BaselineSource.MarginBottom;
        if (s.Display is CssDisplay.InlineFlex or CssDisplay.InlineGrid or CssDisplay.InlineTable || b.Element is InputElement) return BaselineSource.First;
        if (s.OverflowX != CssOverflow.Visible || s.OverflowY != CssOverflow.Visible) return BaselineSource.MarginBottom;
        return BaselineSource.Last;
    }

    PlaceholderSize[] SizesAt(InlineLayoutContext ctx, AvailableSpace width, bool widthOnly)
    {
        var r = _rare!;
        var atomics = r.Atomics!;
        // 前导占位（列表标记图像）的尺寸固定，原子盒的尺寸接在后面；结果写进复用的缓冲
        int lead = r.Leading;
        int count = lead + atomics.Length;
        var sizes = r.SizesScratch is { } scratch && scratch.Length == count ? scratch : r.SizesScratch = new PlaceholderSize[count];
        for (int i = 0; i < lead; i++) sizes[i] = r.BaseSizes[i];
        int n = Math.Min(atomics.Length, ctx.ChildCount);
        for (int i = 0; i < n; i++)
        {
            var source = SourceOf(atomics[i]);
            var m = ctx.MeasureChild(i, width, widthOnly, lastBaseline: source == BaselineSource.Last);
            float w = Math.Max(0, m.OuterWidth);
            if (widthOnly)
            {
                sizes[lead + i] = new PlaceholderSize(w, 0);
                continue;
            }
            float b = source switch
            {
                BaselineSource.First => m.Baseline,
                BaselineSource.Last => m.LastBaseline,
                _ => float.NaN,
            };
            sizes[lead + i] = new PlaceholderSize(w, Math.Max(0, m.OuterHeight), float.IsNaN(b) ? float.NaN : b + m.Margin.Top);
        }
        return sizes;
    }

    static bool Same(PlaceholderSize[] a, PlaceholderSize[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (!a[i].Width.Equals(b[i].Width) || !a[i].Height.Equals(b[i].Height) || !a[i].Baseline.Equals(b[i].Baseline)) return false;
        return true;
    }

    /// <summary>占位尺寸为 <paramref name="sizes"/>、百分比间距按包含块宽度 <paramref name="basis"/> 解析的布局（共享整形结果）。</summary>
    TextLayout Variant(PlaceholderSize[] sizes, float basis)
    {
        var r = _rare!;
        if (!HasPercentEdges || basis.Equals(r.PercentBasis)) basis = float.NaN;
        if (float.IsNaN(basis) && Same(sizes, r.BaseSizes)) return r.Base!;
        var variants = r.Variants ??= new();
        for (int i = 0; i < variants.Count; i++)
        {
            if (!variants[i].Basis.Equals(basis) || !Same(sizes, variants[i].Sizes)) continue;
            var hit = variants[i];
            if (i > 0)
            {
                variants.RemoveAt(i);
                variants.Insert(0, hit);
            }
            return hit.Layout;
        }
        var source = float.IsNaN(basis) ? r.Base! : EdgesAt(basis).Layout;
        var tl = Same(sizes, r.BaseSizes) ? source : source.WithPlaceholderSizes(sizes);
        if (variants.Count >= MaxVariants) variants.RemoveAt(variants.Count - 1);
        // sizes 是 SizesAt 的复用缓冲：登记的变体保存一份副本
        variants.Insert(0, ((PlaceholderSize[])sizes.Clone(), basis, tl));
        return tl;
    }

    /// <summary>内容盒宽度为 <paramref name="width"/> 时的布局（原子盒按该可用宽度收缩适应），已按该宽度断行。</summary>
    TextLayout LayoutAt(InlineLayoutContext ctx, float width)
    {
        var tl = Styled(Variant(SizesAt(ctx, AvailableSpace.Definite(width), widthOnly: false), width), width);
        tl.Layout(width + WidthSlack);
        return tl;
    }

    public override Size MeasureInline(LayoutNode node, in MeasureConstraints constraints, InlineLayoutContext context)
    {
        if (!HasAtomics) return Measure(node, constraints);
        var width = constraints.Width;
        if (width.IsDefinite)
        {
            var tl = LayoutAt(context, width.Value);
            return new Size(Math.Min(tl.Width, width.Value), tl.Height);
        }
        // 固有宽度：原子盒取对应的固有宽度贡献（design/27 §3.4）；高度按该宽度实际排版（与随后按这个宽度的完整布局一致）
        var intrinsic = Variant(SizesAt(context, width, widthOnly: true), 0);
        float w = width.Kind == AvailableSpaceKind.MinContent ? Styled(intrinsic, 0).MinIntrinsicWidth : Styled(intrinsic, float.PositiveInfinity).MaxIntrinsicWidth;
        if (context.WidthOnly) return new Size(w, 0);
        return new Size(w, LayoutAt(context, w).Height);
    }

    public override float GetInlineBaseline(LayoutNode node, Size contentSize, InlineLayoutContext context, bool last)
    {
        if (!HasAtomics) return last ? GetLastBaseline(node, contentSize) : GetBaseline(node, contentSize);
        var tl = LayoutAt(context, contentSize.Width);
        return last ? tl.LastBaseline : tl.FirstBaseline;
    }

    public override void ArrangeInline(LayoutNode node, Size contentSize, InlineLayoutContext context)
    {
        if (!HasAtomics) return;
        var r = _rare!;
        var sizes = SizesAt(context, AvailableSpace.Definite(contentSize.Width), widthOnly: false);
        var plain = Variant(sizes, contentSize.Width);
        var tl = Styled(plain, contentSize.Width);
        tl.Layout(contentSize.Width + WidthSlack);
        var atomics = r.Atomics!;
        int lead = r.Leading;
        int n = Math.Min(Math.Min(atomics.Length, context.ChildCount), tl.PlaceholderCount - lead);
        for (int i = 0; i < n; i++)
        {
            var size = sizes[lead + i];
            atomics[i].AtomicSize = size;
            var rect = tl.GetPlaceholderRect(lead + i);
            // 被行数截断或省略号截掉的占位：原子盒整体隐藏（引擎清零未放置的子节点）
            if (rect == default && (size.Width > 0 || size.Height > 0)) continue;
            context.PlaceChild(i, rect.X, rect.Y);
        }
        _plain = plain;
        if (!ReferenceEquals(_layout, tl))
        {
            _layout = tl;
            if (r.Box is { } b) r.ReflowSink?.Add(b);
        }
    }

    /// <summary>
    /// 元素区间表（开启行内格式化时记录，design/27 §3.2）：段落中每个行内元素与文本节点在段落文本中的 <c>[Start, End)</c>，
    /// 按开始位置（树序）排列；含 <c>::before / ::after</c> 的文字（计入原始元素）。供命中测试、几何查询使用。没有记录时为 null。
    /// </summary>
    public InlineRange[]? Ranges
    {
        get => _rare?.Ranges;
        set { if (_rare is not null || value is not null) Rare.Ranges = value; }
    }

    /// <summary>
    /// 行内盒装饰表（design/27 P2，开启行内格式化时记录）：段落中每个行内元素（与行内的 <c>::before / ::after</c>）的行内盒序号与已解析的
    /// 外边距 / 边框 / 内边距，按树序排列；绘制背景、边框、阴影与轮廓，计算几何与命中测试用它。没有行内盒时为 null。
    /// </summary>
    public InlineDecoration[]? Decorations
    {
        get => _rare?.Decorations;
        set { if (_rare is not null || value is not null) Rare.Decorations = value; }
    }

    /// <summary>行内盒片段几何的缓存（按布局对象、断行宽度与装饰表，见 RenderPipeline.InlineDecorations.cs）。</summary>
    internal InlineDecorationGeometry? DecorationGeometry
    {
        get => _rare?.DecorationGeometry;
        set { if (_rare is not null || value is not null) Rare.DecorationGeometry = value; }
    }

    /// <summary>
    /// 图层组（design/27 P3，开启行内格式化时记录）：段落中带 opacity / filter / mix-blend-mode 的行内元素与它们的内容（文字区间、装饰、
    /// 原子行内盒），绘制时各自成组（RenderPipeline.InlineEffects.cs）。没有这样的元素时为 null。
    /// </summary>
    public InlineEffects? Effects
    {
        get => _rare?.Effects;
        set { if (_rare is not null || value is not null) Rare.Effects = value; }
    }
}

/// <summary>元素区间表的一项（见 <see cref="TextParagraph.Ranges"/>）。</summary>
internal readonly struct InlineRange
{
    public InlineRange(Element element, int start, int end, int depth, bool split, int deco = -1)
    {
        Element = element;
        Start = start;
        End = end;
        Depth = depth;
        Split = split;
        Deco = deco;
    }

    /// <summary>同一项，结束位置与拆分标记换成新的值。</summary>
    public InlineRange WithEnd(int end, bool split) => new(Element, Start, end, Depth, split, Deco);

    public readonly Element Element;
    public readonly int Start, End;

    /// <summary>相对段落根的嵌套深度（直接子节点为 1）：命中测试取包含命中字符的最深一项。</summary>
    public readonly int Depth;

    /// <summary>行内元素被块级后代拆开（块中行内，CSS 2.1 §9.2.1.1），在同一容器的其他匿名段落中还有续段。</summary>
    public readonly bool Split;

    /// <summary>元素的行内盒在 <see cref="TextParagraph.Decorations"/> 中的下标；文本节点与没有样式的元素为 -1。</summary>
    public readonly int Deco;
}

/// <summary>
/// 文本装饰（<c>text-decoration-*</c>）的使用值：装饰不继承，但传播到装饰盒内常规流后代的文字（CSS Text Decoration 3 §2），
/// 所以段落的文字样式由「自身的装饰 ∪ 祖先传播来的装饰」决定。颜色在装饰盒上解析（<c>currentColor</c> 取装饰盒的颜色）。
/// </summary>
internal readonly struct DecorationInfo : IEquatable<DecorationInfo>
{
    public DecorationInfo(TextDecorationLine lines, TextDecorationStyle style, Color color, float thickness)
    {
        Lines = lines;
        Style = style;
        Color = color;
        Thickness = thickness;
    }

    public TextDecorationLine Lines { get; }
    public TextDecorationStyle Style { get; }
    public Color Color { get; }

    /// <summary>粗细（px）；NaN 表示 auto / from-font（取字体度量）。</summary>
    public float Thickness { get; }

    public bool IsNone => Lines == TextDecorationLine.None;

    /// <summary>元素自身的装饰。</summary>
    public static DecorationInfo Of(ComputedStyle s)
    {
        var css = s.TextDecorationLine;
        var lines = TextDecorationLine.None;
        if ((css & CssTextDecorationLine.Underline) != 0) lines |= TextDecorationLine.Underline;
        if ((css & CssTextDecorationLine.Overline) != 0) lines |= TextDecorationLine.Overline;
        if ((css & CssTextDecorationLine.LineThrough) != 0) lines |= TextDecorationLine.LineThrough;
        if (lines == TextDecorationLine.None) return default;
        var style = s.TextDecorationStyle switch
        {
            CssTextDecorationStyle.Double => TextDecorationStyle.Double,
            CssTextDecorationStyle.Dotted => TextDecorationStyle.Dotted,
            CssTextDecorationStyle.Dashed => TextDecorationStyle.Dashed,
            CssTextDecorationStyle.Wavy => TextDecorationStyle.Wavy,
            _ => TextDecorationStyle.Solid,
        };
        var t = s.TextDecorationThickness;
        // 百分比相对 1em
        float thickness = t.Kind == CssDecorationThicknessKind.Length ? Math.Max(0, t.Length.Resolve(s.FontSize)) : float.NaN;
        return new DecorationInfo(lines, style, s.ResolveColor(s.TextDecorationColor), thickness);
    }

    /// <summary>内层（更近的装饰盒）与外层合并：线条取并集，样式、颜色与粗细取内层（内层没有装饰时取外层）。</summary>
    public static DecorationInfo Combine(in DecorationInfo inner, in DecorationInfo outer)
    {
        if (outer.IsNone) return inner;
        if (inner.IsNone) return outer;
        return new DecorationInfo(inner.Lines | outer.Lines, inner.Style, inner.Color, inner.Thickness);
    }

    /// <summary>
    /// 从 <paramref name="start"/>（其样式是段落的基础样式）的父元素起向上收集传播来的装饰。脱离常规流的元素与原子行内盒
    /// （inline-block / inline-flex / inline-grid）不接收外层的装饰；最多向上 256 层。
    /// </summary>
    public static DecorationInfo Propagated(Element? start)
    {
        var result = default(DecorationInfo);
        var c = start;
        for (int depth = 0; c is not null && depth < 256; depth++)
        {
            var cs = c.Render?.Style;
            if (cs is null || cs.Position is CssPosition.Absolute or CssPosition.Fixed
                || cs.Display is CssDisplay.InlineBlock or CssDisplay.InlineFlex or CssDisplay.InlineGrid or CssDisplay.InlineTable)
                break;
            var a = c.Parent;
            if (a?.Render?.Style is not { } ast) break;
            var own = Of(ast);
            if (!own.IsNone) result = Combine(result, own);
            c = a;
        }
        return result;
    }

    public bool Equals(DecorationInfo o) => Lines == o.Lines && (Lines == TextDecorationLine.None
        || (Style == o.Style && Color.Equals(o.Color) && Thickness.Equals(o.Thickness)));
    public override bool Equals(object? obj) => obj is DecorationInfo d && Equals(d);
    public override int GetHashCode() => Lines == TextDecorationLine.None ? 0 : HashCodeCompat.Combine((int)Lines, (int)Style, Color.GetHashCode(), Thickness.GetHashCode());
}

/// <summary>计算样式 → 文本栈样式（<see cref="TextStyle"/> / <see cref="ParagraphStyle"/>）。</summary>
internal sealed class TextStyleMapper
{
    // 按（字体分组, 文本分组, 装饰, 基线偏移, 语言）双代缓存：同一组合的 TextStyle 复用同一实例，ParagraphBuilder 可以合并相邻片段
    Dictionary<(FontStyleGroup, TextStyleGroup, DecorationInfo, float, string?), TextStyle> _cache = new();
    Dictionary<(FontStyleGroup, TextStyleGroup, DecorationInfo, float, string?), TextStyle> _cachePrev = new();
    const int MaxCacheEntries = 512;
    const int CacheGenCapacity = MaxCacheEntries / 2;

    /// <summary>
    /// 当前线程/进程的语言环境（BCP 47）：解析 <c>locl</c> 特性、汉字变体与字体回退（design/19「字体回退」）。
    /// 与 Avalonia 相同，内建控件没有独立的 <c>Language</c> 属性，默认取 <see cref="CultureInfo.CurrentUICulture"/>；
    /// 动态读取以便应用启动后设置或切换 UI 语言时生效。
    /// </summary>
    static string? CurrentLocale => CultureInfo.CurrentUICulture.Name is { Length: > 0 } name ? name : null;

    /// <summary>每个样式最多映射的 OpenType 特性数（font-feature-settings 与 font-variant-* 合计）。</summary>
    const int MaxFeatures = 64;

    /// <param name="inherited">祖先传播来的文本装饰（与自身的合并，见 <see cref="DecorationInfo.Propagated"/>）。</param>
    /// <param name="baselineShift">行内元素的 <c>vertical-align</c> 换算出的基线偏移（px，向上为正，见 <see cref="BaselineShiftOf"/>）。</param>
    public TextStyle Get(ComputedStyle s, float alphaFactor = 1f, DecorationInfo inherited = default, float baselineShift = 0)
    {
        var locale = CurrentLocale;
        if (alphaFactor != 1f || s.IsAnimatedSample)
            return Create(s, alphaFactor, DecorationInfo.Combine(DecorationInfo.Of(s), inherited), baselineShift, locale);
        // 前置的按引用共享表：样式相同的元素共享计算样式实例，同一（计算样式, 传播来的装饰, 基线偏移, 语言环境）直接得到同一个文本样式，
        // 不必再取装饰、按分组内容求哈希查主表（列表的每行文字原来都要走一遍）。两路组相联，按最近使用排序
        int set = 2 * (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s) & (TextStyleSets - 1));
        var front = _textStyleFront;
        ref var first = ref front[set];
        if (ReferenceEquals(first.Source, s) && first.Inherited.Equals(inherited) && first.Shift.Equals(baselineShift)
            && string.Equals(first.Style!.Locale, locale, StringComparison.Ordinal)) return first.Style!;
        ref var second = ref front[set + 1];
        var hit = second;
        if (!(ReferenceEquals(hit.Source, s) && hit.Inherited.Equals(inherited) && hit.Shift.Equals(baselineShift)
            && string.Equals(hit.Style!.Locale, locale, StringComparison.Ordinal)))
            hit = (s, inherited, baselineShift, GetShared(s, inherited, baselineShift, locale));
        second = first;
        first = hit;
        return hit.Style!;
    }

    TextStyle GetShared(ComputedStyle s, in DecorationInfo inherited, float baselineShift, string? locale)
    {
        var deco = DecorationInfo.Combine(DecorationInfo.Of(s), inherited);
        var key = (s.FontGroup, s.TextGroup, deco, baselineShift, locale);
        if (_cache.TryGetValue(key, out var ts)) return ts;
        if (_cachePrev.TryGetValue(key, out ts))
        {
            if (_cache.Count >= CacheGenCapacity) RotateCache();
            _cache[key] = ts;
            return ts;
        }
        ts = Create(s, 1f, deco, baselineShift, locale);
        if (_cache.Count >= CacheGenCapacity) RotateCache();
        _cache[key] = ts;
        return ts;
    }

    void RotateCache()
    {
        _cachePrev.Clear();
        (_cache, _cachePrev) = (_cachePrev, _cache);
    }

    const int TextStyleSets = 64;

    readonly (ComputedStyle? Source, DecorationInfo Inherited, float Shift, TextStyle? Style)[] _textStyleFront = new (ComputedStyle?, DecorationInfo, float, TextStyle?)[2 * TextStyleSets];

    public void Clear()
    {
        _cache.Clear();
        _cachePrev.Clear();
        Array.Clear(_textStyleFront, 0, _textStyleFront.Length);
        Array.Clear(_paragraphStyles, 0, _paragraphStyles.Length);
    }

    /// <summary>
    /// 段落中行内元素的 <c>vertical-align</c> 换算为基线偏移（px，向上为正）：<c>sub</c> 降低父元素字号的 0.2 倍、<c>super</c>
    /// 抬高 0.34 倍（与常见浏览器的默认下标 / 上标位置相近），长度与百分比（相对自身的行高）原样；其余关键字（middle、top ...）
    /// 需要行内盒的对齐，段落中按 baseline 处理。
    /// </summary>
    public static float BaselineShiftOf(ComputedStyle s, ComputedStyle? parent)
    {
        var va = s.VerticalAlign;
        float parentSize = parent?.FontSize ?? s.FontSize;
        float v = va.Kind switch
        {
            CssVerticalAlignKind.Sub => -0.2f * parentSize,
            CssVerticalAlignKind.Super => 0.34f * parentSize,
            CssVerticalAlignKind.Length => va.Length.Resolve(LineHeightPx(s)),
            _ => 0,
        };
        return float.IsNaN(v) || float.IsInfinity(v) ? 0 : Math.Max(-TextStyle.MaxFontSize, Math.Min(TextStyle.MaxFontSize, v));
    }

    static float LineHeightPx(ComputedStyle s) => s.LineHeight.Kind switch
    {
        LineHeightKind.Number => s.LineHeight.Value * s.FontSize,
        LineHeightKind.Length => s.LineHeight.Value,
        _ => 1.2f * s.FontSize,
    };

    static TextStyle Create(ComputedStyle s, float alphaFactor, in DecorationInfo deco, float baselineShift, string? locale)
    {
        // -webkit-text-fill-color 的初始值是 currentColor（即 color）
        var color = s.ResolveColor(s.WebkitTextFillColor);
        if (alphaFactor != 1f) color = color.WithAlpha(color.A * alphaFactor);
        return new TextStyle
        {
            FontFamilies = MapFamilies(s.FontFamily),
            FontSize = s.FontSize,
            FontWeight = new FontWeight((int)Math.Round(Math.Max(1, Math.Min(1000, s.FontWeight)))),
            FontStyle = s.FontStyle switch
            {
                CssFontStyle.Italic => Graphics.Text.FontStyle.Italic,
                CssFontStyle.Oblique => Graphics.Text.FontStyle.Oblique,
                _ => Graphics.Text.FontStyle.Normal,
            },
            FontStretch = MapStretch(s.FontStretch),
            Color = color,
            LetterSpacing = Finite(s.LetterSpacing),
            WordSpacing = Finite(s.WordSpacing),
            TextTransform = s.TextTransform switch
            {
                CssTextTransform.Uppercase => TextTransform.Uppercase,
                CssTextTransform.Lowercase => TextTransform.Lowercase,
                CssTextTransform.Capitalize => TextTransform.Capitalize,
                _ => TextTransform.None,
            },
            Decoration = deco.Lines,
            DecorationStyle = deco.Style,
            DecorationColor = deco.IsNone ? null : alphaFactor != 1f ? deco.Color.WithAlpha(deco.Color.A * alphaFactor) : deco.Color,
            DecorationThickness = deco.IsNone ? float.NaN : deco.Thickness,
            UnderlineOffset = s.TextUnderlineOffset.Kind == SizeKind.LengthPercentage ? Finite(s.TextUnderlineOffset.Value.Resolve(s.FontSize)) : float.NaN,
            UnderlinePosition = (s.TextUnderlinePosition & CssTextUnderlinePosition.Under) != 0 ? UnderlinePosition.Under : UnderlinePosition.Auto,
            Shadows = MapShadows(s, alphaFactor),
            Features = MapFeatures(s),
            Variation = MapVariation(s.FontVariationSettings),
            BaselineShift = baselineShift,
            Locale = locale,
        };
    }

    static float Finite(float v) => float.IsNaN(v) || float.IsInfinity(v) ? 0 : v;

    static IReadOnlyList<TextShadow>? MapShadows(ComputedStyle s, float alphaFactor)
    {
        var list = s.TextShadow;
        if (list.IsNone) return null;
        int n = Math.Min(list.Shadows.Count, TextStyle.MaxShadows);
        var result = new TextShadow[n];
        for (int i = 0; i < n; i++)
        {
            var sh = list.Shadows[i];
            var c = s.ResolveColor(sh.Color);
            if (alphaFactor != 1f) c = c.WithAlpha(c.A * alphaFactor);
            result[i] = new TextShadow(sh.OffsetX, sh.OffsetY, sh.Blur, c);
        }
        return result;
    }

    /// <summary>
    /// OpenType 特性：<c>font-variant-numeric</c>、<c>font-variant-caps</c>、<c>font-kerning</c> 先映射为对应特性
    /// （CSS Fonts 4 §6），<c>font-feature-settings</c> 的显式设置排在后面（同一特性以它为准）。
    /// </summary>
    static IReadOnlyList<FontFeature>? MapFeatures(ComputedStyle s)
    {
        List<FontFeature>? list = null;
        [MethodImpl(MethodImplOptions.NoInlining)]
        void Add(string tag, uint value = 1)
        {
            if ((list ??= new List<FontFeature>()).Count < MaxFeatures) list.Add(new FontFeature(tag, value));
        }
        var n = s.FontVariantNumeric;
        if (n != CssFontVariantNumeric.Normal)
        {
            if ((n & CssFontVariantNumeric.LiningNums) != 0) Add("lnum");
            if ((n & CssFontVariantNumeric.OldstyleNums) != 0) Add("onum");
            if ((n & CssFontVariantNumeric.ProportionalNums) != 0) Add("pnum");
            if ((n & CssFontVariantNumeric.TabularNums) != 0) Add("tnum");
            if ((n & CssFontVariantNumeric.DiagonalFractions) != 0) Add("frac");
            if ((n & CssFontVariantNumeric.StackedFractions) != 0) Add("afrc");
            if ((n & CssFontVariantNumeric.Ordinal) != 0) Add("ordn");
            if ((n & CssFontVariantNumeric.SlashedZero) != 0) Add("zero");
        }
        switch (s.FontVariantCaps)
        {
            case CssFontVariantCaps.SmallCaps: Add("smcp"); break;
            case CssFontVariantCaps.AllSmallCaps: Add("c2sc"); Add("smcp"); break;
            case CssFontVariantCaps.PetiteCaps: Add("pcap"); break;
            case CssFontVariantCaps.AllPetiteCaps: Add("c2pc"); Add("pcap"); break;
            case CssFontVariantCaps.Unicase: Add("unic"); break;
            case CssFontVariantCaps.TitlingCaps: Add("titl"); break;
        }
        if (s.FontKerning == CssFontKerning.None) Add("kern", 0);
        foreach (var f in s.FontFeatureSettings)
        {
            if (f.Tag is not { Length: 4 } tag) continue;
            Add(tag, (uint)Math.Max(0, f.Value));
        }
        return list;
    }

    static FontVariation MapVariation(CssList<CssFontVariation> settings)
    {
        if (settings.Count == 0) return default;
        var list = new List<VariationSetting>(Math.Min(settings.Count, MaxFeatures));
        foreach (var v in settings)
        {
            if (list.Count >= MaxFeatures) break;
            if (v.Tag is not { Length: 4 } tag || float.IsNaN(v.Value) || float.IsInfinity(v.Value)) continue;
            uint t = ((uint)tag[0] << 24) | ((uint)tag[1] << 16) | ((uint)tag[2] << 8) | tag[3];
            list.Add(new VariationSetting(t, v.Value));
        }
        return list.Count == 0 ? default : new FontVariation(list.ToArray());
    }

    static IReadOnlyList<string> MapFamilies(FontFamilyList list)
    {
        var f = list.Families;
        if (f.Count == 0) return Array.Empty<string>();
        var names = new string[f.Count];
        for (int i = 0; i < names.Length; i++) names[i] = f[i].Name;
        return names;
    }

    static FontStretch MapStretch(float percent)
    {
        // CSS 关键字对应的百分比：50 62.5 75 87.5 100 112.5 125 150 200，取最近的
        ReadOnlySpan<float> table = stackalloc float[] { 50f, 62.5f, 75f, 87.5f, 100f, 112.5f, 125f, 150f, 200f };
        int best = 4;
        float bestDiff = float.MaxValue;
        for (int i = 0; i < table.Length; i++)
        {
            float d = Math.Abs(table[i] - percent);
            if (d < bestDiff)
            {
                bestDiff = d;
                best = i;
            }
        }
        return (FontStretch)(best + 1);
    }

    /// <summary>
    /// 段落样式的共享表：段落样式只取决于计算样式、文本样式与是否单行，且不可变；样式引擎在样式相同的元素之间共享计算样式实例，
    /// 所以按（计算样式, 文本样式, 单行）的引用复用（列表中每行文字原来各建一份）。共享的段落样式也让 <see cref="TextLayout"/>
    /// 的等价比较与段落共享表（RenderPipeline.BuildShared）直接按引用命中。两路组相联（每组按最近使用排序），冲突只会少一次共享。
    /// </summary>
    readonly (ComputedStyle? Source, TextStyle? Text, bool SingleLine, ParagraphStyle? Style)[] _paragraphStyles = new (ComputedStyle?, TextStyle?, bool, ParagraphStyle?)[2 * ParagraphStyleSets];

    const int ParagraphStyleSets = 64;

    public ParagraphStyle GetParagraphStyle(ComputedStyle s, TextStyle textStyle, bool singleLine)
    {
        if (s.IsAnimatedSample) return CreateParagraphStyle(s, textStyle, singleLine);
        int set = 2 * ((System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s) * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(textStyle)) & (ParagraphStyleSets - 1));
        var table = _paragraphStyles;
        ref var first = ref table[set];
        if (ReferenceEquals(first.Source, s) && ReferenceEquals(first.Text, textStyle) && first.SingleLine == singleLine) return first.Style!;
        ref var second = ref table[set + 1];
        var hit = second;
        if (!(ReferenceEquals(hit.Source, s) && ReferenceEquals(hit.Text, textStyle) && hit.SingleLine == singleLine))
            hit = (s, textStyle, singleLine, CreateParagraphStyle(s, textStyle, singleLine));
        // 命中的（或新建的）放到第一路，原来第一路的退到第二路
        second = first;
        first = hit;
        return hit.Style!;
    }

    public ParagraphStyle CreateParagraphStyle(ComputedStyle s, TextStyle textStyle, bool singleLine)
    {
        var ws = s.WhiteSpace switch
        {
            CssWhiteSpace.Pre => WhiteSpace.Pre,
            CssWhiteSpace.Nowrap => WhiteSpace.NoWrap,
            CssWhiteSpace.PreWrap => WhiteSpace.PreWrap,
            CssWhiteSpace.BreakSpaces => WhiteSpace.BreakSpaces,
            CssWhiteSpace.PreLine => WhiteSpace.PreLine,
            _ => WhiteSpace.Normal,
        };
        if (singleLine && ws is WhiteSpace.Normal or WhiteSpace.PreLine or WhiteSpace.PreWrap or WhiteSpace.BreakSpaces)
            ws = ws == WhiteSpace.Normal || ws == WhiteSpace.PreLine ? WhiteSpace.NoWrap : WhiteSpace.Pre;
        var overflowWrap = s.OverflowWrap switch
        {
            CssOverflowWrap.BreakWord => OverflowWrap.BreakWord,
            CssOverflowWrap.Anywhere => OverflowWrap.Anywhere,
            _ => OverflowWrap.Normal,
        };
        var wordBreak = WordBreak.Normal;
        switch (s.WordBreak)
        {
            case CssWordBreak.BreakAll: wordBreak = WordBreak.BreakAll; break;
            case CssWordBreak.KeepAll: wordBreak = WordBreak.KeepAll; break;
            // word-break: break-word（已废弃）= normal + overflow-wrap: anywhere
            case CssWordBreak.BreakWord: overflowWrap = OverflowWrap.Anywhere; break;
        }
        // text-wrap-mode: nowrap（white-space 的换行部分）：保留空白的模式变为 pre，其余为 nowrap
        if (s.TextWrapMode == CssTextWrapMode.Nowrap)
            ws = ws is WhiteSpace.Pre or WhiteSpace.PreWrap or WhiteSpace.BreakSpaces or WhiteSpace.PreLine ? WhiteSpace.Pre : WhiteSpace.NoWrap;
        var lh = s.LineHeight;
        var lineHeight = lh.Kind switch
        {
            LineHeightKind.Number => TextLineHeight.Multiple(lh.Value),
            LineHeightKind.Length => TextLineHeight.Pixels(lh.Value),
            _ => TextLineHeight.Normal,
        };
        // text-overflow: ellipsis 只在溢出被裁剪时生效
        bool ellipsis = s.TextOverflow == CssTextOverflow.Ellipsis && s.OverflowX != CssOverflow.Visible;
        // -webkit-line-clamp：只在 display: -webkit-box / -webkit-inline-box 且 -webkit-box-orient: vertical 时生效，最后一行加省略号
        int maxLines = 0;
        if (s.WebkitLineClamp > 0 && s.Display is CssDisplay.WebkitBox or CssDisplay.WebkitInlineBox && s.WebkitBoxOrient is CssBoxOrient.Vertical or CssBoxOrient.BlockAxis)
        {
            maxLines = s.WebkitLineClamp;
            ellipsis = true;
        }
        var indent = s.TextIndent;
        var tab = s.TabSize;
        return new ParagraphStyle
        {
            TextStyle = textStyle,
            TextAlign = s.TextAlign switch
            {
                CssTextAlign.End => TextAlign.End,
                CssTextAlign.Left => TextAlign.Left,
                CssTextAlign.Right => TextAlign.Right,
                CssTextAlign.Center => TextAlign.Center,
                CssTextAlign.Justify => TextAlign.Justify,
                _ => TextAlign.Start,
            },
            // 段落方向参与双向算法，并决定 start / end 对齐落在哪一侧
            Direction = s.Direction == CssDirection.Rtl ? ParagraphDirection.RightToLeft : ParagraphDirection.LeftToRight,
            LineHeight = lineHeight,
            WhiteSpace = ws,
            WordBreak = wordBreak,
            OverflowWrap = overflowWrap,
            Ellipsis = ellipsis ? ParagraphStyle.HorizontalEllipsis : null,
            MaxLines = maxLines,
            TextIndent = indent.Length.Calc is null ? Finite(indent.Length.Length) : 0,
            TextIndentPercent = indent.Length.Calc is null && indent.Length.HasPercentage ? Finite(indent.Length.Percentage) / 100f : 0,
            HangingIndent = indent.Hanging,
            IndentEachLine = indent.EachLine,
            TabSize = Finite(tab.Value),
            TabSizeIsLength = tab.IsLength,
            TextWrapStyle = s.TextWrapStyle switch
            {
                CssTextWrapStyle.Balance => TextWrapStyle.Balance,
                CssTextWrapStyle.Stable or CssTextWrapStyle.Pretty => TextWrapStyle.Stable,
                _ => TextWrapStyle.Auto,
            },
        };
    }
}
