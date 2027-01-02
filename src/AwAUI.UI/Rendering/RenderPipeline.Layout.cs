using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.Text;

namespace AwAUI.UI;

public sealed partial class RenderPipeline
{
    readonly Stack<Element> _layoutStack = new();
    readonly Stack<LayoutNode> _layoutCountStack = new();
    readonly List<LayoutNode> _desiredChildren = new();
    readonly Stack<(Element Element, int Index, bool Pushed, int Range, int Group)> _inlineStack = new();

    int _lastLayoutNodeCount = -1;
    LayoutNode? _lastLayoutRoot;

    // SizeToContent：由 UIHost 按创建窗口时的 WindowOptions 配置；布局阶段先按内容测量，
    // 再用同一组约束求出目标客户区尺寸。只在非 Manual 的窗口上付出第二次布局测量的代价。
    SizeToContent _contentSizeMode = SizeToContent.Manual;
    double? _contentMinWidth, _contentMinHeight, _contentMaxWidth, _contentMaxHeight;
    Size _contentSizeTarget;
    bool _hasContentSizeTarget;

    internal void ConfigureContentSizing(SizeToContent mode,
        double? minWidth, double? minHeight, double? maxWidth, double? maxHeight)
    {
        _contentSizeMode = mode;
        _contentMinWidth = minWidth;
        _contentMinHeight = minHeight;
        _contentMaxWidth = maxWidth;
        _contentMaxHeight = maxHeight;
    }

    /// <summary>最近一次布局求出的 SizeToContent 目标客户区尺寸（已含窗口约束）；尚未测量时为 false。</summary>
    internal bool TryGetContentSizeTarget(out Size size)
    {
        size = _contentSizeTarget;
        return _hasContentSizeTarget;
    }

    /// <summary>
    /// 最近一次完整布局计算遍历的布局节点数（含生成的伪元素节点），供 DevTools 的 <c>Layout.layoutPass</c> 事件使用。
    /// 只在 <see cref="LayoutPass"/> 真正运行布局引擎时更新；缓存的帧保留上一次的值。
    /// <para>计数是惰性的：布局阶段只记录根节点，只有 DevTools 真正读取时才遍历计数，未启用 DevTools 的帧没有额外开销。</para>
    /// </summary>
    internal int LastLayoutNodeCount
    {
        get
        {
            if (_lastLayoutNodeCount < 0 && _lastLayoutRoot is { } root)
                _lastLayoutNodeCount = CountLayoutNodes(root);
            return _lastLayoutNodeCount < 0 ? 0 : _lastLayoutNodeCount;
        }
    }

    /// <summary>排版或视口改变时更新。单独移动滚动偏移量不会改变布局版本。</summary>
    internal long LayoutRevision { get; private set; }

    bool _committedLeafGeometry;

    /// <summary>
    /// 布局阶段：沿 Layout / Paint 脏路径同步布局树（结构、样式映射、段落），然后按需运行布局引擎、对齐像素并算出绝对几何。
    /// 返回重建的段落数。
    /// </summary>
    int LayoutPass(UIRoot root, out bool layoutRan, out bool geometryChanged)
    {
        _committedLeafGeometry = false;
        _unchangedTextInk = null;
        _textColorDamage?.Clear();
        var rootEl = root.RootElement;
        var rootBox = RenderBox.Get(rootEl);
        rootBox.Kind = BoxKind.Container;
        bool force = _forceParagraphRebuild;
        _forceParagraphRebuild = false;
        // 字体集合或缩放变化：共享的分析结果不再有效
        if (force) ClearSharedParagraphs();
        int paragraphs = 0;
        if (rootBox.Layout is null || force || ((rootEl.DirtyFlags | rootEl.DescendantDirtyFlags) & (ElementDirtyFlags.Layout | ElementDirtyFlags.Paint)) != 0)
            paragraphs = SyncLayoutTree(rootEl, force);
        _firstTextLayoutPass = false;

        layoutRan = false;
        geometryChanged = false;
        var node = rootBox.Layout!;
        bool localRoundRan = false;
        if (node.IsDirty || _viewportChanged)
        {
            try
            {
                _reflowed.Clear();
                if (_contentSizeMode != SizeToContent.Manual) MeasureContentSize(node);
                _layoutEngine.Compute(node, _viewport);
                LayoutEngine.RoundToPixels(node, _scale);
                // 原子行内盒的尺寸变化让匿名段落重新断行（不重建段落）：段落重绘，行内元素的边界重算
                if (_reflowed.Count > 0) OnParagraphsReflowed();
                _lastLayoutRoot = node;
                _lastLayoutNodeCount = -1;
                layoutRan = true;
            }
            catch (InsufficientExecutionStackException ex)
            {
                // 布局引擎在极深的树上抛出而不是让进程栈溢出：保留上一帧的几何，报告错误
                root.ReportDiagnostic(new UIDiagnostic("AW0001", DiagnosticSeverity.Error, "布局失败：" + ex.Message));
                // 对齐结果可能只更新了一部分，与绝对几何不再同步：下一次几何遍历退回全量
                _geometryStale = true;
            }
        }
        else if (node.SubtreeNeedsRound)
        {
            LayoutEngine.RoundToPixels(node, _scale);
            // 比例文字发生亚像素位移时，对齐后的边框可能完全不变，内容原点仍须同步。
            localRoundRan = node.GeometryDirty || _denseTextPaintSerial == _paintSerial;
        }
        if (layoutRan || localRoundRan || _viewportChanged)
        {
            UpdateGeometry(rootEl);
            LayoutRevision++;
            geometryChanged = true;
        }
        else if (_committedLeafGeometry)
        {
            _lastGeometryFullWalk = false;
            LayoutRevision++;
            geometryChanged = true;
        }
        _viewportChanged = false;
        // 滚动：「滚动到可见」与变化了的偏移（没有完整几何遍历时只平移滚动容器的子树）
        ApplyScrollGeometry(fullWalkDone: geometryChanged);
        // outside 列表标记：几何遍历没有访问到的列表项按其当前几何补放（RenderPipeline.Markers.cs）
        FixupMarkers();
        // 行内元素的边界：段落变了而几何遍历没有访问到它（RenderPipeline.Inline.cs）
        FlushInlineBounds();
        return paragraphs;
    }

    /// <summary>
    /// 在真正的视口布局之前测量内容并求出 SizeToContent 的目标客户区尺寸。根作为外边距盒测量；
    /// 宽度被窗口 min/max 钳制后，再用最终宽度补一次高度测量，使文本换行、百分比与宽高比按实际宽度求值。
    /// 测量与正式布局使用不同的缓存键；正式布局随后立即覆盖节点的位置与尺寸结果。
    /// </summary>
    void MeasureContentSize(LayoutNode node)
    {
        bool autoWidth = SizeToContentResolver.UsesContentWidth(_contentSizeMode);
        bool autoHeight = SizeToContentResolver.UsesContentHeight(_contentSizeMode);
        var widthSpace = autoWidth ? AvailableSpace.MaxContent : AvailableSpace.Definite(_viewport.Width);
        var heightSpace = autoHeight ? AvailableSpace.MaxContent : AvailableSpace.Definite(_viewport.Height);

        _layoutEngine.Compute(node, widthSpace, heightSpace);
        var measured = OuterSize(node);
        var target = ResolveContentTarget(measured);

        if (autoHeight)
        {
            // 第一次宽度测量是 max-content。若窗口约束改变了最终宽度，高度必须按这个宽度重新测量
            // （文本会换行；宽度没有自动跟随时已按当前视口宽度测量，不必重算）。
            float firstWidthBasis = autoWidth ? measured.Width : _viewport.Width;
            if (Math.Abs(target.Width - firstWidthBasis) > 0.001f)
            {
                _layoutEngine.Compute(node, AvailableSpace.Definite(target.Width), AvailableSpace.MaxContent);
                measured = OuterSize(node);
                target = ResolveContentTarget(measured);
            }
        }

        _contentSizeTarget = target;
        _hasContentSizeTarget = true;
    }

    Size ResolveContentTarget(Size measured) =>
        SizeToContentResolver.Resolve(_contentSizeMode, measured, _viewport,
            _contentMinWidth, _contentMinHeight, _contentMaxWidth, _contentMaxHeight);

    static Size OuterSize(LayoutNode node) => new(
        Math.Max(0, node.Width + node.Margin.Horizontal),
        Math.Max(0, node.Height + node.Margin.Vertical));

    void ClearSharedParagraphs()
    {
        _sharedParagraphs.Clear();
        _sharedParagraphsPrev.Clear();
        Array.Clear(_sharedParagraphSeen, 0, _sharedParagraphSeen.Length);
    }

    /// <summary>遍历布局节点树计数（显式栈，不受嵌套深度影响）。</summary>
    int CountLayoutNodes(LayoutNode root)
    {
        int count = 0;
        var stack = _layoutCountStack;
        stack.Clear();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            count++;
            for (int i = node.ChildCount - 1; i >= 0; i--) stack.Push(node.GetChild(i));
        }
        return count;
    }

    // 同一轮布局中已验证的整组纯文本。不能跨帧、跨布局回调或用于有阴影等外扩的行。
    Element? _unchangedTextInk;

    static bool PlainInkStyle(ComputedStyle s) => !MayBeLayered(s) && !ClipsOverflow(s)
        && s.BoxShadow.IsNone && s.OutlineStyle is CssLineStyle.None or CssLineStyle.Hidden
        && !BoxPainter.HasBorderImage(s);

    int SyncLayoutTree(Element rootEl, bool force)
    {
        int paragraphs = 0;
        // 同父、同计算样式的纯文本兄弟共享一次祖先装饰查找和样式映射，仅在本次遍历内有效。
        Element? paintParent = null;
        ComputedStyle? paintStyle = null;
        ComputedStyle? previousStyle = null;
        int stableRows = 0;
        bool sparseColor = false;
        ParagraphStyle? mapped = null;
        var stack = _layoutStack;
        stack.Clear();
        stack.Push(rootEl);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            var box = RenderBox.Get(e);
            var flags = e.DirtyFlags | e.DescendantDirtyFlags;
            bool created = false;
            if (box.Layout is null)
            {
                box.Layout = new LayoutNode { Owner = box };
                created = true;
            }
            var node = box.Layout;
            switch (box.Kind)
            {
                case BoxKind.Container:
                {
                    MapLayoutStyle(box, node);
                    if (box.AnimatedLeaf is { } leaf)
                        node.SetAnimatedSize(ref leaf.OwnedLayout, LayoutMapper.ToDimension(leaf.Values.Width), LayoutMapper.ToDimension(leaf.Values.Height));
                    bool structural = created || force || (e.DirtyFlags & ElementDirtyFlags.Layout) != 0;
                    // 表格：子文本在纯空白 / 非空白之间切换时重建匿名表格对象（RenderPipeline.TableCollapse.cs）
                    if (!structural && _tableLayout && TableWhitespaceChanged(e)) structural = true;
                    bool synced = structural;
                    if (_inlineFormatting && EstablishesInlineContext(box.Style))
                    {
                        // 行内格式化上下文的根：盒树子节点、匿名段落与自身的伪元素一起同步（RenderPipeline.Inline.cs）
                        synced = structural || box.Flow is null || InlineContentDirty(e);
                        if (synced && (e.ChildCount != 0 || node.ChildCount != 0 || _markers.Count != 0 || _generated.Count != 0
                            || box.Flow is { HasInlineContent: true } or { SplitPending: true } or { SplitElements.Count: > 0 }))
                            paragraphs += SyncInlineFlow(e, box, node, force);
                    }
                    else
                    {
                        if (structural) SyncChildren(e, node);
                        if (_generated.Count > 0 && structural)
                        {
                            var (before, after) = GetGenerated(e);
                            paragraphs += SyncGenerated(before, force) + SyncGenerated(after, force);
                        }
                    }
                    if (_markers.Count > 0)
                    {
                        if (synced) paragraphs += SyncMarker(e, force);
                        else if ((flags & ElementDirtyFlags.Layout) != 0 && GetMarker(e) is { Outside: true }) QueueMarkerFixup(e);
                    }
                    var ch = synced ? BoxChildrenOf(e) : DirtyBoxBranches(e);
                    for (int i = ch.Count - 1; i >= 0; i--)
                    {
                        var c = ch[i];
                        // 匿名段落已在 SyncInlineFlow 中重建
                        if (c is AnonymousBlockElement) continue;
                        if (force || c.Render?.Layout is null || ((c.DirtyFlags | c.DescendantDirtyFlags) & (ElementDirtyFlags.Layout | ElementDirtyFlags.Paint)) != 0)
                            stack.Push(c);
                    }
                    break;
                }
                case BoxKind.Replaced:
                {
                    if (created || force || box.Replaced is null || (e.DirtyFlags & ElementDirtyFlags.Layout) != 0
                        || (e is ReplacedElement re && re.NeedsSyncOnPaintOnly))
                        SyncReplaced(box, node, created || force);
                    break;
                }
                case BoxKind.Paragraph:
                case BoxKind.AnonymousText:
                {
                    if (box.Kind == BoxKind.Paragraph) MapLayoutStyle(box, node);
                    else if (!ReferenceEquals(node.Style, LayoutMapper.AnonymousText)) node.Style = LayoutMapper.AnonymousText;
                    bool layoutChange = created || force || (flags & ElementDirtyFlags.Layout) != 0;
                    if (box.Paragraph is null || layoutChange || (flags & ElementDirtyFlags.Paint) != 0)
                    {
                        paragraphs++;
                        float dirtyTop = 0;
                        _textTailDamage?.Remove(box);
                        if (!layoutChange && box.Kind == BoxKind.Paragraph && box.Style is { IsAnimatedSample: false } style
                            && box.Paragraph is { HasRareState: false, IsEmpty: false, FixedInlineSize: false, Layout.IsShared: false } plain
                            && plain.LastBuiltStyle is not null && !ReferenceEquals(plain.LastBuiltStyle, style)
                            && e is TextElement label && e.Children.Count == 0 && label.Content is { Length: > 0 } content
                            && _markers.Count == 0 && _generated.Count == 0 && _paragraphBuilder is { } builder)
                        {
                            if (!ReferenceEquals(paintParent, e.Parent) || !ReferenceEquals(paintStyle, style))
                            {
                                paintParent = e.Parent;
                                paintStyle = style;
                                previousStyle = plain.LastBuiltStyle;
                                bool sparse = paintParent?.DirtyBranches is { } dirty && dirty.Count < paintParent.ChildCount;
                                stableRows = !sparse && _firstTextLayoutPass && paintParent is { ChildCount: >= 64 }
                                    && PlainInkStyle(previousStyle) && PlainInkStyle(style) ? 0 : -1;
                                var ts = _textStyles.Get(style, 1f, DecorationInfo.Propagated(e));
                                sparseColor = sparse && _firstTextLayoutPass && !_damageAll && !SuppressDamageTracking && !_effectsSeen
                                    && ts.Decoration == TextDecorationLine.None && CanLimitColorDamage(previousStyle, style);
                                mapped = _textStyles.GetParagraphStyle(style, ts, singleLine: false);
                            }
                            builder.Reset(mapped!);
                            builder.AddText(content);
                            var previousLayout = plain.Layout;
                            Rect glyphs = default;
                            bool narrow = sparseColor && ReferenceEquals(previousStyle, plain.LastBuiltStyle) && box.HasBox
                                && !box.HasEffects && !e.HasVisualSlotOrOverride && flags == ElementDirtyFlags.Paint
                                && previousLayout.TryGetRecolorBounds(content, out glyphs);
                            plain.Layout = builder.BuildOrUpdateInPlace(previousLayout);
                            if (narrow && ReferenceEquals(plain.Layout, previousLayout))
                                (_textColorDamage ??= new())[box] = glyphs;
                            if (stableRows >= 0)
                            {
                                if (!ReferenceEquals(previousStyle, plain.LastBuiltStyle) || !ReferenceEquals(plain.Layout, previousLayout)
                                    || plain.MaxFontSize != style.FontSize || !box.HasBox || box.HasEffects || e.HasVisualSlotOrOverride)
                                    stableRows = -1;
                                else
                                {
                                    // 首行沿祖先链失效，后续同级叶子只更新自身；屏外行也不能保留旧缓存。
                                    if (stableRows == 0) InvalidateCache(box);
                                    else box.DirtySerial = _paintSerial;
                                    if (++stableRows == paintParent!.ChildCount) _unchangedTextInk = paintParent;
                                }
                            }
                            plain.LastBuiltStyle = style;
                            plain.MaxFontSize = style.FontSize;
                            break;
                        }
                        // 极速直通路径：样式与结构均未变、无标记/伪元素/子节点的纯文本元素内容原地更新，
                        // 直接跳过 DecorationInfo.Propagated 祖先遍历、文本样式映射与 ParagraphBuilder 借还。
                        if (!created && !force && box.Kind == BoxKind.Paragraph
                            && box.Paragraph is { HasRareState: false, FixedInlineSize: false, IsEmpty: false } fastPara
                            && ReferenceEquals(fastPara.LastBuiltStyle, box.Style)
                            && e is TextElement fastTe && fastTe.Children.Count == 0
                            && fastTe.ContentSpan is { Length: > 0 } fastSpan
                            && _markers.Count == 0 && _generated.Count == 0
                            && ((fastSpan.Length >= 256 && fastTe.Content is { } text
                                && fastPara.Layout.TryUpdateTextTail(text, out dirtyTop))
                                || fastPara.Layout.TryUpdateTextOnlyFastAscii(fastSpan)))
                        {
                            if (dirtyTop > 0 && _firstTextLayoutPass && box.HasBox && !SuppressDamageTracking)
                                (_textTailDamage ??= new())[box] = dirtyTop;
                            bool sizeContained = box.HasBox && box.Style is { } cs
                                && (cs.Contain & (CssContain.Layout | CssContain.Size)) == (CssContain.Layout | CssContain.Size);
                            if (sizeContained)
                            {
                                fastPara.Layout.Layout(box.ContentWidth + TextParagraph.WidthSlack);
                            }
                            else if (layoutChange
                                && (!_tableLayout || e.Parent?.Render?.Style?.EmptyCells != CssEmptyCells.Hide)
                                && !_layoutEngine.TryKeepCleanLeaf(node)
                                && (!ReferenceEquals(node.Parent, e.Parent?.Render?.Layout)
                                    || !_layoutEngine.TryRelayoutCleanParent(node)))
                            {
                                node.MarkDirty();
                            }
                            break;
                        }

                        // 字体变化（force）时整形结果失效，不能复用旧布局；其余情况由 ParagraphBuilder 判断能否只换颜色
                        var tl = BuildParagraph(box, force ? null : box.Paragraph?.Layout, out bool empty, out float maxFont);
                        bool fixedSize = e is InputElement && box.Style?.FieldSizing != CssFieldSizing.Content;
                        bool isNewParagraph = box.Paragraph is null;
                        bool wasEmpty = isNewParagraph ? empty : box.Paragraph!.IsEmpty;
                        bool fixedChanged = !isNewParagraph && box.Paragraph!.FixedInlineSize != fixedSize;
                        bool hadInlineMeta = !isNewParagraph && (box.Paragraph!.Ranges is not null
                            || box.Paragraph.Decorations is not null || box.Paragraph.Effects is not null);
                        if (isNewParagraph)
                        {
                            box.Paragraph = new TextParagraph(tl, empty)
                            {
                                MaxFontSize = maxFont,
                                FixedInlineSize = fixedSize,
                                LastBuiltStyle = box.Style,
                            };
                            node.Measure = box.Paragraph;
                        }
                        else
                        {
                            box.Paragraph!.Layout = tl;
                            if (wasEmpty != empty) layoutChange = true;
                            box.Paragraph.IsEmpty = empty;
                            box.Paragraph.MaxFontSize = maxFont;
                            box.Paragraph.FixedInlineSize = fixedSize;
                            box.Paragraph.LastBuiltStyle = box.Style;
                        }
                        // 元素区间表（开启行内格式化时，见 BuildParagraph）
                        if (_inlineFormatting && e is not InputElement) UpdateRanges(box, layoutChange);
                        else
                        {
                            box.Paragraph.Ranges = null;
                            box.Paragraph.Decorations = null;
                            box.Paragraph.Effects = null;
                            box.Paragraph.SetPercentEdges(float.NaN);
                        }
                        if (!isNewParagraph && (layoutChange || fixedChanged))
                        {
                            var para = box.Paragraph;
                            var ch = e.Children;
                            bool simpleChildren = ch.Count == 0 || (ch.Count == 1 && ch[0].IsTextNode);
                            bool canPrune = !created && !force && !fixedChanged && wasEmpty == empty
                                && simpleChildren && e is not AnonymousBlockElement
                                && !hadInlineMeta && para.Atomics is null && para.FirstLine is null && !para.HasPercentEdges
                                && para.Ranges is null && para.Decorations is null && para.Effects is null
                                && (_markers.Count == 0 || GetMarker(e) is null)
                                && (!_tableLayout || e.Parent?.Render?.Style?.EmptyCells != CssEmptyCells.Hide);
                            bool sizeContained = !created && !force && !fixedChanged && box.HasBox && box.Style is { } cs
                                && (cs.Contain & (CssContain.Layout | CssContain.Size)) == (CssContain.Layout | CssContain.Size);
                            if (sizeContained)
                            {
                                para.Layout.Layout(box.ContentWidth);
                            }
                            else if (!canPrune
                                || (!_layoutEngine.TryKeepCleanLeaf(node)
                                    && (!ReferenceEquals(node.Parent, e.Parent?.Render?.Layout)
                                        || !_layoutEngine.TryRelayoutCleanParent(node))))
                            {
                                node.MarkDirty();
                            }
                        }
                    }
                    // 段落本身是列表项（display: list-item 的 text / span）：inside 标记已并入段落，outside 标记单独排版
                    if (_markers.Count > 0 && box.Kind == BoxKind.Paragraph && (created || force || (flags & (ElementDirtyFlags.Layout | ElementDirtyFlags.Paint)) != 0))
                        paragraphs += SyncMarker(e, force);
                    break;
                }
            }
            e.ClearDirty(ElementDirtyFlags.Layout);
        }
        // 段落构建缓冲（行内格式化的区间表、装饰表等）不跨帧引用元素
        ReleaseSegmentScratch();
        return paragraphs;
    }

    /// <summary>
    /// 替换元素：取得（或更新）内容，把固有尺寸作为测量结果、使用的宽高比（CSS <c>aspect-ratio</c> 与固有宽高比合成，
    /// 见 <see cref="ReplacedMeasure"/>）作为 <see cref="LayoutStyle.AspectRatio"/>。
    /// </summary>
    void SyncReplaced(RenderBox box, LayoutNode node, bool force)
    {
        var e = (ReplacedElement)box.Element;
        var content = e.GetContent(this);
        if (!ReferenceEquals(box.Replaced, content))
        {
            box.Replaced = content;
            force = true;
        }
        var measure = e.GetLayoutMeasure(this);
        if (!ReferenceEquals(node.Measure, measure))
        {
            node.Measure = measure;
            force = true;
        }
        bool sizeChanged = e.UpdateMeasure(this, content, box.Style);
        if (sizeChanged || force) box.LayoutStyleDirty = true;
        MapLayoutStyle(box, node);
        if (sizeChanged || force) node.MarkDirty();
    }

    /// <summary>
    /// 布局样式的共享表：<see cref="LayoutMapper.Map"/> 只取决于计算样式与（缩放、表格布局、行内格式化）三个参数，结果是不可变记录；
    /// 样式引擎在样式相同的元素之间共享计算样式实例，所以按计算样式的引用复用映射结果。原来每个盒各映射一份（约 0.5 KB），
    /// 列表的成千上万行几乎全部重复。两路组相联（按对象哈希分组，每组按最近使用排序），冲突只会少一次共享，不影响结果。
    /// </summary>
    readonly SharedLayoutStyle[] _sharedLayoutStyles = new SharedLayoutStyle[2 * SharedLayoutStyleSets];

    const int SharedLayoutStyleSets = 512;

    struct SharedLayoutStyle
    {
        public ComputedStyle? Source;
        public float Scale;
        public bool Tables, InlineFormatting;
        public LayoutStyle Mapped;
    }

    bool Matches(in SharedLayoutStyle e, ComputedStyle s) =>
        e.Source is { } src && e.Scale == _scale && e.Tables == _tableLayout && e.InlineFormatting == _inlineFormatting
        && (ReferenceEquals(src, s) || (ReferenceEquals(src.BoxGroup, s.BoxGroup)
            && ReferenceEquals(src.PositionGroup, s.PositionGroup)
            && ReferenceEquals(src.FlexGroup, s.FlexGroup)
            && ReferenceEquals(src.BorderGroup, s.BorderGroup)
            && src.Direction == s.Direction
            && (!e.Tables || s.Display is not (CssDisplay.Table or CssDisplay.InlineTable or CssDisplay.TableRowGroup
                or CssDisplay.TableHeaderGroup or CssDisplay.TableFooterGroup or CssDisplay.TableRow or CssDisplay.TableCell
                or CssDisplay.TableColumn or CssDisplay.TableColumnGroup or CssDisplay.TableCaption))));

    LayoutStyle MapShared(ComputedStyle s)
    {
        if (s.IsAnimatedSample)
            return LayoutMapper.Map(s, _scale, _tableLayout, _inlineFormatting);
        // 按 4 个布局分组对象引用求哈希：仅绘制属性（color/background/font/opacity）不同的 ComputedStyle 共享同一 LayoutStyle 实例
        int hash = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.BoxGroup)
            ^ (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.PositionGroup) * 31)
            ^ (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.FlexGroup) * 131)
            ^ (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.BorderGroup) * 523);
        int set = 2 * (hash & (SharedLayoutStyleSets - 1));
        var table = _sharedLayoutStyles;
        ref var first = ref table[set];
        if (Matches(first, s)) return first.Mapped;
        ref var second = ref table[set + 1];
        var hit = second;
        if (!Matches(hit, s))
            hit = new SharedLayoutStyle { Source = s, Scale = _scale, Tables = _tableLayout, InlineFormatting = _inlineFormatting, Mapped = LayoutMapper.Map(s, _scale, _tableLayout, _inlineFormatting) };
        // 命中的（或新映射的）放到第一路，原来第一路的退到第二路
        second = first;
        first = hit;
        return hit.Mapped;
    }

    // 在宽度叶子仍热时提交几何；不改变父级滚动范围，无须仅为这一项重走祖先链。
    bool TryCommitLeafGeometry(RenderBox box, LayoutNode node)
    {
        var e = box.Element;
        if (_viewportChanged || _geometryStale || ForceFullGeometryWalk || !box.HasBox || e.ChildCount != 0
            || _markers.Count != 0 || _generated.Count != 0 || box.Flow is { HasInlineContent: true } || e._scroll is not null
            || ScrollAxes(e) != 0 || !LayoutEngine.TryCommitBlockWidth(node, _scale)) return false;
        var old = box.Border;
        var abs = new Rect(old.X, old.Y, node.SnappedBorderBox.Width, old.Height);
        e.BoundingRect = box.Border = abs;
        box.ContentWidth = node.Width;
        box.Geometry = LocalGeometry(abs, node, node.ContentBox, false);
        OnGeometryChanged(box, self: true);
        _committedLeafGeometry = true;
        return true;
    }

    void MapLayoutStyle(RenderBox box, LayoutNode node)
    {
        var s = box.Style;
        if (s is null) return;
        bool scaleSame = box.MappedScale == _scale;
        if (ReferenceEquals(box.MappedStyle, s) && !box.LayoutStyleDirty && scaleSame) return;
        if (box.WidthDelta && box.LayoutStyleDirty && scaleSame && node.ChildCount == 0 && node.Measure is null
            && !node.IsDirty && node.Parent is not null && ReferenceEquals(node.Parent, box.Element.Parent?.Render?.Layout)
            && box.Kind == BoxKind.Container && s.Position == CssPosition.Static && s.Display == CssDisplay.Block
            && ScrollAxes(box.Element) == 0
            && ReferenceEquals(node.Style, box.OwnedDynamicLayoutStyle))
        {
            var current = node.Style;
            if (node.SetDynamicBox(ref box.OwnedDynamicLayoutStyle, LayoutMapper.ToDimension(s.Width), current.Height,
                current.MinWidth, current.MinHeight, current.MaxWidth, current.MaxHeight, current.Inset, markDirty: false)
                && !TryCommitLeafGeometry(box, node) && !_layoutEngine.TryRelayoutCleanParent(node)) node.MarkDirty();
        }
        else if (box.MappedStyle is null || box.LayoutStyleDirty || !scaleSame || !LayoutMapper.LayoutGroupsSame(box.MappedStyle, s)
            || (!ReferenceEquals(box.MappedStyle.BehaviorGroup, s.BehaviorGroup) && GutterStale(box.Element, box)))
        {
            if (box.MappedStyle is { } prevStyle && scaleSame && box.Kind == BoxKind.Container
                && box.Element.IsDynamicInlineStyle && !box.Element.HasStyleOverrides
                && !(_tableLayout && IsTablePartDisplay(s.Display))
                && LayoutMapper.OnlyBoxSizeOrInsetChanged(prevStyle, s))
            {
                LayoutMapper.MapBoxSizeAndInset(s, out var w, out var h, out var minW, out var minH, out var maxW, out var maxH, out var inset);
                bool canLeafFast = node.ChildCount == 0 && node.Measure is null
                    && !node.IsDirty && node.Parent is not null && ReferenceEquals(node.Parent, box.Element.Parent?.Render?.Layout);
                if (canLeafFast && s.Position == CssPosition.Absolute)
                {
                    if (node.SetDynamicBox(ref box.OwnedDynamicLayoutStyle, w, h, minW, minH, maxW, maxH, inset, markDirty: false))
                    {
                        bool parentClips = box.Element.Parent?.Render?.Style is { OverflowX: CssOverflow.Hidden, OverflowY: CssOverflow.Hidden };
                        if (!_layoutEngine.TryRelayoutCleanAbsoluteLeaf(node, parentClipsOverflow: parentClips))
                            node.MarkDirty();
                    }
                }
                else if (canLeafFast && s.Position is CssPosition.Static or CssPosition.Relative)
                {
                    if (node.SetDynamicBox(ref box.OwnedDynamicLayoutStyle, w, h, minW, minH, maxW, maxH, inset, markDirty: false))
                    {
                        bool parentClips = box.Element.Parent?.Render?.Style is { OverflowX: CssOverflow.Hidden, OverflowY: CssOverflow.Hidden };
                        if (!TryCommitLeafGeometry(box, node) && !_layoutEngine.TryRelayoutCleanParent(node, parentClipsOverflow: parentClips))
                            node.MarkDirty();
                    }
                }
                else
                {
                    node.SetDynamicBox(ref box.OwnedDynamicLayoutStyle, w, h, minW, minH, maxW, maxH, inset, markDirty: true);
                }
            }
            else
            {
                // 绝对定位的像素变体不占用共享表，虚拟行卸载后即可释放。
                var mapped = s.Position == CssPosition.Absolute && box.Element.InlineStyle is { } text
                    && box.Element.TryGetCachedDynamicInlineStyle(text, out var dyn) && dyn is { IsOffsetVariant: true }
                    ? LayoutMapper.Map(s, _scale, _tableLayout, _inlineFormatting) : MapShared(s);
                // 经典滚动条占据的槽（RenderPipeline.Gutter.cs）
                if (box.Kind == BoxKind.Container) mapped = ApplyGutter(box.Element, box, s, mapped);
                // 表格：colspan / rowspan 表现提示、外层属性移到包装盒（RenderPipeline.Tables.cs）
                if (_tableLayout) mapped = MapTableParts(box, mapped);
                // 替换元素：标记 IsReplaced（块级的 auto 宽度是固有宽度、不撑满包含块，CSS 2.1 §10.3.4；绝对定位不拉伸；
                // 网格 normal 对齐按 start），宽高比用测量合成的使用值
                if (box.Kind == BoxKind.Replaced && box.Element is ReplacedElement re && re.UseReplacedLayout)
                    mapped = LayoutMapper.ForReplaced(mapped, re.Measure.AspectRatio);
                node.Style = mapped;
            }
        }
        box.MappedStyle = s;
        box.MappedScale = _scale;
        box.LayoutStyleDirty = false;
    }

    /// <summary>
    /// 不建立行内格式化上下文的容器（开关关闭时的所有容器；开启时的 flex / grid / contents / 表格结构盒）：子元素按元素类型决定
    /// 各自在布局树中的角色，并把布局子节点列表与元素子节点对齐（只在列表真的不同时修改）。
    /// 开启行内格式化时 <c>span</c> 不再按标签特判（行内格式化上下文的根见 <see cref="SyncInlineFlow"/>）。
    /// </summary>
    void SyncChildren(Element e, LayoutNode node)
    {
        var desired = _desiredChildren;
        desired.Clear();
        // 原来是行内格式化上下文的根（display 变了或开关关闭）：匿名段落不再存在
        if (e.Render?.Flow is not null) DropFlow(e.Render);
        // ::before / ::after 是第一个 / 最后一个布局子节点；单独成行的 inside ::marker 在 ::before 之前
        var (before, after) = GetGenerated(e);
        if (_markers.Count > 0) SyncMarkerChild(e, before, desired);
        AddGeneratedNode(before, desired);
        bool spanIsParagraph = !_inlineFormatting;
        var ch = e.Children;
        for (int i = 0; i < ch.Count; i++)
        {
            var c = ch[i];
            var cb = RenderBox.Get(c);
            cb.Kind = c.IsTextNode ? BoxKind.AnonymousText
                : c is TextElement or InputElement || (spanIsParagraph && string.Equals(c.Tag, "span", StringComparison.Ordinal)) ? BoxKind.Paragraph
                : c is ReplacedElement ? BoxKind.Replaced
                : BoxKind.Container;
            cb.FlowRole = 0;
            cb.Layout ??= new LayoutNode { Owner = cb };
            desired.Add(cb.Layout);
        }
        AddGeneratedNode(after, desired);
        // 表格：包装盒、匿名表格对象、丢弃表格内的空白（RenderPipeline.Tables.cs）
        if (_tableLayout) FixupTableChildren(e, desired);
        ApplyDesiredChildren(node, desired);
    }

    static void AddGeneratedNode(GeneratedContentElement? g, List<LayoutNode> desired)
    {
        if (g is null) return;
        var gb = RenderBox.Get(g);
        if (gb.Style is null) return;
        gb.Layout ??= new LayoutNode { Owner = gb };
        desired.Add(gb.Layout);
    }

    // ------------------------------------------------------------ 段落

    TextLayout BuildParagraph(RenderBox box, TextLayout? previous, out bool empty, out float maxFontSize)
    {
        var e = box.Element;
        var style = (box.Kind == BoxKind.AnonymousText ? e.Parent?.Render?.Style : box.Style) ?? box.Style ?? ComputedStyle.Initial;
        // 文本装饰从祖先传播（匿名文本的样式就是父元素的样式，从父元素起算）
        _paragraphDecoration = DecorationInfo.Propagated(box.Kind == BoxKind.AnonymousText ? e.Parent : e);
        var ts = _textStyles.Get(style, 1f, _paragraphDecoration);
        _paragraphDecoration = DecorationInfo.Combine(DecorationInfo.Of(style), _paragraphDecoration);
        _inlineDecorations.Clear();
        _inlineShifts.Clear();
        var ps = _textStyles.GetParagraphStyle(style, ts, singleLine: e is InputElement { IsMultiline: false });
        // 构建器逐段复用（借出时置空：中途异常或重入时另建一个）
        var builder = _paragraphBuilder;
        _paragraphBuilder = null;
        if (builder is null) builder = TextEngine.CreateParagraphBuilder(ps);
        else builder.Reset(ps);
        _maxFontSize = style.FontSize;
        // 元素区间表是共用的缓冲：裸文本与伪元素段落没有区间，不能带着上一个段落（例如刚同步的匿名段落）的区间
        _segRanges.Clear();
        // 行内盒装饰表同理；text 段落是行内格式化上下文的根，百分比间距相对它自己的内容盒宽度（第 2 期）
        BeginDecorations(PercentBasisOf(box));
        _decorateInline = false;
        // 段落只由这一段文字构成时（没有标记、伪元素与行内子元素），按（原文, 段落样式）在段落之间共享分析结果，见 BuildShared
        string? plainText = null;
        switch (e)
        {
            case TextNodeElement t:
                // 列表项的 inside 标记以第一个裸文本为承载段落
                if (_markers.Count > 0) AddGeneratedInline(InlineMarkerFor(t.Parent, t), builder);
                builder.AddText(t.Text);
                plainText = t.Text;
                break;
            case InputElement input:
                AddInputText(input, style, ts, builder);
                break;
            case GeneratedContentElement g:
                if (_markers.Count > 0 && g.Kind == Css.Selectors.PseudoElementKind.Before) AddGeneratedInline(InlineMarkerFor(g.Originating, g), builder);
                // 标记自己的段落（outside，或单独成行的 inside）：list-style-image 可用时是图像的占位
                if (!TryAddMarkerImage(g, builder)) builder.AddText(g.Text);
                break;
            default:
            {
                if (_markers.Count > 0)
                {
                    // 段落自身是列表项：inside 标记在段落开头；或者段落是列表项的第一个行内内容
                    if (GetMarker(e) is { Outside: false } own)
                    {
                        if (!ReferenceEquals(own.Host, e))
                        {
                            own.Host = e;
                            HideMarkerBox(own);
                        }
                        AddGeneratedInline(own, builder);
                    }
                    else AddGeneratedInline(InlineMarkerFor(e.Parent, e), builder);
                }
                var (before, after) = GetGenerated(e);
                // 开启行内格式化时记录元素区间表（供命中测试与几何查询；由调用方经 UpdateRanges 换上）与行内盒（第 2 期）
                _recordRanges = _decorateInline = _inlineFormatting && e is not InputElement;
                AddGeneratedInline(before, builder, 0);
                if (e is TextElement te && te.Content is { Length: > 0 } content)
                {
                    builder.AddText(content);
                    plainText = content;
                }
                _segRanges.Clear();
                AddInlineChildren(e, builder);
                _recordRanges = false;
                AddGeneratedInline(after, builder, 0);
                _decorateInline = false;
                break;
            }
        }
        empty = builder.Length == 0;
        maxFontSize = _maxFontSize;
        // 构建器中只有这段文字（长度相同、没有占位与行内盒；其余条件由 ParagraphBuilder.Build 的等价比较逐项核对）
        var tl = previous is null && plainText is { Length: > 0 and <= MaxSharedParagraphLength } && builder.Length == plainText.Length
                 && builder.PlaceholderCount == 0 && builder.InlineBoxCount == 0
            ? BuildShared(builder, plainText, ps)
            : (previous is not null && !previous.IsShared && e is not InputElement && box.Paragraph is { HasRareState: false }
                ? builder.BuildOrUpdateInPlace(previous)
                : builder.Build(previous));
        _paragraphBuilder = builder;
        return tl;
    }

    /// <summary>逐段复用的段落构建器（<see cref="ParagraphBuilder.Reset"/>）。</summary>
    ParagraphBuilder? _paragraphBuilder;

    // ------------------------------------------------------------ 段落共享

    /// <summary>参与共享的段落文字的最大长度：长段落很少重复，比较与哈希也更贵。</summary>
    const int MaxSharedParagraphLength = 256;

    /// <summary>共享表的最大条目数（双代轮转，每代最多保留一半，热项命中自动晋升，避免满载时全量清空抖动）。</summary>
    const int MaxSharedParagraphs = 512;
    const int SharedParagraphGenCapacity = MaxSharedParagraphs / 2;

    /// <summary>
    /// 段落共享表：（原文, 段落样式）→ 作为模板的布局。同一原文、同一段落样式（<see cref="TextStyleMapper.GetParagraphStyle"/> 共享实例）的
    /// 新段落把模板作为 <see cref="ParagraphBuilder.Build(TextLayout)"/> 的上一次布局：等价比较通过时得到共享分段、双向分析、
    /// 字体回退与整形结果的新布局（各自断行），只分配布局对象本身。列表中每行都有的按钮文字、标签等因此只分析一次。
    /// 字体集合变化（<see cref="InvalidateTextLayout"/> 强制重建段落）时清空。
    /// </summary>
    Dictionary<SharedParagraphKey, TextLayout> _sharedParagraphs = new();
    Dictionary<SharedParagraphKey, TextLayout> _sharedParagraphsPrev = new();

    /// <summary>
    /// 见过一次的（原文, 段落样式）的哈希（直接映射）：第二次出现才登记模板，只出现一次的文字（序号、各行不同的名称）不占共享表。
    /// </summary>
    readonly int[] _sharedParagraphSeen = new int[2048];

    TextLayout BuildShared(ParagraphBuilder builder, string text, ParagraphStyle ps)
    {
        var key = new SharedParagraphKey(text, ps);
        if (_sharedParagraphs.TryGetValue(key, out var template))
        {
            template.MarkShared();
            var shared = builder.Build(template);
            shared.MarkShared();
            return shared;
        }
        if (_sharedParagraphsPrev.TryGetValue(key, out template))
        {
            if (_sharedParagraphs.Count >= SharedParagraphGenCapacity) RotateSharedParagraphs();
            _sharedParagraphs[key] = template;
            template.MarkShared();
            var shared = builder.Build(template);
            shared.MarkShared();
            return shared;
        }
        var tl = builder.Build(null);
        ref int seen = ref _sharedParagraphSeen[key.Hash & (_sharedParagraphSeen.Length - 1)];
        int tag = key.Hash | 1;
        if (seen != tag)
        {
            seen = tag;
            return tl;
        }
        if (_sharedParagraphs.Count >= SharedParagraphGenCapacity) RotateSharedParagraphs();
        tl.MarkShared();
        _sharedParagraphs[key] = tl;
        return tl;
    }

    void RotateSharedParagraphs()
    {
        _sharedParagraphsPrev.Clear();
        (_sharedParagraphs, _sharedParagraphsPrev) = (_sharedParagraphsPrev, _sharedParagraphs);
    }

    readonly struct SharedParagraphKey : IEquatable<SharedParagraphKey>
    {
        public SharedParagraphKey(string text, ParagraphStyle style)
        {
            Text = text;
            Style = style;
            Hash = HashCodeCompat.Combine(StringComparer.Ordinal.GetHashCode(text), System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(style));
        }

        public readonly string Text;
        public readonly ParagraphStyle Style;
        public readonly int Hash;

        public bool Equals(SharedParagraphKey o) => Hash == o.Hash && ReferenceEquals(Style, o.Style) && string.Equals(Text, o.Text, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is SharedParagraphKey k && Equals(k);
        public override int GetHashCode() => Hash;
    }

    float _maxFontSize;

    /// <summary>当前段落的基础装饰（段落元素自身的与祖先传播来的）；行内元素在此之上叠加自己的装饰。</summary>
    DecorationInfo _paragraphDecoration;
    readonly Stack<DecorationInfo> _inlineDecorations = new();
    readonly Stack<float> _inlineShifts = new();

    /// <summary>AddInlineChildren 是否把各后代的区间记录到 <see cref="_segRanges"/>（开启行内格式化时的 text 段落）。</summary>
    bool _recordRanges;

    /// <summary>把段落元素的后代（文本节点与 span 等行内元素）按树序追加到段落；元素的计算样式压栈。显式栈，不受嵌套深度影响。</summary>
    void AddInlineChildren(Element paragraph, ParagraphBuilder builder)
    {
        var stack = _inlineStack;
        stack.Clear();
        stack.Push((paragraph, 0, false, -1, -1));
        var decos = _inlineDecorations;
        decos.Clear();
        decos.Push(_paragraphDecoration);
        var shifts = _inlineShifts;
        shifts.Clear();
        shifts.Push(0);
        while (stack.Count > 0)
        {
            var (el, index, pushed, range, group) = stack.Pop();
            var ch = el.Children;
            if (index >= ch.Count)
            {
                // 行内元素的 ::after（段落元素自身的由调用方加入）
                if (!ReferenceEquals(el, paragraph) && _generated.Count > 0) AddGeneratedInline(GetGenerated(el).After, builder, stack.Count);
                if (range >= 0)
                {
                    var r = _segRanges[range];
                    _segRanges[range] = r.WithEnd(builder.Length, false);
                }
                if (group >= 0) EndInlineGroup(group, builder.Length);
                if (pushed)
                {
                    builder.Pop();
                    decos.Pop();
                    shifts.Pop();
                }
                continue;
            }
            stack.Push((el, index + 1, pushed, range, group));
            var c = ch[index];
            var cb = RenderBox.Get(c);
            cb.Kind = BoxKind.Inline;
            cb.HasBox = false;
            c.ClearDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
            if (c is TextNodeElement t)
            {
                int start = builder.Length;
                if (t.Text.Length > 0) builder.AddText(t.Text);
                if (_recordRanges) _segRanges.Add(new InlineRange(c, start, builder.Length, stack.Count, false));
                continue;
            }
            var cs = cb.Style;
            if (cs is not null && cs.Display == CssDisplay.None) continue;
            bool push = cs is not null;
            int deco = -1;
            if (push)
            {
                var outer = decos.Peek();
                // vertical-align（sub / super / 长度）：基线偏移随嵌套累加
                float shift = shifts.Peek() + TextStyleMapper.BaselineShiftOf(cs!, el.Render?.Style);
                var ts = _textStyles.Get(cs!, 1f, outer, shift);
                // 开启行内格式化时是行内盒：起止间距参与断行，背景 / 边框按片段绘制（RenderPipeline.InlineDecorations.cs）
                if (_recordRanges) deco = PushInlineBox(builder, c, c, cs!, ts, stack.Count, openStart: false);
                else builder.PushStyle(ts);
                decos.Push(DecorationInfo.Combine(DecorationInfo.Of(cs!), outer));
                shifts.Push(shift);
                if (cs!.FontSize > _maxFontSize) _maxFontSize = cs.FontSize;
            }
            int childRange = -1, childGroup = -1;
            if (_recordRanges)
            {
                childRange = _segRanges.Count;
                _segRanges.Add(new InlineRange(c, builder.Length, builder.Length, stack.Count, false, deco));
                // opacity / filter / mix-blend-mode：元素与其内容成组绘制（第 3 期）
                if (push && IsInlineEffect(cs!)) childGroup = BeginInlineGroup(c, cs!, builder.Length, deco);
            }
            if (_generated.Count > 0) AddGeneratedInline(GetGenerated(c).Before, builder, stack.Count);
            if (c is TextElement inner && inner.Content is { Length: > 0 } innerContent) builder.AddText(innerContent);
            stack.Push((c, 0, push, childRange, childGroup));
        }
    }

    // ------------------------------------------------------------ 绝对几何

    /// <summary>几何遍历的一项：父元素的绝对位置与它所处的滚动平移。</summary>
    readonly struct GeomWork
    {
        public GeomWork(Element element, float px, float py, float ux, float uy, float psx, float psy, float csx, float csy, float asx, float asy)
        {
            Element = element;
            PX = px; PY = py; UX = ux; UY = uy;
            PSX = psx; PSY = psy; CSX = csx; CSY = csy; ASX = asx; ASY = asy;
        }

        public readonly Element Element;

        /// <summary>父元素边框盒的绝对原点（已滚动，对齐 / 未对齐）。</summary>
        public readonly float PX, PY, UX, UY;

        /// <summary>施加于父元素自身的滚动平移。</summary>
        public readonly float PSX, PSY;

        /// <summary>父元素给常规流子元素的平移（父元素的平移 + 父元素自己的滚动偏移）。</summary>
        public readonly float CSX, CSY;

        /// <summary>绝对定位子元素的平移（其包含块，即最近的定位祖先或根，给常规流子元素的平移）。</summary>
        public readonly float ASX, ASY;
    }

    readonly Stack<GeomWork> _geometryStack = new();
    // 隐藏子树 / 段落行内边界遍历的复用栈。必须与 _geometryStack 分开：HideSubtree 与 SetInlineBounds
    // 在 WalkGeometry 正在使用 _geometryStack 时被调用；两者自身不会互相嵌套，分别复用一个实例即可。
    readonly Stack<Element> _hideStack = new();
    readonly Stack<Element> _inlineBoundsStack = new();

    /// <summary>最近一次完整几何遍历访问的元素数。跳过了干净子树时它远小于元素总数；用于性能回归测试。</summary>
    internal int LastGeometryWalkCount { get; private set; }

    /// <summary>最近一次完整几何遍历中为收起 display:none 子树访问的元素数（已收起的子树不再重走）；用于性能回归测试。</summary>
    internal int LastHideWalkCount { get; private set; }

    /// <summary>布局失败（栈深度）时对齐结果与绝对几何可能不同步：下一次遍历退回全量。</summary>
    bool _geometryStale;

    /// <summary>
    /// 测试 / 差分校验：强制每次几何遍历全量执行（与增量结果逐元素比对）。
    /// </summary>
    internal bool ForceFullGeometryWalk { get; set; }

    /// <summary>本次遍历是否全量执行（忽略干净子树）。</summary>
    bool _walkAllGeometry;

    /// <summary>
    /// 布局之后：累加对齐后的边框盒得到绝对矩形（写入 <see cref="Element.BoundingRect"/>），并记录未对齐的内容盒供段落断行。
    /// 滚动容器的偏移（按设备像素对齐）作为平移施加在其内容上：常规流后代随父元素平移，绝对定位后代随其包含块平移，
    /// fixed 不受任何滚动影响（与 CSS 一致：包含块在滚动容器之外的绝对定位元素不随它滚动，也不被它裁剪）。
    /// </summary>
    bool _lastGeometryFullWalk;

    void UpdateGeometry(Element rootEl)
    {
        _walkAllGeometry = _geometryStale || ForceFullGeometryWalk;
        _lastGeometryFullWalk = _walkAllGeometry;
        _geometryStale = false;
        LastGeometryWalkCount = 0;
        LastHideWalkCount = 0;
        var stack = _geometryStack;
        stack.Clear();
        stack.Push(new GeomWork(rootEl, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
        WalkGeometry(scrollOnly: false);
        _walkAllGeometry = false;
    }

    /// <summary>
    /// 完整几何遍历是否必须访问 <paramref name="e"/>：它的对齐盒 / 内容盒 / 相对父元素的偏移变了，或者子树里有这样的变化。
    /// 干净子树在父元素没有整体平移（绝对位置、滚动平移都相同）时绝对几何与上一帧完全相同，可以整棵跳过。
    /// 滚动容器与粘性元素的内容位置还取决于滚动状态，始终遍历。
    /// </summary>
    bool NeedsGeometry(Element e, float px, float py, float ux, float uy, float psx, float psy, float csx, float csy,
        float asx, float asy)
    {
        if (_walkAllGeometry) return true;
        var box = e.Render;
        if (box is null) return false;
        var node = box.Layout;
        if (node is null) return true;
        if (box.Kind == BoxKind.Inline) return false; // 段落内的元素由段落的 SetInlineBounds 统一更新
        if (node.GeometryDirty || !box.HasBox) return true;
        // 宽度叶子已经提交自身几何。只有含 LiveText 的分支还需校正亚像素文本原点。
        if (_denseTextPaintSerial == _paintSerial && box.InkDirty
            && ((e.DirtyFlags | e.DescendantDirtyFlags) & ElementDirtyFlags.LiveText) != 0) return true;
        var style = box.Kind == BoxKind.AnonymousText ? e.Parent?.Render?.Style : box.Style;
        if (style is null || style.Display == CssDisplay.None) return true;
        var pos = box.Kind == BoxKind.AnonymousText ? CssPosition.Static : style.Position;
        // 粘性偏移取决于滚动容器的视口；滚动容器自身的平移可能在没有布局变化时改变内容位置（见 ScrollSubtree）
        if (pos == CssPosition.Sticky || ScrollAxes(e) != 0) return true;
        float sx = pos == CssPosition.Fixed ? 0 : pos == CssPosition.Absolute ? asx : csx;
        float sy = pos == CssPosition.Fixed ? 0 : pos == CssPosition.Absolute ? asy : csy;
        var snapped = node.SnappedBorderBox;
        float nx = node.X, ny = node.Y;
        if (_tableLayout) AdjustForAnonymousTableBoxes(e, node, ref snapped, ref nx, ref ny);
        if (_inlineFormatting) AdjustForInlineContent(node, ref snapped, ref nx, ref ny);
        float ax = px + psx + snapped.X - sx, ay = py + psy + snapped.Y - sy;
        var border = box.Border;
        if (ax != border.X || ay != border.Y || snapped.Width != border.Width || snapped.Height != border.Height) return true;
        if (ax - px != box.OffsetX || ay - py != box.OffsetY) return true;
        var content = node.ContentBox;
        return ux + psx + nx - sx + content.X != box.ContentX
               || uy + psy + ny - sy + content.Y != box.ContentY
               || content.Width != box.ContentWidth || content.Height != box.ContentHeight;
    }

    /// <summary>
    /// 几何遍历（显式栈）。<paramref name="scrollOnly"/> 为 true 时是滚动容器子树的平移：布局没有变化，盒只是整体移动——
    /// 墨迹随之平移，位置变化只作废录制缓存而不计入损伤（调用方把容器视口计入损伤），也不更新嵌套滚动容器的度量与偏移
    /// （它们自己的偏移若也变了，由各自的子树遍历处理）。
    /// </summary>
    void WalkGeometry(bool scrollOnly)
    {
        var stack = _geometryStack;
        bool plainText = !_walkAllGeometry && _markers.Count == 0 && _generated.Count == 0
            && (scrollOnly ? !ForceFullGeometryWalk : _denseTextPaintSerial == _paintSerial && _textTailDamage is not { Count: > 0 });
        while (stack.TryPop(out var w))
        {
            var e = w.Element;
            var box = RenderBox.Get(e);
            var node = box.Layout;
            if (node is null || box.Kind == BoxKind.Inline) continue;
            if (!scrollOnly) LastGeometryWalkCount++;
            var style = box.Kind == BoxKind.AnonymousText ? e.Parent?.Render?.Style : box.Style;
            if (scrollOnly)
            {
                if (!box.HasBox) continue;
            }
            else
            {
                bool hidden = box.Kind != BoxKind.AnonymousText && style is not null && style.Display == CssDisplay.None;
                if (hidden)
                {
                    HideSubtree(e);
                    continue;
                }
            }
            var pos = box.Kind == BoxKind.AnonymousText || style is null ? CssPosition.Static : style.Position;
            float sx, sy;
            if (pos == CssPosition.Fixed) sx = sy = 0;
            else if (pos == CssPosition.Absolute) { sx = w.ASX; sy = w.ASY; }
            else { sx = w.CSX; sy = w.CSY; }
            var snapped = node.SnappedBorderBox;
            float nx = node.X, ny = node.Y;
            // 常规父盒没有匿名祖先偏移。仅表格包装盒和匿名段落需要沿布局树回溯。
            if ((_tableLayout || _inlineFormatting) && node.Parent?.Owner is not RenderBox { Element: not AnonymousBlockElement })
            {
                if (_tableLayout) AdjustForAnonymousTableBoxes(e, node, ref snapped, ref nx, ref ny);
                if (_inlineFormatting) AdjustForInlineContent(node, ref snapped, ref nx, ref ny);
            }
            var abs = new Rect(w.PX + w.PSX + snapped.X - sx, w.PY + w.PSY + snapped.Y - sy, snapped.Width, snapped.Height);
            float ux = w.UX + w.PSX + nx - sx, uy = w.UY + w.PSY + ny - sy;
            if (pos == CssPosition.Sticky)
            {
                // 粘性定位：静态位置已含祖先（含最近滚动容器）的滚动平移，按滚动容器的视口与包含块求视觉偏移。
                // 只改几何（边框盒、内容原点与随后传递给子节点的原点），不重排；滚动时本函数已在纯滚动遍历中重新运行。
                ComputeStickyOffset(e, node, abs, out float sdx, out float sdy);
                if (sdx != 0 || sdy != 0)
                {
                    abs = new Rect(abs.X + sdx, abs.Y + sdy, abs.Width, abs.Height);
                    ux += sdx;
                    uy += sdy;
                }
            }
            float ddx = 0f, ddy = 0f;
            if (scrollOnly)
            {
                ddx = abs.X - box.Border.X;
                ddy = abs.Y - box.Border.Y;
                if (ddx != 0 || ddy != 0)
                {
                    if (box.Ink.Width > 0 || box.Ink.Height > 0) box.Ink = box.Ink.Offset(ddx, ddy);
                }
                // 只有相对父盒的位置改变才会改变局部并集。定位盒自身的墨迹已平移，
                // 从它的父盒向上标脏。若嵌套定位盒也移动，会在该盒处单独处理。
                if (pos is CssPosition.Sticky or CssPosition.Absolute or CssPosition.Fixed)
                {
                    bool movedInParent = abs.X - w.PX != box.OffsetX || abs.Y - w.PY != box.OffsetY;
                    if (pos == CssPosition.Sticky || (ddx == 0 && ddy == 0) || movedInParent)
                        _scrollInkMixed = true;
                    if (movedInParent && e.Parent?.Render is { } parent) MarkInkDirty(parent);
                }
            }
            var content = node.ContentBox;
            box.Border = abs;
            box.ContentX = ux + content.X;
            box.ContentY = uy + content.Y;
            if (!scrollOnly)
            {
                box.HasBox = true;
                box.ContentWidth = content.Width;
                box.ContentHeight = content.Height;
                // 行内盒的百分比间距按最终宽度解析（RenderPipeline.InlineDecorations.cs）
                if (box.Paragraph is { HasPercentEdges: true }) ApplyInlinePercentBasis(box);
                // 首行样式按最终宽度换上首行布局（RenderPipeline.FirstLine.cs）
                if (box.Paragraph is { FirstLine: not null }) ApplyInlineFirstLine(box);
            }
            var prevElemBounds = e.BoundingRect;
            e.BoundingRect = abs;
            if (!scrollOnly && !abs.Equals(prevElemBounds))
                MarkInkDirty(box);
            // 纯滚动只平移已布局的盒。局部绘制几何不依赖绝对位置，尺寸未变时保留上次布局的结果。
            if (!scrollOnly || abs.Width != prevElemBounds.Width || abs.Height != prevElemBounds.Height)
            {
                var geometry = LocalGeometry(abs, node, content, e is InputElement);
                if (!geometry.Equals(box.Geometry))
                {
                    box.Geometry = geometry;
                    if (scrollOnly) InvalidateCache(box);
                    else OnGeometryChanged(box, self: true);
                }
            }
            float offX = abs.X - w.PX, offY = abs.Y - w.PY;
            if (offX != box.OffsetX || offY != box.OffsetY)
            {
                UpdateOffset(box, e.Parent?.Render, offX, offY, abs.X, abs.Y, w.PX, w.PY, scrollOnly);
            }
            // outside 列表标记跟随列表项（RenderPipeline.Markers.cs）
            if (_markers.Count > 0 && box.Kind is BoxKind.Container or BoxKind.Paragraph) PlaceOutsideMarker(e, box, scrollOnly);
            if (box.Kind != BoxKind.Container)
            {
                // 段落内部的元素没有自己的盒：开启行内格式化时报告各自文字区间的选区矩形之并，否则报告整个段落的矩形
                if (box.Paragraph?.Ranges is { Length: > 0 } ranges)
                {
                    if (scrollOnly && !box.InlineBoundsStale)
                    {
                        bool hasSplit = false;
                        for (int ri = 0; ri < ranges.Length; ri++)
                        {
                            var r = ranges[ri];
                            if (r.Split) { hasSplit = true; continue; }
                            if (ddx != 0f || ddy != 0f)
                            {
                                var rb = ReferenceEquals(r.Element, e) ? prevElemBounds : r.Element.BoundingRect;
                                if (!rb.IsEmpty) r.Element.BoundingRect = rb.Offset(ddx, ddy);
                            }
                        }
                        if (hasSplit && box.Element is AnonymousBlockElement { Parent.Render.Flow: { } flow })
                            SetSplitBounds(flow);
                    }
                    else
                    {
                        SetInlineRangeBounds(box);
                    }
                }
                else if (box.Kind == BoxKind.Paragraph && e.ChildCount != 0) SetInlineBounds(e, abs);
                continue;
            }
            double scrollX = 0, scrollY = 0;
            // 纯滚动不更新嵌套视口：仅已施加过偏移的容器会改变子元素坐标。
            int axes = scrollOnly && (e._scroll is not { } nested || (nested._appliedX == 0 && nested._appliedY == 0))
                ? 0 : ScrollAxes(e);
            if (axes != 0)
            {
                var c = e.ScrollController;
                if (!scrollOnly)
                {
                    UpdateScrollMetrics(e, node, axes, c);
                    UpdateAutoGutter(e, box, c);
                    // 行内起点：RTL 容器从右边缘量起，几何上施加的平移方向相反
                    c._rtl = style?.Direction == CssDirection.Rtl;
                    double ax = (axes & ScrollContainerX) != 0 ? SnapOffset(c.TranslationX(c._x)) : 0;
                    double ay = (axes & ScrollContainerY) != 0 ? SnapOffset(c._y) : 0;
                    if (ax != c._appliedX || ay != c._appliedY)
                    {
                        // 偏移与布局同帧变化：滑块移动，可见的滚动条计入损伤（内容的移动由子元素的几何变化计入）
                        if (EffectiveScrollbarStyle == ScrollbarStyle.Classic || c._scrollbarOpacity > 0) DamageScrollbarStrips(e);
                        // background-attachment: local 的定位原点随容器自身滚动偏移变化，同帧变化时必须重录容器背景
                        if (style is not null && BoxPainter.HasLocalAttachment(style))
                        {
                            InvalidateCache(box);
                            DamageBox(box);
                        }
                        c._appliedX = ax;
                        c._appliedY = ay;
                        LastFrameScrolled = true;
                    }
                }
                scrollX = c._appliedX;
                scrollY = c._appliedY;
            }
            else if (e._scroll is { } stale && !scrollOnly)
            {
                // 不再是滚动容器：偏移保留在控制器里，但不施加
                stale._appliedX = stale._appliedY = 0;
                stale._hasMetrics = false;
            }
            float csx = sx + (float)scrollX, csy = sy + (float)scrollY;
            bool positioned = e.Parent is null || (style is not null && style.Position != CssPosition.Static);
            float asx = positioned ? csx : w.ASX, asy = positioned ? csy : w.ASY;
            var ch = BoxChildrenOf(e);
            for (int i = ch.Count - 1; i >= 0; i--)
            {
                var c = ch[i];
                // 简单文字叶可在父盒处直接更新，免去逐项构造、压入和弹出 GeomWork。
                if (plainText && c is TextElement && c.ChildCount == 0
                    && TryPlaceTextLeaf(c, box, scrollOnly, ux, uy, sx, sy, csx, csy)) continue;
                if (plainText && scrollOnly && c is not TextElement && sx == csx && sy == csy
                    && TryScrollContainer(c, box, ux, uy, sx, sy, sx, sy, asx, asy, 0)) continue;
                if (plainText && !scrollOnly && c.ChildCount == 1
                    && TryPlaceTextPair(c, box, ux, uy, sx, sy, csx, csy)) continue;
                if (scrollOnly || NeedsGeometry(c, abs.X, abs.Y, ux, uy, sx, sy, csx, csy, asx, asy))
                    stack.Push(new GeomWork(c, abs.X, abs.Y, ux, uy, sx, sy, csx, csy, asx, asy));
            }
            if (_generated.Count > 0)
            {
                // 伪元素盒：与子元素同样的平移（它们的布局节点是原始元素的子节点）
                var (before, after) = GetGenerated(e);
                if (before?.Render?.Layout is not null
                    && (scrollOnly || NeedsGeometry(before, abs.X, abs.Y, ux, uy, sx, sy, csx, csy, asx, asy)))
                    stack.Push(new GeomWork(before, abs.X, abs.Y, ux, uy, sx, sy, csx, csy, asx, asy));
                if (after?.Render?.Layout is not null
                    && (scrollOnly || NeedsGeometry(after, abs.X, abs.Y, ux, uy, sx, sy, csx, csy, asx, asy)))
                    stack.Push(new GeomWork(after, abs.X, abs.Y, ux, uy, sx, sy, csx, csy, asx, asy));
            }
            // 单独成行的 inside 标记是列表项的布局子节点
            if (_markers.Count > 0 && GetMarker(e) is { Outside: false, Host: null } im && im.Render?.Layout is not null
                && (scrollOnly || NeedsGeometry(im, abs.X, abs.Y, ux, uy, sx, sy, csx, csy, asx, asy)))
                stack.Push(new GeomWork(im, abs.X, abs.Y, ux, uy, sx, sy, csx, csy, asx, asy));
        }
    }

    // 通用几何遍历与滚动直达路径共享失效规则；滚动时若父缓存已经失效，不再逐项检查尾差。
    void UpdateOffset(RenderBox box, RenderBox? parent, float offX, float offY, float x, float y,
        float parentX, float parentY, bool scrollOnly)
    {
        // 相对透视原点移动时，投影位移取决于深度。必须从叶子重算墨迹并禁止等距搬移。
        if (scrollOnly && box.HasParentPerspective) _scrollInkMixed = _scrollPerspectiveMoved = true;
        if (!scrollOnly || (parent is not null && parent.DirtySerial != _paintSerial))
        {
            if (ToleratesOffsetNoise(box) && SameDeviceOffset(box.OffsetX, box.OffsetY, offX, offY, x, y, parentX, parentY))
                OnOffsetNoise(parent);
            else if (!scrollOnly) OnGeometryChanged(box, self: false);
            else if (parent is not null) InvalidateCache(parent);
        }
        box.OffsetX = offX;
        box.OffsetY = offY;
    }

    // 纯滚动时一串普通容器的子元素共享同一平移。直接在父盒就地放置，避免反复构造
    // GeomWork。递归有界；仅未处理的分支交回工作栈，绝不对已经平移的墨迹再应用一次位移。
    bool TryScrollContainer(Element e, RenderBox parent, float ux, float uy,
        float psx, float psy, float sx, float sy, float asx, float asy, int depth)
    {
        if (depth == 8 || e._scroll is not null || e is AnonymousBlockElement || !ReferenceEquals(e.Parent, parent.Element)
            || e.Render is not { Kind: BoxKind.Container, HasBox: true, Layout: { } node, Style: { } style } box
            || box.Flow?.OwnBoxes is not null || !ReferenceEquals(node.Parent, parent.Layout)
            || parent.Element is AnonymousBlockElement || !ReferenceEquals(node.Parent?.Owner, parent)
            || style.Position is CssPosition.Fixed or CssPosition.Sticky
            || (style.Position == CssPosition.Absolute && (sx != asx || sy != asy))) return false;
        // 保留通用路径的浮点求值顺序。滚动容器第一层的父平移不含本次滚动量。
        var p = parent.Border;
        var snap = node.SnappedBorderBox;
        float x = p.X + psx + snap.X - sx, y = p.Y + psy + snap.Y - sy;
        if (snap.Width != e.BoundingRect.Width || snap.Height != e.BoundingRect.Height) return false;
        float dx = x - box.Border.X, dy = y - box.Border.Y;
        if (style.Position == CssPosition.Absolute
            && ((dx == 0 && dy == 0) || x - p.X != box.OffsetX || y - p.Y != box.OffsetY)) return false;
        float offX = x - p.X, offY = y - p.Y;
        if (offX != box.OffsetX || offY != box.OffsetY)
            UpdateOffset(box, parent, offX, offY, x, y, p.X, p.Y, scrollOnly: true);
        if ((dx != 0 || dy != 0) && (box.Ink.Width > 0 || box.Ink.Height > 0)) box.Ink = box.Ink.Offset(dx, dy);
        ux = ux + psx + node.X - sx;
        uy = uy + psy + node.Y - sy;
        var content = node.ContentBox;
        box.ContentX = ux + content.X;
        box.ContentY = uy + content.Y;
        box.Border = e.BoundingRect = new Rect(x, y, snap.Width, snap.Height);
        if (style.Position != CssPosition.Static) { asx = sx; asy = sy; }
        var children = e._children;
        for (int i = children.Count - 1; i >= 0; i--)
        {
            var c = children[i];
            if (c is TextElement)
            {
                if (c.ChildCount == 0 && TryPlaceTextLeaf(c, box, true, ux, uy, sx, sy, sx, sy)) continue;
            }
            else if (TryScrollContainer(c, box, ux, uy, sx, sy, sx, sy, asx, asy, depth + 1)) continue;
            _geometryStack.Push(new GeomWork(c, x, y, ux, uy, sx, sy, sx, sy, asx, asy));
        }
        return true;
    }

    // 单项容器只因文字宽度发生变化而被访问时，验证父盒的绝对几何不变后直接放置叶子。
    // 内容原点用未取整坐标另算，避免分数缩放下父盒在同一像素内移动漏掉文字位移。
    bool TryPlaceTextPair(Element e, RenderBox parent, float ux, float uy, float psx, float psy, float sx, float sy)
    {
        if (e.Render is not { Kind: BoxKind.Container, HasBox: true, HasPlainFlowStyle: true, CanPaintPlainFlow: true,
                Layout: { } node } box || box.Flow?.OwnBoxes is not null || box.DirtySerial != _paintSerial
            || e.DirtyFlags != ElementDirtyFlags.None || !ReferenceEquals(node.Parent, parent.Layout)
            || ((_tableLayout || _inlineFormatting) && node.Parent?.Owner is not RenderBox { Element: not AnonymousBlockElement })
            || e._children[0] is not TextElement { ChildCount: 0 } text)
            return false;
        var snap = node.SnappedBorderBox;
        var abs = box.Border;
        var p = parent.Border;
        if (!abs.Equals(e.BoundingRect) || p.X + psx + snap.X - sx != abs.X || p.Y + psy + snap.Y - sy != abs.Y
            || snap.Width != abs.Width || snap.Height != abs.Height
            || abs.X - p.X != box.OffsetX || abs.Y - p.Y != box.OffsetY) return false;
        float x = ux + psx + node.X - sx, y = uy + psy + node.Y - sy;
        var content = node.ContentBox;
        if (x + content.X != box.ContentX || y + content.Y != box.ContentY
            || !LocalGeometry(abs, node, content, false).Equals(box.Geometry)) return false;
        return TryPlaceTextLeaf(text, box, false, x, y, sx, sy, sx, sy);
    }

    bool TryPlaceTextLeaf(Element e, RenderBox parent, bool scrollOnly,
        float ux, float uy, float psx, float psy, float sx, float sy)
    {
        if (e.Render is not { HasBox: true, Kind: BoxKind.Paragraph, Layout: { } node,
                Style: { Position: CssPosition.Static, Display: not CssDisplay.None },
                Paragraph.HasRareState: false } b
            || !ReferenceEquals(node.Parent, parent.Layout) || parent.Element is AnonymousBlockElement
            || !ReferenceEquals(e.Parent, parent.Element))
            return false;
        var p = parent.Border;
        var snap = node.SnappedBorderBox;
        var abs = new Rect(p.X + psx + snap.X - sx, p.Y + psy + snap.Y - sy, snap.Width, snap.Height);
        float offX = abs.X - p.X, offY = abs.Y - p.Y;
        var content = node.ContentBox;
        if (scrollOnly)
        {
            if (abs.Width != e.BoundingRect.Width || abs.Height != e.BoundingRect.Height) return false;
            if (offX != b.OffsetX || offY != b.OffsetY)
                UpdateOffset(b, parent, offX, offY, abs.X, abs.Y, p.X, p.Y, scrollOnly: true);
            float dx = abs.X - b.Border.X, dy = abs.Y - b.Border.Y;
            if ((dx != 0 || dy != 0) && (b.Ink.Width > 0 || b.Ink.Height > 0)) b.Ink = b.Ink.Offset(dx, dy);
        }
        else
        {
            // 只处理动态文本已登记了旧墨迹、祖先失效和新墨迹重算的情况。
            if (!b.InkDirty || b.DirtySerial != _paintSerial || parent.DirtySerial != _paintSerial
                || (!_damageAll && b.DamageSerial != _paintSerial)) return false;
            LastGeometryWalkCount++;
            b.ContentWidth = content.Width;
            b.ContentHeight = content.Height;
            b.Geometry = LocalGeometry(abs, node, content, false);
            b.OffsetX = offX;
            b.OffsetY = offY;
        }
        b.ContentX = ux + psx + node.X - sx + content.X;
        b.ContentY = uy + psy + node.Y - sy + content.Y;
        b.Border = e.BoundingRect = abs;
        return true;
    }

    /// <summary>
    /// 元素的局部绘制几何（相对对齐后的边框盒原点）。内容盒由布局的内缩（边框 + 内边距，相对未对齐的边框盒）在局部坐标中对齐得到：
    /// 左 / 上沿对齐左 / 上内缩，右 / 下沿取对齐后的边框盒宽高减去对齐的右 / 下内缩（没有内缩时与边框盒的边重合）。
    /// 结果只取决于盒的尺寸与内缩，与它的绝对位置无关：元素只是移动时（分数缩放下也一样）几何不变，录制单元平移复用。
    /// 若按「绝对坐标对齐后再减去边框盒原点」计算，分数缩放下的末位舍入、以及小数内缩在不同位置的取整都会随位置变化，几乎每次移动都要重录。
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    PaintGeometry LocalGeometry(Rect abs, LayoutNode node, Rect content, bool input)
    {
        if (content.X == 0 && content.Y == 0 && content.Width == node.Width && content.Height == node.Height
            && abs.Width >= 0 && abs.Height >= 0)
            return new PaintGeometry(abs.Width, abs.Height, 0, 0, content.Width, content.Height, abs.Width, abs.Height, 0);
        return InsetGeometry(abs, node, content, input);
    }

    PaintGeometry InsetGeometry(Rect abs, LayoutNode node, Rect content, bool input)
    {
        float right = Math.Max(0, node.Width - content.Right), bottom = Math.Max(0, node.Height - content.Bottom);
        float cx = Snap(content.X), cy = Snap(content.Y);
        float cr = Math.Max(cx, abs.Width - Snap(right)), cb = Math.Max(cy, abs.Height - Snap(bottom));
        // 输入框的单行文本按未对齐的内容盒垂直居中后再对齐：记下未对齐的上内缩（同样与位置无关）
        return new PaintGeometry(abs.Width, abs.Height, cx, cy, content.Width, content.Height, cr, cb, input ? content.Y : 0);
    }

    /// <summary>
    /// 收起 display:none 的子树：旧墨迹计入损伤，盒、几何与墨迹清零，录制缓存作废（重新显示时整棵重录，隐藏期间的绘制失效因此不必再记）。
    /// 收起之后的子树每次几何遍历仍会到达这里（<see cref="NeedsGeometry"/>），由 <see cref="RenderBox.HiddenSettled"/> 立即返回：
    /// 保活的页签、折叠的面板可以有成千上万个元素。
    /// </summary>
    void HideSubtree(Element e)
    {
        if (e.Render is { HiddenSettled: true, HasBox: false } && !_walkAllGeometry) return;
        var stack = _hideStack;
        stack.Clear();
        stack.Push(e);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            LastHideWalkCount++;
            if (x.Render is { } b)
            {
                if (b.HasBox) DamageBox(b);
                b.HasBox = false;
                b.MonotonicChildAxis = RenderBox.MonotonicNone;
                b.Geometry = default;
                b.Ink = b.ContentInkLocal = default;
                b.DirtySerial = _paintSerial;
            }
            x.BoundingRect = default;
            var ch = x.Children;
            for (int i = 0; i < ch.Count; i++) stack.Push(ch[i]);
            // 行内格式化上下文的匿名段落（不在元素子节点中）
            if (x.Render?.Flow is { } flow)
                foreach (var a in flow.Anonymous) stack.Push(a);
            var (before, after) = GetGenerated(x);
            if (before is not null) stack.Push(before);
            if (after is not null) stack.Push(after);
            if (GetMarker(x) is { } marker) stack.Push(marker);
        }
        if (e.Render is { } top) top.HiddenSettled = true;
    }

    /// <summary>有子树插入到 <paramref name="parent"/> 之下：它可能带着在别处显示时的盒，所在的已收起子树要重新收起。</summary>
    static void UnsettleHidden(Element parent)
    {
        for (Element? x = parent; x is not null; x = x.Parent)
            if (x.Render is { HiddenSettled: true } b) b.HiddenSettled = false;
    }

    void SetInlineBounds(Element paragraph, Rect rect)
    {
        var stack = _inlineBoundsStack;
        stack.Clear();
        var ch0 = paragraph.Children;
        for (int i = 0; i < ch0.Count; i++) stack.Push(ch0[i]);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            x.BoundingRect = rect;
            var ch = x.Children;
            for (int i = 0; i < ch.Count; i++) stack.Push(ch[i]);
        }
    }
}
