using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Layout;
using CssLength = AwAUI.Css.Values.LengthPercentage;
using LayoutLength = AwAUI.Layout.LengthPercentage;

namespace AwAUI.UI;

/// <summary>
/// 含百分比的 CSS 长度（<c>calc(50% - 8px)</c>、<c>min(100%, 400px)</c> ...）在布局层的表示（design/08）。
/// 按 CSS 计算值做<b>值相等</b>比较：每次样式重算都会产生新实例，若按引用比较，<see cref="LayoutStyle"/> 会被误判为变化而触发重排。
/// <see cref="Resolve"/> 是纯函数。
/// </summary>
internal sealed class CssLayoutCalc : LayoutCalc
{
    readonly CssLength _value;

    public CssLayoutCalc(CssLength value) => _value = value;

    public override float Resolve(float percentBasis)
    {
        if (float.IsNaN(percentBasis)) return float.NaN;
        return _value.Resolve(percentBasis);
    }

    public override bool HasPercentage => _value.HasPercentage || _value.Calc is not null;

    public override bool Equals(object? obj) => obj is CssLayoutCalc c && c._value.Equals(_value);

    public override int GetHashCode() => _value.GetHashCode();

    public override string ToString() => _value.ToString();
}

/// <summary>
/// <c>calc-size()</c> 计算值在布局层的表示（CSS Values 5）：按 <see cref="CalcSizeValue"/> 做值相等比较，
/// 避免每次样式重算或动画采样无变化时误触重排。
/// </summary>
internal sealed class CssLayoutCalcSize : LayoutCalcSize
{
    readonly CalcSizeValue _value;
    readonly LayoutCalc? _basisCalc;

    public CssLayoutCalcSize(CalcSizeValue value)
    {
        _value = value;
        if (value.BasisKind == CalcSizeBasisKind.LengthPercentage && !value.BasisLength.IsFixed && (value.BasisLength.Calc is not null || value.BasisLength.Length != 0))
            _basisCalc = new CssLayoutCalc(value.BasisLength);
    }

    public override CalcSizeBasis Basis => _value.BasisKind switch
    {
        CalcSizeBasisKind.Any => CalcSizeBasis.Any,
        CalcSizeBasisKind.Auto => CalcSizeBasis.Auto,
        CalcSizeBasisKind.MinContent => CalcSizeBasis.MinContent,
        CalcSizeBasisKind.MaxContent => CalcSizeBasis.MaxContent,
        CalcSizeBasisKind.FitContent => CalcSizeBasis.FitContent,
        CalcSizeBasisKind.Content => CalcSizeBasis.Content,
        _ => _value.BasisLength.IsFixed ? CalcSizeBasis.Length
            : _basisCalc is not null ? CalcSizeBasis.Calc
            : CalcSizeBasis.Percent,
    };

    public override float BasisValue => _value.BasisKind != CalcSizeBasisKind.LengthPercentage ? 0f
        : _value.BasisLength.IsFixed ? _value.BasisLength.Length
        : _basisCalc is null ? _value.BasisLength.Percentage
        : 0f;

    public override LayoutCalc? BasisCalc => _basisCalc;

    public override bool HasPercentage => _value.HasPercentage;

    public override bool UsesSize => _value.UsesSize;

    public override float Resolve(float percentBasis, float sizeBasis)
    {
        if (float.IsNaN(percentBasis) && _value.Expression.HasPercentage) return float.NaN;
        if (float.IsNaN(sizeBasis) && _value.UsesSize) return float.NaN;
        return _value.Evaluate(percentBasis, sizeBasis);
    }

    public override bool Equals(object? obj) => obj is CssLayoutCalcSize c && c._value.Equals(_value);

    public override int GetHashCode() => _value.GetHashCode();

    public override string ToString() => _value.ToString();
}

/// <summary>
/// 计算样式 → 布局输入（design/07「ComputedStyle → LayoutStyle 映射」）。只在布局类分组变化时调用（结果按计算样式缓存在
/// <see cref="RenderBox.MappedStyle"/>），映射结果相等时 <see cref="LayoutNode.Style"/> 不会标脏。
/// <list type="bullet">
/// <item>CSS 的 <c>display</c> 初始值是 <c>inline</c>：没有行内格式化上下文（design/08），<c>inline</c> / <c>inline-block</c> 映射为
/// 收缩适应宽度的 <see cref="Display.InlineFlex"/>（<c>inline-block</c> 用纵向主轴，子元素像块一样堆叠）；<c>grid / inline-grid</c> 映射为网格。
/// 开启行内格式化上下文时 <c>inline-block</c> 映射为 <see cref="Display.InlineBlock"/>（内部按块布局，在行内上下文中是原子行内盒，design/27 P1）。</item>
/// <item>网格的轨道列表、区域与放置线按内容转换为布局类型（按计算值实例缓存）；<c>order</c>、<c>justify-self</c>、网格放置属性对所有元素映射。</item>
/// <item>含百分比的 padding / gap 由布局引擎在解析后截断为非负；宽高等尺寸由引擎按 min/max 约束处理。</item>
/// <item><c>position: sticky</c> 映射为 <see cref="Position.Sticky"/>：布局时与 static 相同（占据静态空间），
/// 滚动偏移产生的视觉偏移由 <see cref="RenderPipeline"/> 在绝对几何阶段施加（design/08）。</item>
/// </list>
/// </summary>
internal static class LayoutMapper
{
    /// <summary>匿名文本叶子（容器中的裸字符串）使用的样式：块级、无盒模型装饰。</summary>
    public static readonly LayoutStyle AnonymousText = LayoutStyle.Default;

    /// <summary>含原子行内盒的匿名段落（design/27 P1）：行内内容节点，方向取容器的（原子盒的相对定位按它解析）。</summary>
    public static readonly LayoutStyle InlineContent = LayoutStyle.Default with { Display = Display.InlineContent };
    public static readonly LayoutStyle InlineContentRtl = InlineContent with { Direction = Direction.Rtl };

    /// <param name="scale">设备像素比：边框宽度与绘制一样向下对齐到设备像素（非零时至少 1 个设备像素），布局与绘制的边框一致。</param>
    /// <param name="tables">是否启用表格布局（<see cref="RenderPipeline.TableLayoutEnabled"/>）：启用时 <c>table*</c> 映射为表格的盒类型，
    /// 关闭时按原来的近似（表格、行组、单元格按块，<c>table-row</c> 近似为横向 flex）。</param>
    /// <param name="inlineFormatting">是否启用行内格式化上下文（<see cref="RenderPipeline.InlineFormattingEnabled"/>）：启用时
    /// <c>inline-block</c>（以及未启用表格布局时的 <c>inline-table</c>）映射为内部按块布局的 <see cref="Display.InlineBlock"/>，
    /// 它们在行内上下文中是原子行内盒（design/27 §3.4）；关闭时按原来的纵向 <see cref="Display.InlineFlex"/> 近似。</param>
    public static LayoutStyle Map(ComputedStyle s, float scale, bool tables = false, bool inlineFormatting = false)
    {
        bool inlineBlock = false;
        var display = tables && MapTableDisplay(s.Display) is Display td ? td : MapDisplay(s.Display, out inlineBlock);
        if (inlineBlock && inlineFormatting && s.Display is CssDisplay.InlineBlock or CssDisplay.WebkitInlineBox or CssDisplay.InlineTable)
        {
            display = Display.InlineBlock;
            inlineBlock = false;
        }
        // 单次分配构造 LayoutStyle：把 Flex / Grid / InlineBlock / TableRow / Gap 预计算到局部变量，
        // 避免原来对 ~600B LayoutStyle 记录连续执行 2–4 次 with 复制。
        var flexDirection = FlexDirection.Row;
        var flexWrap = FlexWrap.NoWrap;
        var justifyContent = JustifyContent.Normal;
        var alignItems = AlignItems.Normal;
        var alignContent = AlignContent.Normal;
        var justifyItems = JustifyItems.Normal;
        AwAUI.Layout.LengthPercentage? optRowGap = null;
        AwAUI.Layout.LengthPercentage? optColumnGap = null;
        GridTrackList? gridTemplateCols = null;
        GridTrackList? gridTemplateRows = null;
        GridAreas? gridTemplateAreas = null;
        GridTrackList? gridAutoCols = null;
        GridTrackList? gridAutoRows = null;
        var gridAutoFlow = GridAutoFlow.Row;

        if (inlineBlock)
        {
            // inline-block：子元素按块堆叠（纵向主轴、拉伸），flex 容器属性不生效
            flexDirection = FlexDirection.Column;
        }
        else if (s.Display == CssDisplay.TableRow && !tables)
        {
            // 表格行映射为横向 flex：单元格默认拉伸到行高（与表格单元格一样等高）
            flexDirection = FlexDirection.Row;
            alignItems = AlignItems.Stretch;
        }
        else if (display is Display.Flex or Display.InlineFlex)
        {
            flexDirection = s.FlexDirection switch
            {
                CssFlexDirection.RowReverse => FlexDirection.RowReverse,
                CssFlexDirection.Column => FlexDirection.Column,
                CssFlexDirection.ColumnReverse => FlexDirection.ColumnReverse,
                _ => FlexDirection.Row,
            };
            flexWrap = s.FlexWrap switch
            {
                CssFlexWrap.Wrap => FlexWrap.Wrap,
                CssFlexWrap.WrapReverse => FlexWrap.WrapReverse,
                _ => FlexWrap.NoWrap,
            };
            justifyContent = MapJustify(s.JustifyContent);
            alignItems = MapAlignItems(s.AlignItems);
            alignContent = MapAlignContent(s.AlignContent);
            if (s.RowGap.Kind == SizeKind.LengthPercentage) optRowGap = ToLength(s.RowGap.Value);
            if (s.ColumnGap.Kind == SizeKind.LengthPercentage) optColumnGap = ToLength(s.ColumnGap.Value);
        }
        else if (display is Display.Grid or Display.InlineGrid)
        {
            gridTemplateCols = ToTrackList(s.GridTemplateColumns);
            gridTemplateRows = ToTrackList(s.GridTemplateRows);
            gridTemplateAreas = ToAreas(s.GridTemplateAreas);
            gridAutoCols = ToAutoTracks(s.GridAutoColumns);
            gridAutoRows = ToAutoTracks(s.GridAutoRows);
            gridAutoFlow = (GridAutoFlow)(int)s.GridAutoFlow;
            justifyItems = MapJustifyItems(s.JustifyItems);
            justifyContent = MapJustify(s.JustifyContent);
            alignItems = MapAlignItems(s.AlignItems);
            alignContent = MapAlignContent(s.AlignContent);
            if (s.RowGap.Kind == SizeKind.LengthPercentage) optRowGap = ToLength(s.RowGap.Value);
            if (s.ColumnGap.Kind == SizeKind.LengthPercentage) optColumnGap = ToLength(s.ColumnGap.Value);
        }

        var style = new LayoutStyle
        {
            Display = display,
            // direction 影响块级对齐、flex 主轴与网格列方向（见 LayoutEngine）
            Direction = s.Direction == CssDirection.Rtl ? Direction.Rtl : Direction.Ltr,
            Position = s.Position switch
            {
                CssPosition.Relative => Position.Relative,
                CssPosition.Sticky => Position.Sticky,
                CssPosition.Absolute => Position.Absolute,
                CssPosition.Fixed => Position.Fixed,
                _ => Position.Static,
            },
            BoxSizing = s.BoxSizing == CssBoxSizing.BorderBox ? BoxSizing.BorderBox : BoxSizing.ContentBox,
            OverflowX = MapOverflow(s.OverflowX),
            OverflowY = MapOverflow(s.OverflowY),
            Width = ToDimension(s.Width),
            Height = ToDimension(s.Height),
            MinWidth = ToDimension(s.MinWidth),
            MinHeight = ToDimension(s.MinHeight),
            MaxWidth = ToDimension(s.MaxWidth),
            MaxHeight = ToDimension(s.MaxHeight),
            // aspect-ratio：非替换元素没有固有宽高比（替换元素由 RenderPipeline.SyncReplaced 与固有宽高比合成后覆盖）
            AspectRatio = s.AspectRatio.Resolve(null),
            Margin = new Edges<LengthPercentageAuto>(ToAuto(s.MarginTop), ToAuto(s.MarginRight), ToAuto(s.MarginBottom), ToAuto(s.MarginLeft)),
            Padding = new Edges<LayoutLength>(ToLength(s.PaddingTop), ToLength(s.PaddingRight), ToLength(s.PaddingBottom), ToLength(s.PaddingLeft)),
            Border = new Edges<float>(BorderWidth(s.BorderTopWidth, s.BorderTopStyle, scale), BorderWidth(s.BorderRightWidth, s.BorderRightStyle, scale),
                BorderWidth(s.BorderBottomWidth, s.BorderBottomStyle, scale), BorderWidth(s.BorderLeftWidth, s.BorderLeftStyle, scale)),
            Inset = new Edges<LengthPercentageAuto>(ToAuto(s.Top), ToAuto(s.Right), ToAuto(s.Bottom), ToAuto(s.Left)),
            FlexDirection = flexDirection,
            FlexWrap = flexWrap,
            FlexGrow = s.FlexGrow,
            FlexShrink = s.FlexShrink,
            FlexBasis = ToDimension(s.FlexBasis),
            JustifyContent = justifyContent,
            AlignItems = alignItems,
            AlignSelf = MapAlignSelf(s.AlignSelf),
            AlignContent = alignContent,
            OptionalRowGap = optRowGap,
            OptionalColumnGap = optColumnGap,
            Order = s.Order,
            JustifyItems = justifyItems,
            JustifySelf = MapJustifySelf(s.JustifySelf),
            GridTemplateColumns = gridTemplateCols,
            GridTemplateRows = gridTemplateRows,
            GridTemplateAreas = gridTemplateAreas,
            GridAutoColumns = gridAutoCols,
            GridAutoRows = gridAutoRows,
            GridAutoFlow = gridAutoFlow,
            GridRowStart = ToLine(s.GridRowStart),
            GridRowEnd = ToLine(s.GridRowEnd),
            GridColumnStart = ToLine(s.GridColumnStart),
            GridColumnEnd = ToLine(s.GridColumnEnd),
        };
        if (tables && display is Display.Table or Display.TableCell or Display.TableCaption or Display.TableRow or Display.TableRowGroup
                or Display.TableHeaderGroup or Display.TableFooterGroup or Display.TableColumn or Display.TableColumnGroup)
            return MapTableProperties(s, style);
        return style;
    }

    /// <summary>两个计算样式的布局属性是否仅在尺寸（width/height/min/max）或定位偏移（top/right/bottom/left）上不同。</summary>
    internal static bool OnlyBoxSizeOrInsetChanged(ComputedStyle a, ComputedStyle b)
    {
        // 类名切换（如阈值换色）可能产生内容相同、引用不同的分组。
        // 相同引用是热路径，不同引用必须完整核对才允许沿用独占布局样式。
        if ((!ReferenceEquals(a.FlexGroup, b.FlexGroup) && !a.FlexGroup.Equals(b.FlexGroup))
            || (!ReferenceEquals(a.BorderGroup, b.BorderGroup) && !a.BorderGroup.Equals(b.BorderGroup))
            || (!ReferenceEquals(a.BehaviorGroup, b.BehaviorGroup) && !a.BehaviorGroup.Equals(b.BehaviorGroup))
            || a.Direction != b.Direction
            || a.Position != b.Position)
            return false;
        if (!ReferenceEquals(a.BoxGroup, b.BoxGroup))
        {
            var ba = a.BoxGroup;
            var bb = b.BoxGroup;
            if (ba.Display != bb.Display || ba.BoxSizing != bb.BoxSizing
                || !ba.MarginTop.Equals(bb.MarginTop) || !ba.MarginRight.Equals(bb.MarginRight)
                || !ba.MarginBottom.Equals(bb.MarginBottom) || !ba.MarginLeft.Equals(bb.MarginLeft)
                || !ba.PaddingTop.Equals(bb.PaddingTop) || !ba.PaddingRight.Equals(bb.PaddingRight)
                || !ba.PaddingBottom.Equals(bb.PaddingBottom) || !ba.PaddingLeft.Equals(bb.PaddingLeft)
                || ba.OverflowX != bb.OverflowX || ba.OverflowY != bb.OverflowY
                || !ba.AspectRatio.Equals(bb.AspectRatio) || !ba.VerticalAlign.Equals(bb.VerticalAlign)
                || ba.FieldSizing != bb.FieldSizing || ba.ContainerType != bb.ContainerType
                || ba.TableLayout != bb.TableLayout || ba.Resize != bb.Resize || ba.Contain != bb.Contain)
                return false;
        }
        return true;
    }

    /// <summary>仅映射动态内联样式常用的尺寸与定位偏移，避免重新分配整个 <see cref="LayoutStyle"/>。</summary>
    internal static void MapBoxSizeAndInset(
        ComputedStyle s,
        out Dimension width, out Dimension height,
        out Dimension minWidth, out Dimension minHeight,
        out Dimension maxWidth, out Dimension maxHeight,
        out Edges<LengthPercentageAuto> inset)
    {
        width = ToDimension(s.Width);
        height = ToDimension(s.Height);
        minWidth = ToDimension(s.MinWidth);
        minHeight = ToDimension(s.MinHeight);
        maxWidth = ToDimension(s.MaxWidth);
        maxHeight = ToDimension(s.MaxHeight);
        inset = new Edges<LengthPercentageAuto>(ToAuto(s.Top), ToAuto(s.Right), ToAuto(s.Bottom), ToAuto(s.Left));
    }

    /// <summary>
    /// 子元素的绘制顺序（CSS Display 3「order-modified document order」）：flex / grid 容器的子元素按 (<c>order</c>, 文档顺序) 稳定排序，
    /// 与布局引擎排列项目的顺序一致；其他容器、或所有子元素的 order 都是 0 时直接返回 <see cref="Element.Children"/>（不分配）。
    /// 命中测试按绘制记录的逆序进行，所以随之一致。<paramref name="scratch"/> 是调用方复用的缓冲。
    /// </summary>
    internal static IReadOnlyList<Element> PaintOrder(Element container, List<Element> scratch)
    {
        // ::before / ::after 盒（帧管线私有的元素，不在子节点列表中）：第一个 / 最后一个绘制
        // ::marker（outside 或单独成行的 inside 标记）在 ::before 之前
        bool isContainer = container.Render?.Kind == BoxKind.Container;
        var (before, after) = isContainer ? RenderPipeline.GeneratedOf(container) : (null, null);
        var marker = isContainer ? RenderPipeline.MarkerBoxOf(container) : null;
        if (before is null && after is null && marker is null) return OrderedChildren(container, scratch);
        var ordered = OrderedChildren(container, scratch);
        if (ReferenceEquals(ordered, scratch))
        {
            // 原地插入到调用方复用的 scratch，零临时列表分配
            if (before is not null) scratch.Insert(0, before);
            if (marker is not null) scratch.Insert(0, marker);
            if (after is not null) scratch.Add(after);
            return scratch;
        }
        scratch.Clear();
        if (marker is not null) scratch.Add(marker);
        if (before is not null) scratch.Add(before);
        for (int i = 0; i < ordered.Count; i++) scratch.Add(ordered[i]);
        if (after is not null) scratch.Add(after);
        return scratch;
    }

    static IReadOnlyList<Element> OrderedChildren(Element container, List<Element> scratch)
    {
        // 行内格式化上下文的根：盒树子节点（匿名段落与块级盒，树序；见 RenderPipeline.Inline.cs）
        var ch = RenderPipeline.BoxChildrenOf(container);
        var display = container.Render?.Style?.Display;
        if (display is not (CssDisplay.Flex or CssDisplay.InlineFlex or CssDisplay.Grid or CssDisplay.InlineGrid)) return ch;
        bool any = false;
        for (int i = 0; i < ch.Count && !any; i++) any = ch[i].Render?.Style is { Order: not 0 };
        if (!any) return ch;
        scratch.Clear();
        for (int i = 0; i < ch.Count; i++) scratch.Add(ch[i]);
        if (scratch.Count > 32)
        {
            // 键 = (order, 原下标)，互不相同，所以结果稳定；O(n log n)
            var keys = new long[scratch.Count];
            var arr = scratch.ToArray();
            for (int i = 0; i < arr.Length; i++) keys[i] = ((long)OrderOf(arr[i]) << 32) | (uint)i;
            Array.Sort(keys, arr);
            for (int i = 0; i < arr.Length; i++) scratch[i] = arr[i];
            return scratch;
        }
        // 插入排序：稳定，子元素少时最快
        for (int i = 1; i < scratch.Count; i++)
        {
            var x = scratch[i];
            int o = OrderOf(x), j = i - 1;
            while (j >= 0 && OrderOf(scratch[j]) > o)
            {
                scratch[j + 1] = scratch[j];
                j--;
            }
            scratch[j + 1] = x;
        }
        return scratch;

        static int OrderOf(Element e) => e.Render?.Style?.Order ?? 0;
    }

    /// <summary>
    /// 替换元素（图片、SVG）的布局样式：标记为替换元素（块布局与绝对定位都不拉伸其 auto 尺寸，网格中 normal 按 start），
    /// 并用合成后的宽高比（<paramref name="usedRatio"/>，CSS <c>aspect-ratio</c> 与固有比例合成）覆盖 CSS 的比值。
    /// 由 <see cref="RenderPipeline"/> 在映射替换元素时调用，取代原来「display 映射为 InlineFlex」的规避做法。
    /// </summary>
    public static LayoutStyle ForReplaced(LayoutStyle mapped, float? usedRatio) =>
        mapped with { IsReplaced = true, AspectRatio = usedRatio ?? mapped.AspectRatio };

    /// <summary>与 <see cref="BoxPainter.GetBorderWidths"/> 相同的使用值：none / hidden 为 0，其余对齐到设备像素。</summary>
    static float BorderWidth(float width, CssLineStyle style, float scale) =>
        style is CssLineStyle.None or CssLineStyle.Hidden ? 0 : BoxPainter.SnapWidth(width, scale);

    /// <summary>
    /// 表格布局开启时的 display 映射。<c>inline-table</c> 与 <c>table</c> 一样映射为表格盒（UI 层再包上包装盒）：没有行内格式化上下文，
    /// 它与 inline-block 一样在块流中纵向堆叠、宽度收缩适应。
    /// </summary>
    static Display? MapTableDisplay(CssDisplay d) => d switch
    {
        CssDisplay.Table or CssDisplay.InlineTable => Display.Table,
        CssDisplay.TableRowGroup => Display.TableRowGroup,
        CssDisplay.TableHeaderGroup => Display.TableHeaderGroup,
        CssDisplay.TableFooterGroup => Display.TableFooterGroup,
        CssDisplay.TableRow => Display.TableRow,
        CssDisplay.TableCell => Display.TableCell,
        CssDisplay.TableColumn => Display.TableColumn,
        CssDisplay.TableColumnGroup => Display.TableColumnGroup,
        CssDisplay.TableCaption => Display.TableCaption,
        _ => null,
    };

    /// <summary>
    /// 表格盒的 <c>border-spacing / table-layout / border-collapse</c>、单元格的 <c>vertical-align</c>、标题的 <c>caption-side</c>；
    /// 表格、行组、行、列、列组、单元格的四边边框样式（折叠边框模型的冲突解决用，见 LayoutEngine.TableCollapse.cs）；
    /// 行、行组、列、列组的 <c>visibility: collapse</c>。<c>border-collapse: collapse</c> 时 border-spacing 不生效（按 0）。
    /// 单元格中 baseline 以外的取值：top / text-top → top，bottom / text-bottom → bottom，middle → middle，其余（sub、super、长度）按 baseline（CSS 2.1 §17.5.3）。
    /// </summary>
    static LayoutStyle MapTableProperties(ComputedStyle s, LayoutStyle style)
    {
        switch (style.Display)
        {
            case Display.Table:
            {
                bool collapse = s.BorderCollapse == CssBorderCollapse.Collapse;
                var spacing = s.BorderSpacing;
                return style with
                {
                    BorderSpacingX = collapse ? 0 : spacing.Horizontal,
                    BorderSpacingY = collapse ? 0 : spacing.Vertical,
                    TableLayout = s.TableLayout == CssTableLayout.Fixed ? TableLayout.Fixed : TableLayout.Auto,
                    BorderCollapse = collapse,
                    TableBorderStyles = TableBorderStylesOf(s),
                };
            }
            case Display.TableCell:
                return style with
                {
                    VerticalAlign = s.VerticalAlign.Kind switch
                    {
                        CssVerticalAlignKind.Top or CssVerticalAlignKind.TextTop => CellVerticalAlign.Top,
                        CssVerticalAlignKind.Bottom or CssVerticalAlignKind.TextBottom => CellVerticalAlign.Bottom,
                        CssVerticalAlignKind.Middle => CellVerticalAlign.Middle,
                        _ => CellVerticalAlign.Baseline,
                    },
                    TableBorderStyles = TableBorderStylesOf(s),
                };
            case Display.TableCaption:
                return style with { CaptionSide = s.CaptionSide == CssCaptionSide.Bottom ? CaptionSide.Bottom : CaptionSide.Top };
            default:
                // 行、行组、列、列组
                return style with
                {
                    TableBorderStyles = TableBorderStylesOf(s),
                    VisibilityCollapse = s.Visibility == CssVisibility.Collapse,
                };
        }
    }

    static TableBorderStyles TableBorderStylesOf(ComputedStyle s) =>
        new(ToTableBorderStyle(s.BorderTopStyle), ToTableBorderStyle(s.BorderRightStyle), ToTableBorderStyle(s.BorderBottomStyle), ToTableBorderStyle(s.BorderLeftStyle));

    /// <summary>边框样式按折叠边框模型的优先级映射（CSS 2.1 §17.6.2.1）。</summary>
    internal static TableBorderStyle ToTableBorderStyle(CssLineStyle style) => style switch
    {
        CssLineStyle.Hidden => TableBorderStyle.Hidden,
        CssLineStyle.Dotted => TableBorderStyle.Dotted,
        CssLineStyle.Dashed => TableBorderStyle.Dashed,
        CssLineStyle.Solid => TableBorderStyle.Solid,
        CssLineStyle.Double => TableBorderStyle.Double,
        CssLineStyle.Groove => TableBorderStyle.Groove,
        CssLineStyle.Ridge => TableBorderStyle.Ridge,
        CssLineStyle.Inset => TableBorderStyle.Inset,
        CssLineStyle.Outset => TableBorderStyle.Outset,
        _ => TableBorderStyle.None,
    };

    static Display MapDisplay(CssDisplay d, out bool inlineBlock)
    {
        inlineBlock = false;
        switch (d)
        {
            case CssDisplay.Block:
            case CssDisplay.FlowRoot:
            // 没有表格与列表标记的布局：表格、行组、单元格、标题与 list-item 按块处理；-webkit-box 只用于行数截断（见 TextStyleMapper）
            case CssDisplay.Table:
            case CssDisplay.TableRowGroup:
            case CssDisplay.TableHeaderGroup:
            case CssDisplay.TableFooterGroup:
            case CssDisplay.TableCell:
            case CssDisplay.TableCaption:
            case CssDisplay.ListItem:
            case CssDisplay.WebkitBox:
                return Display.Block;
            case CssDisplay.TableRow:
                // 表格行：单元格横向排列（近似；列宽不跨行对齐）
                return Display.Flex;
            case CssDisplay.TableColumn:
            case CssDisplay.TableColumnGroup:
                // 列与列组不生成承载内容的盒
                return Display.None;
            case CssDisplay.Flex:
                return Display.Flex;
            case CssDisplay.Grid:
                return Display.Grid;
            case CssDisplay.InlineFlex:
                return Display.InlineFlex;
            case CssDisplay.InlineGrid:
                return Display.InlineGrid;
            case CssDisplay.None:
                return Display.None;
            case CssDisplay.Contents:
                return Display.Contents;
            default:
                // inline、inline-block、inline-table、-webkit-inline-box：没有行内格式化上下文，按收缩适应的块处理
                inlineBlock = true;
                return Display.InlineFlex;
        }
    }

    static Overflow MapOverflow(CssOverflow o) => o switch
    {
        CssOverflow.Hidden => Overflow.Hidden,
        CssOverflow.Clip => Overflow.Clip,
        CssOverflow.Scroll => Overflow.Scroll,
        CssOverflow.Auto => Overflow.Auto,
        _ => Overflow.Visible,
    };

    static byte MapOverflowFlags(int cssValue) => (cssValue & CssAlignment.OverflowMask) switch
    {
        CssAlignment.SafeFlag => LayoutAlignment.SafeFlag,
        CssAlignment.UnsafeFlag => LayoutAlignment.UnsafeFlag,
        _ => 0,
    };

    static JustifyContent MapJustify(CssJustifyContent j)
    {
        byte ov = MapOverflowFlags((int)j);
        var b = CssAlignment.Position(j) switch
        {
            CssJustifyContent.FlexStart => JustifyContent.FlexStart,
            CssJustifyContent.FlexEnd => JustifyContent.FlexEnd,
            CssJustifyContent.Start or CssJustifyContent.Left => JustifyContent.Start,
            CssJustifyContent.End or CssJustifyContent.Right => JustifyContent.End,
            CssJustifyContent.Center => JustifyContent.Center,
            CssJustifyContent.SpaceBetween => JustifyContent.SpaceBetween,
            CssJustifyContent.SpaceAround => JustifyContent.SpaceAround,
            CssJustifyContent.SpaceEvenly => JustifyContent.SpaceEvenly,
            CssJustifyContent.Stretch => JustifyContent.Stretch,
            CssJustifyContent.Baseline => JustifyContent.Baseline,
            CssJustifyContent.LastBaseline => JustifyContent.LastBaseline,
            _ => JustifyContent.Normal,
        };
        return (JustifyContent)((byte)b | ov);
    }

    static AlignItems MapAlignItems(CssAlignItems a)
    {
        byte ov = MapOverflowFlags((int)a);
        var b = CssAlignment.Position(a) switch
        {
            CssAlignItems.Stretch => AlignItems.Stretch,
            CssAlignItems.FlexStart => AlignItems.FlexStart,
            CssAlignItems.FlexEnd => AlignItems.FlexEnd,
            CssAlignItems.Start or CssAlignItems.SelfStart => AlignItems.Start,
            CssAlignItems.End or CssAlignItems.SelfEnd => AlignItems.End,
            CssAlignItems.Center => AlignItems.Center,
            CssAlignItems.Baseline => AlignItems.Baseline,
            CssAlignItems.LastBaseline => AlignItems.LastBaseline,
            _ => AlignItems.Normal,
        };
        return (AlignItems)((byte)b | ov);
    }

    static AlignSelf MapAlignSelf(CssAlignSelf a)
    {
        byte ov = MapOverflowFlags((int)a);
        var b = CssAlignment.Position(a) switch
        {
            CssAlignSelf.Normal => AlignSelf.Normal,
            CssAlignSelf.Stretch => AlignSelf.Stretch,
            CssAlignSelf.FlexStart => AlignSelf.FlexStart,
            CssAlignSelf.FlexEnd => AlignSelf.FlexEnd,
            CssAlignSelf.Start or CssAlignSelf.SelfStart => AlignSelf.Start,
            CssAlignSelf.End or CssAlignSelf.SelfEnd => AlignSelf.End,
            CssAlignSelf.Center => AlignSelf.Center,
            CssAlignSelf.Baseline => AlignSelf.Baseline,
            CssAlignSelf.LastBaseline => AlignSelf.LastBaseline,
            _ => AlignSelf.Auto,
        };
        return (AlignSelf)((byte)b | ov);
    }

    static JustifyItems MapJustifyItems(CssJustifyItems j)
    {
        byte ov = MapOverflowFlags((int)j);
        var b = CssAlignment.Position(j) switch
        {
            CssJustifyItems.Stretch => JustifyItems.Stretch,
            CssJustifyItems.Start => JustifyItems.Start,
            CssJustifyItems.End => JustifyItems.End,
            CssJustifyItems.Center => JustifyItems.Center,
            CssJustifyItems.Left => JustifyItems.Left,
            CssJustifyItems.Right => JustifyItems.Right,
            CssJustifyItems.FlexStart => JustifyItems.FlexStart,
            CssJustifyItems.FlexEnd => JustifyItems.FlexEnd,
            CssJustifyItems.SelfStart => JustifyItems.SelfStart,
            CssJustifyItems.SelfEnd => JustifyItems.SelfEnd,
            CssJustifyItems.Baseline => JustifyItems.Baseline,
            CssJustifyItems.LastBaseline => JustifyItems.LastBaseline,
            // legacy（初始值）只对块容器有意义；网格中按 normal
            _ => JustifyItems.Normal,
        };
        return (JustifyItems)((byte)b | ov);
    }

    static JustifySelf MapJustifySelf(CssJustifySelf j)
    {
        byte ov = MapOverflowFlags((int)j);
        var b = CssAlignment.Position(j) switch
        {
            CssJustifySelf.Normal => JustifySelf.Normal,
            CssJustifySelf.Stretch => JustifySelf.Stretch,
            CssJustifySelf.Start => JustifySelf.Start,
            CssJustifySelf.End => JustifySelf.End,
            CssJustifySelf.Center => JustifySelf.Center,
            CssJustifySelf.Left => JustifySelf.Left,
            CssJustifySelf.Right => JustifySelf.Right,
            CssJustifySelf.FlexStart => JustifySelf.FlexStart,
            CssJustifySelf.FlexEnd => JustifySelf.FlexEnd,
            CssJustifySelf.SelfStart => JustifySelf.SelfStart,
            CssJustifySelf.SelfEnd => JustifySelf.SelfEnd,
            CssJustifySelf.Baseline => JustifySelf.Baseline,
            CssJustifySelf.LastBaseline => JustifySelf.LastBaseline,
            _ => JustifySelf.Auto,
        };
        return (JustifySelf)((byte)b | ov);
    }

    // ---------------- 网格值的转换（按计算值实例缓存：同一条规则的计算值实例在元素间共享） ----------------

    static readonly ConditionalWeakTable<CssGridTrackList, GridTrackList> s_trackLists = new();
    static readonly ConditionalWeakTable<CssGridTemplateAreas, GridAreas> s_areas = new();

    internal static GridTrackList? ToTrackList(CssGridTrackList v) => v.IsNone ? null : s_trackLists.GetValue(v, BuildTrackList);

    static GridTrackList BuildTrackList(CssGridTrackList v)
    {
        if (v.IsSubgrid) return BuildSubgridTrackList(v);
        var segments = new List<GridTrackRepeat>();
        var tracks = new List<GridTrackSize>();
        var names = new List<List<string>> { new() };

        void Flush()
        {
            if (tracks.Count > 0 || names[0].Count > 0)
                segments.Add(new GridTrackRepeat(GridRepeatKind.Count, 1, tracks.ToArray(), names.ConvertAll(n => (IReadOnlyList<string>)n.ToArray())));
            tracks.Clear();
            names.Clear();
            names.Add(new List<string>());
        }

        foreach (var c in v.Components)
        {
            switch (c.Kind)
            {
                case CssGridComponentKind.LineNames:
                    names[names.Count - 1].AddRange(c.Names);
                    break;
                case CssGridComponentKind.Track:
                    tracks.Add(ToTrackSize(c.Track));
                    names.Add(new List<string>());
                    break;
                default:
                {
                    Flush();
                    var rep = c.Repeat!;
                    var rTracks = new List<GridTrackSize>();
                    var rNames = new List<List<string>> { new() };
                    foreach (var rc in rep.Components)
                    {
                        if (rc.Kind == CssGridComponentKind.LineNames) rNames[rNames.Count - 1].AddRange(rc.Names);
                        else
                        {
                            rTracks.Add(ToTrackSize(rc.Track));
                            rNames.Add(new List<string>());
                        }
                    }
                    var kind = rep.Kind switch
                    {
                        CssGridRepeatKind.AutoFill => GridRepeatKind.AutoFill,
                        CssGridRepeatKind.AutoFit => GridRepeatKind.AutoFit,
                        _ => GridRepeatKind.Count,
                    };
                    segments.Add(new GridTrackRepeat(kind, rep.Count, rTracks, rNames.ConvertAll(n => (IReadOnlyList<string>)n.ToArray())));
                    break;
                }
            }
        }
        Flush();
        return new GridTrackList(segments);
    }

    static GridTrackList BuildSubgridTrackList(CssGridTrackList v)
    {
        if (v.Components.Count == 0) return GridTrackList.Subgrid;
        var groups = new List<GridSubgridLineNames>();
        var lines = new List<IReadOnlyList<string>>();

        void Flush()
        {
            if (lines.Count > 0)
            {
                groups.Add(new GridSubgridLineNames(GridRepeatKind.Count, 1, lines.ToArray()));
                lines.Clear();
            }
        }

        foreach (var c in v.Components)
        {
            if (c.Kind == CssGridComponentKind.LineNames)
                lines.Add(c.Names);
            else if (c.Kind == CssGridComponentKind.Repeat && c.Repeat is { } rep)
            {
                Flush();
                var rLines = new List<IReadOnlyList<string>>(rep.Components.Count);
                foreach (var rc in rep.Components)
                    if (rc.Kind == CssGridComponentKind.LineNames) rLines.Add(rc.Names);
                if (rLines.Count > 0)
                {
                    var kind = rep.Kind == CssGridRepeatKind.AutoFill ? GridRepeatKind.AutoFill : GridRepeatKind.Count;
                    groups.Add(new GridSubgridLineNames(kind, rep.Count, rLines));
                }
            }
        }
        Flush();
        return GridTrackList.CreateSubgrid(groups);
    }

    /// <summary><c>grid-auto-*</c>：只有一条 auto 轨道时为 null（引擎的默认值）。</summary>
    static GridTrackList? ToAutoTracks(CssGridTrackList v)
    {
        if (v.Components.Count == 1 && v.Components[0].Kind == CssGridComponentKind.Track && v.Components[0].Track.Equals(CssGridTrackSize.Auto)) return null;
        return ToTrackList(v);
    }

    static GridTrackSize ToTrackSize(CssGridTrackSize t) => t.Form switch
    {
        CssGridTrackForm.FitContent => GridTrackSize.FitContent(ToLength(t.Max.Length)),
        CssGridTrackForm.MinMax => GridTrackSize.MinMax(ToBreadth(t.Min), ToBreadth(t.Max)),
        _ => GridTrackSize.Of(ToBreadth(t.Min)),
    };

    static GridBreadth ToBreadth(CssGridBreadth b) => b.Kind switch
    {
        CssGridBreadthKind.Length => GridBreadth.Of(ToLength(b.Length)),
        CssGridBreadthKind.Flex => GridBreadth.Fr(b.Flex),
        CssGridBreadthKind.MinContent => GridBreadth.MinContent,
        CssGridBreadthKind.MaxContent => GridBreadth.MaxContent,
        _ => GridBreadth.Auto,
    };

    static GridAreas? ToAreas(CssGridTemplateAreas a) => a.IsNone ? null : s_areas.GetValue(a, BuildAreas);

    static GridAreas BuildAreas(CssGridTemplateAreas a)
    {
        var list = new GridArea[a.Areas.Count];
        for (int i = 0; i < list.Length; i++)
        {
            var x = a.Areas[i];
            list[i] = new GridArea(x.Name, x.RowStart, x.RowEnd, x.ColumnStart, x.ColumnEnd);
        }
        return new GridAreas(a.Rows, a.Columns, list);
    }

    static GridLine ToLine(CssGridLine l) => l.Kind switch
    {
        CssGridLineKind.Span => GridLine.Span(l.Integer, l.Name),
        CssGridLineKind.Line when l.Integer == 0 => GridLine.Named(l.Name!),
        CssGridLineKind.Line => GridLine.Line(l.Integer, l.Name),
        _ => GridLine.Auto,
    };

    static AlignContent MapAlignContent(CssAlignContent a)
    {
        byte ov = MapOverflowFlags((int)a);
        var b = CssAlignment.Position(a) switch
        {
            CssAlignContent.FlexStart => AlignContent.FlexStart,
            CssAlignContent.FlexEnd => AlignContent.FlexEnd,
            CssAlignContent.Start => AlignContent.Start,
            CssAlignContent.End => AlignContent.End,
            CssAlignContent.Center => AlignContent.Center,
            CssAlignContent.SpaceBetween => AlignContent.SpaceBetween,
            CssAlignContent.SpaceAround => AlignContent.SpaceAround,
            CssAlignContent.SpaceEvenly => AlignContent.SpaceEvenly,
            CssAlignContent.Stretch => AlignContent.Stretch,
            CssAlignContent.Baseline => AlignContent.Baseline,
            CssAlignContent.LastBaseline => AlignContent.LastBaseline,
            _ => AlignContent.Normal,
        };
        return (AlignContent)((byte)b | ov);
    }

    internal static LayoutLength ToLength(CssLength v)
    {
        if (v.IsFixed) return LayoutLength.Px(v.Length);
        if (v.Calc is null && v.Length == 0) return LayoutLength.Percent(v.Percentage);
        return LayoutLength.Of(new CssLayoutCalc(v));
    }

    static Dimension ToDimension(CssLength v)
    {
        if (v.IsFixed) return Dimension.Px(v.Length);
        if (v.Calc is null && v.Length == 0) return Dimension.Percent(v.Percentage);
        return Dimension.Of(new CssLayoutCalc(v));
    }

    internal static Dimension ToDimension(SizeValue v) => v.Kind switch
    {
        SizeKind.LengthPercentage => ToDimension(v.Value),
        SizeKind.CalcSize => Dimension.OfCalcSize(new CssLayoutCalcSize(v.CalcSize!)),
        SizeKind.MinContent => Dimension.MinContent,
        SizeKind.MaxContent => Dimension.MaxContent,
        SizeKind.FitContent => Dimension.FitContent,
        SizeKind.Content => Dimension.Content,
        _ => Dimension.Auto,
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    static LengthPercentageAuto ToAuto(SizeValue v)
    {
        if (v.Kind != SizeKind.LengthPercentage) return LengthPercentageAuto.Auto;
        var lp = v.Value;
        if (lp.IsFixed) return LengthPercentageAuto.Px(lp.Length);
        if (lp.Calc is null && lp.Length == 0) return LengthPercentageAuto.Percent(lp.Percentage);
        return LengthPercentageAuto.Of(new CssLayoutCalc(lp));
    }

    /// <summary>
    /// 两个计算样式的布局映射是否相同：只看布局相关的分组（Box、Position、Flex、Border 的宽度）。
    /// 分组按值比较：样式重算即使换了新实例，只要值没变（悬停 / 点击时大多数元素如此）就不必重新映射，
    /// 省掉每个元素的 <see cref="LayoutStyle"/> 分配。分组没有改动时级联按引用共享，值比较与引用比较同样快。
    /// </summary>
    public static bool LayoutGroupsSame(ComputedStyle a, ComputedStyle b) =>
        Equals(a.BoxGroup, b.BoxGroup) && Equals(a.PositionGroup, b.PositionGroup)
        && Equals(a.FlexGroup, b.FlexGroup) && BorderLayoutSame(a.BorderGroup, b.BorderGroup);

    /// <summary>仅比较影响布局的边框属性（宽与线型），忽略颜色与圆角，避免切主题或 border-color 过渡触发无谓的 LayoutStyle 重建。</summary>
    static bool BorderLayoutSame(BorderStyleGroup a, BorderStyleGroup b) =>
        ReferenceEquals(a, b)
        || (a.BorderTopWidth.Equals(b.BorderTopWidth) && a.BorderRightWidth.Equals(b.BorderRightWidth)
            && a.BorderBottomWidth.Equals(b.BorderBottomWidth) && a.BorderLeftWidth.Equals(b.BorderLeftWidth)
            && a.BorderTopStyle == b.BorderTopStyle && a.BorderRightStyle == b.BorderRightStyle
            && a.BorderBottomStyle == b.BorderBottomStyle && a.BorderLeftStyle == b.BorderLeftStyle);
}
