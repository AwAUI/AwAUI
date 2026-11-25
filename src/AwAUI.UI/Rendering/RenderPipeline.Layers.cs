using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Scene;

namespace AwAUI.UI;

/// <summary>
/// 绘制阶段产出层描述树（design/18，P0-1 第一期）。
/// <para>
/// 这一期只建立「层描述的生产者」：把本帧的元素树按层类型表映射成一棵 <see cref="LayerDescription"/> 树，
/// 用 <see cref="SceneFlattener"/> 把层树压平后与现有 <see cref="Frame"/>（整帧 DisplayList）逐像素一致。
/// 默认渲染路径、<see cref="UIHost"/> 的呈现与 GPU 合成都不切换——层树是额外的只读快照。
/// </para>
/// <para>
/// <b>已知偏差（design/18）</b>：54 个对照场景逐字节一致，但结构推导路线在「收集边界当作层叠上下文边界」、
/// <c>ClipEscape</c>、<c>clip-path</c> 内联路径等 6 类组合上仍与整帧不一致。不要把本树用于默认路径切换、
/// 合成器接入或像素级结论；第二期改为在绘制命令流里记录层边界（design/18「验证结论与第二期方向」）。
/// </para>
/// <para>
/// <b>映射规则</b>（与 design/18 的层类型表一致）：
/// <list type="bullet">
/// <item>根 = <see cref="LayerKind.Content"/>，原因 <see cref="LayerReasons.Root"/>。</item>
/// <item>建立层叠上下文（z-index 定位、opacity &lt; 1、filter、transform、will-change、fixed / sticky）的元素提升为层：
/// 组透明度 / 滤镜 / 混合模式 / 隔离用 <see cref="LayerKind.Effect"/>，其余（含变换）用 <see cref="LayerKind.Content"/>，原因按属性置位。</item>
/// <item>滚动容器（<c>overflow: auto / scroll / hidden</c>）用 <see cref="LayerKind.Scroll"/>：视口裁剪（<see cref="LayerDescription.Clip"/> =
/// 内边距盒圆角）、<see cref="LayerDescription.ContentSize"/> 与 <see cref="CompositorProps.ScrollOffset"/> 来自 <see cref="ScrollController"/>。
/// 例外：同时带 <c>clip-path</c> 的滚动容器不提升（ScrollLayer 没有 clip-path 字段），整棵子树内联录制并自己施加视口裁剪。</item>
/// <item><c>clip-path</c> 不提升为独立层：层描述模型没有 clip-path 字段，内联录制（裁剪命令随内容一起录进内容段）才能与整帧路径一致；
/// 该子树的绘制效果（变换 / 组透明度 / 层叠顺序）也随内容内联施加。</item>
/// <item>非滚动的溢出裁剪（两轴都在 { visible, clip }，如 <c>overflow: clip</c>，任意盒类型：容器 / 段落 / 替换元素）
/// 用带 <see cref="LayerDescription.Clip"/> 的内容层承载内容，自身装饰与轮廓在裁剪之外。
/// 它和滚动容器、层叠上下文一样是层叠项的收集边界（见 <see cref="CreatesLayer"/>）。</item>
/// <item>不提升为层的元素把自己的局部 DisplayList 嵌入最近的祖先层（<see cref="LayerDescription.Content"/> 里依次是各段内容）。</item>
/// </list>
/// </para>
/// <para>
/// <b>绘制顺序</b>：每个层（= 层叠上下文 / 根 / 滚动容器）内部复刻 <see cref="PaintPass"/> 的简化附录 E 顺序：
/// 自身装饰 → 负 z 子层（按 z、再按文档顺序）→ 常规流内容（文档 / flex order）→ z 0 / auto 子层 → 正 z 子层（按 z、再按文档顺序）→ 轮廓。
/// 内容段与子层交替出现，压平后的命令顺序与整帧 DisplayList 一致。
/// </para>
/// <para>
/// <b>坐标</b>：层内容按「绝对布局坐标」（未滚动；= <see cref="RenderBox.Border"/> 加上祖先滚动平移）录制，
/// <see cref="CompositorProps.Transform"/> 用元素的计算变换矩阵，<see cref="CompositorProps.ScrollOffset"/> 用滚动容器的物理平移。
/// 变换与滚动平移不可交换，因此带变换的层把祖先滚动平移补偿进自己的变换（内容仍按滚动后的绝对坐标录制）。
/// 压平时祖先滚动层依次平移回滚动后的位置，因此与整帧 DisplayList 的绘制坐标完全一致。
/// </para>
/// <para>
/// <b>增量友好</b>：每次绘制阶段（<see cref="PaintPass"/>）把层树置脏，第一次读取 <see cref="LayerDescriptionTree"/> 时按当前几何重建，
/// 逐层 Content 重新录制；昂贵的资源（段落整形 <see cref="TextParagraph"/>、字形串、位图）复用了 <see cref="RenderBox"/> 上的缓存。
/// 跨帧复用同一个 <see cref="LayerDescription"/> 实例（结构共享）需要「子树绘制版本」跟踪，本期不做——见报告。
/// </para>
/// </summary>
public sealed partial class RenderPipeline
{
    LayerDescription? _layerTree;
    bool _layerTreeStale = true;

    // 合成层的种类（见 SyntheticId）。
    const int SyntheticRun = 1;
    const int SyntheticScroll = 2;
    const int SyntheticGroupContent = 3;
    const int SyntheticOutline = 4;
    // 非滚动 overflow 裁剪（overflow: clip 等）的内容层：Clip = 内边距盒。
    const int SyntheticClip = 5;
    // 非层叠上下文裁剪容器的自身装饰：整帧里负 z 后代属于外层上下文、先于自身装饰绘制，
    // 所以装饰单独成段，插在负 z 裁剪段与其余内容之间。
    const int SyntheticDeco = 6;

    /// <summary>
    /// 最近一帧的层描述树（design/18）。还没有执行过帧时为 null。
    /// 每次 <see cref="Run"/> 之后（<see cref="FrameVersion"/> 变化）第一次读取时重建；只读快照，不参与命中测试。
    /// </summary>
    public LayerDescription? LayerDescriptionTree
    {
        get
        {
            if (_layerTreeStale) RebuildLayerTree();
            return _layerTree;
        }
    }

    /// <summary>
    /// 层树中的层数（含根层；诊断用）。没有层树时为 0。
    /// 合成出来的内容段（负 ID 的 <see cref="LayerKind.Content"/>，见 <see cref="SyntheticId"/>）不计为层。
    /// </summary>
    public int LayerDescriptionCount
    {
        get
        {
            int count = 0;
            if (LayerDescriptionTree is { } root) CountLayers(root, ref count);
            return count;
        }
    }

    static void CountLayers(LayerDescription layer, ref int count)
    {
        // 元素层使用正的元素 ID；合成段使用负 ID。滚动层虽然是合成 ID，但它是一个真实的层。
        if (layer.Kind == LayerKind.Scroll || layer.Id.Value > 0) count++;
        var children = layer.Children;
        for (int i = 0; i < children.Count; i++) CountLayers(children[i], ref count);
    }

    void RebuildLayerTree()
    {
        _layerTreeStale = false;
        var rootEl = _root?.RootElement;
        var rootBox = rootEl?.Render;
        if (rootEl is null || rootBox is null || !rootBox.HasBox || rootBox.Style is null)
        {
            _layerTree = null;
            return;
        }
        _layerTree = BuildLayer(rootEl, shiftX: 0, shiftY: 0, isRoot: true);
    }

    // ---------------------------------------------------------------- 层树构建

    /// <summary>
    /// 把一个元素构建成一个层（连同子层）。<paramref name="shiftX"/>/<paramref name="shiftY"/> 是施加在元素自身上的祖先滚动平移
    /// （不含它自己的滚动），用于把内容从滚动后的绝对坐标还原到绝对布局坐标。
    /// </summary>
    LayerDescription BuildLayer(Element e, float shiftX, float shiftY, bool isRoot)
    {
        var b = e.Render!;
        var s = b.Style!;
        var id = LayerId.FromElementId(e.UniqueId);

        // 元素自身不可见 / 无盒：整棵子树都不绘制（保留一个空层以维持诊断结构）。
        if (!b.HasBox || b.EffectsInvisible || s.Display == CssDisplay.None || s.Opacity <= 0)
            return LayerDescription.CreateContent(id, b.Border, DisplayList.Empty, CompositorProps.Identity, null,
                isRoot ? LayerReasons.Root : LayerReasons.None);

        bool scroll = !isRoot && ScrollAxes(e) != 0;
        float appliedX = 0, appliedY = 0;
        ScrollController? controller = null;
        if (scroll)
        {
            controller = e._scroll;
            if (controller is not null)
            {
                appliedX = (float)controller._appliedX;
                appliedY = (float)controller._appliedY;
            }
            else
            {
                scroll = false;
            }
        }

        var reasons = isRoot ? LayerReasons.Root : LayerReasons.None;
        if (!isRoot)
        {
            if (s.Opacity < 1f) reasons |= LayerReasons.Opacity;
            if (b.Filter is not null) reasons |= LayerReasons.Filter;
            // 普通 transform 不置 WillChange：只有真的声明了会建立层叠上下文的 will-change 才置。
            if (WillChangeCreatesContext(s.WillChange)) reasons |= LayerReasons.WillChange;
            if (s.Position == CssPosition.Fixed) reasons |= LayerReasons.Fixed;
            else if (s.Position == CssPosition.Sticky) reasons |= LayerReasons.Sticky;
            if (scroll) reasons |= LayerReasons.Scroll;
        }

        var blend = ToBlendMode(s.MixBlendMode);
        bool hasGroup = s.Opacity < 1f || b.Filter is not null || blend != BlendMode.SrcOver
                        || s.Isolation == CssIsolation.Isolate;
        var transform = b.HasTransform ? b.Transform : Matrix3x2.Identity;
        var opacity = ClampOpacity(s.Opacity);
        var bounds = b.Border;
        var groupBounds = b.ContentInk;

        // 变换与祖先滚动平移不可交换：ScrollLayer 的 -ScrollOffset 在变换之后才作用于点
        // （命令流的乘法顺序），所以带变换的层把平移补偿进自身变换的右侧，内容仍按滚动后的绝对坐标录制；
        // 不带变换时内容按未滚动绝对坐标录制，由 ScrollLayer 平移回来。
        bool transformCorrected = b.HasTransform && (shiftX != 0 || shiftY != 0);
        if (transformCorrected)
            transform *= Matrix3x2.CreateTranslation(shiftX, shiftY);
        float contentShiftX = transformCorrected ? 0 : shiftX;
        float contentShiftY = transformCorrected ? 0 : shiftY;
        if (!transformCorrected) groupBounds = groupBounds.Offset(shiftX, shiftY);

        float childShiftX = contentShiftX + appliedX, childShiftY = contentShiftY + appliedY;

        RoundRect scrollClip = default;
        bool scrollClipRounded = false;
        if (scroll)
        {
            scrollClip = PaddingBox(e, contentShiftX, contentShiftY);
            scrollClipRounded = !scrollClip.IsRect;
            if (scrollClipRounded) reasons |= LayerReasons.ClipWithRadius;
        }

        // 非滚动的溢出裁剪（两轴都在 { visible, clip }，如 overflow: clip）：不提升为 ScrollLayer，
        // 但内容仍要裁剪到内边距盒——用一个带 Clip 的内容层承载内容与子层（自身装饰与轮廓在裁剪之外）。
        bool contentClips = !scroll && ClipsOverflow(s) && s.Display != CssDisplay.Contents;
        RoundRect contentClip = default;
        bool contentClipRounded = false;
        if (contentClips)
        {
            contentClip = PaddingBox(e, contentShiftX, contentShiftY);
            contentClipRounded = !contentClip.IsRect;
        }

        // 自身装饰（背景 / 边框 / 阴影）：在负 z 子层之前、滚动裁剪之外。
        var decoRun = new DrawingContext();
        RecordDecorations(b, decoRun, contentShiftX, contentShiftY, isRoot);
        var deco = decoRun.Finish();

        // 层叠上下文内部：自身文本 / 替换内容 + 常规流 + 负 / 0 / 正 z 子层。
        // 非层叠上下文的非滚动裁剪容器（普通 overflow:clip 容器）需要把「负 z 段 / 常规流段 / 零与正 z 段」
        // 切开：整帧里它的负 z 后代属于外层上下文、先于它的装饰绘制，零 / 正 z 后代则在它的轮廓之后绘制。
        bool splitGroups = contentClips && b.Kind == BoxKind.Container && !IsStackingContext(b);
        var pieces = new List<LayerDescription>();
        var run = new DrawingContext();
        int runIndex = 0;
        RecordContextBody(e, b, s, pieces, ref run, childShiftX, childShiftY, ref runIndex, bounds, splitGroups,
            out int negativeEnd, out int flowEndPieces);
        FlushRun(pieces, ref run, e.UniqueId, ref runIndex, bounds);

        // 轮廓最后绘制、不受滚动裁剪影响（与 PaintContextBody 一致）。
        var outlineRun = new DrawingContext();
        RecordOutline(b, outlineRun, contentShiftX, contentShiftY);
        var outline = outlineRun.Finish();

        var contentProps = CompositorProps.Identity.WithTransform(transform).WithOpacity(1f);
        IReadOnlyList<LayerDescription> ordered;
        if (scroll)
        {
            var scrollProps = CompositorProps.Identity.WithScrollOffset(new Point(appliedX, appliedY));
            var contentSize = controller!._hasMetrics ? controller.ContentSize : bounds.Size;
            var scrollReasons = LayerReasons.Scroll | (scrollClipRounded ? LayerReasons.ClipWithRadius : LayerReasons.None);
            var scrollLayer = LayerDescription.CreateScroll(
                SyntheticId(e.UniqueId, SyntheticScroll, 0), bounds, contentSize, scrollProps, scrollClip,
                scrollReasons, pieces);
            var list = new List<LayerDescription>(2) { scrollLayer };
            if (!outline.IsEmpty)
                list.Add(LayerDescription.CreateContent(SyntheticId(e.UniqueId, SyntheticOutline, 0), bounds, outline,
                    CompositorProps.Identity));
            ordered = list;
        }
        else if (contentClips && splitGroups)
        {
            // 非层叠上下文的裁剪容器：按整帧的次序分段——负 z（裁剪）→ 自身装饰（不裁剪）→
            // 常规流（裁剪）→ 轮廓（不裁剪）→ 零 / 正 z（裁剪）。没有轮廓时可把后两段合并，层数更少、像素不变。
            var clipReasons = contentClipRounded ? LayerReasons.ClipWithRadius : LayerReasons.None;
            var children = new List<LayerDescription>(5);
            int clipIndex = 0;
            if (negativeEnd > 0)
                children.Add(CreateClipSegment(e.UniqueId, clipIndex++, bounds, contentClip, clipReasons, pieces, 0, negativeEnd));
            if (!deco.IsEmpty)
                children.Add(LayerDescription.CreateContent(SyntheticId(e.UniqueId, SyntheticDeco, 0), bounds, deco,
                    CompositorProps.Identity));
            bool hasOutline = !outline.IsEmpty;
            if (hasOutline)
            {
                int flowCount = flowEndPieces - negativeEnd;
                if (flowCount > 0)
                    children.Add(CreateClipSegment(e.UniqueId, clipIndex++, bounds, contentClip, clipReasons, pieces,
                        negativeEnd, flowCount));
                children.Add(LayerDescription.CreateContent(SyntheticId(e.UniqueId, SyntheticOutline, 0), bounds, outline,
                    CompositorProps.Identity));
                int tailCount = pieces.Count - flowEndPieces;
                if (tailCount > 0)
                    children.Add(CreateClipSegment(e.UniqueId, clipIndex++, bounds, contentClip, clipReasons, pieces,
                        flowEndPieces, tailCount));
            }
            else
            {
                int restCount = pieces.Count - negativeEnd;
                if (restCount > 0)
                    children.Add(CreateClipSegment(e.UniqueId, clipIndex, bounds, contentClip, clipReasons, pieces,
                        negativeEnd, restCount));
            }
            return LayerDescription.CreateContent(id, bounds, content: null, contentProps, clip: null, reasons, children);
        }
        else if (contentClips)
        {
            // 内容与子层收进带 Clip 的内容层（来源原因标在裁剪层上）；轮廓在裁剪之外，与整帧一致。
            var clipReasons = contentClipRounded ? LayerReasons.ClipWithRadius : LayerReasons.None;
            var clipped = LayerDescription.CreateContent(SyntheticId(e.UniqueId, SyntheticClip, 0), bounds,
                content: null, CompositorProps.Identity, contentClip, clipReasons, pieces);
            if (outline.IsEmpty)
            {
                ordered = new[] { clipped };
            }
            else
            {
                var list = new List<LayerDescription>(2)
                {
                    clipped,
                    LayerDescription.CreateContent(SyntheticId(e.UniqueId, SyntheticOutline, 0), bounds, outline,
                        CompositorProps.Identity),
                };
                ordered = list;
            }
        }
        else
        {
            if (!outline.IsEmpty)
                pieces.Add(LayerDescription.CreateContent(SyntheticId(e.UniqueId, SyntheticOutline, 0), bounds, outline,
                    CompositorProps.Identity));
            ordered = pieces;
        }

        if (hasGroup)
        {
            // 效果层本身没有 Content：自身装饰作为一个内容段子层，位于其余内容之前（与整帧的绘制顺序一致）。
            var groupProps = CompositorProps.Identity.WithTransform(transform).WithOpacity(opacity);
            var groupChildren = new List<LayerDescription>(ordered.Count + 1);
            if (!deco.IsEmpty)
                groupChildren.Add(LayerDescription.CreateContent(SyntheticId(e.UniqueId, SyntheticGroupContent, 0), bounds,
                    deco, CompositorProps.Identity));
            groupChildren.AddRange(ordered);
            return LayerDescription.CreateEffect(id, groupBounds, groupProps, clip: null, reasons,
                children: groupChildren, filter: b.Filter, blendMode: blend);
        }

        return LayerDescription.CreateContent(id, bounds, deco, contentProps, clip: null, reasons, ordered);
    }

    /// <summary>
    /// 一个层叠上下文（根 / 提升的元素 / 滚动层）内部的内容：自身文本或替换内容，以及按
    /// 「负 z → 常规流 → z 0 / auto → 正 z」排序的直接子节点。子层与内容段交替进入 <paramref name="pieces"/>。
    /// <para>
    /// <paramref name="splitGroups"/> 为 true 时在「负 z 段 → 常规流段 → 零 / 正 z 段」的边界处收尾当前内容段，
    /// 并返回两处切分下标（<paramref name="negativeEnd"/>、<paramref name="flowEndPieces"/>），供非层叠上下文的
    /// 裁剪容器把自身装饰 / 轮廓插到正确位置。其余情况下两个下标都等于 <paramref name="pieces"/> 的末尾。
    /// </para>
    /// </summary>
    void RecordContextBody(Element e, RenderBox b, ComputedStyle s, List<LayerDescription> pieces, ref DrawingContext run,
        float shiftX, float shiftY, ref int runIndex, Rect bounds, bool splitGroups, out int negativeEnd, out int flowEndPieces)
    {
        // 段落 / 替换元素的内容是自身文本或图片，其子元素属于段落的行内内容，不按元素单独绘制（与 PaintContent 一致）。
        if (b.Kind is BoxKind.Paragraph or BoxKind.Replaced)
        {
            if (s.Visibility == CssVisibility.Visible)
            {
                if (b.Kind == BoxKind.Paragraph) RecordParagraph(b, run, shiftX, shiftY);
                else RecordReplaced(b, s, run, shiftX, shiftY);
            }
            negativeEnd = 0;
            flowEndPieces = 0;
            return;
        }

        var sequence = RentOrderScratch();
        BuildContextPaintSequence(e, sequence, scrollIsLayerBoundary: true,
            out int negativeCount, out int flowEndIndex);
        if (splitGroups)
        {
            int i = 0;
            for (; i < negativeCount; i++)
                EmitItem(sequence[i], pieces, ref run, shiftX, shiftY, ref runIndex, e.UniqueId, bounds);
            FlushRun(pieces, ref run, e.UniqueId, ref runIndex, bounds);
            negativeEnd = pieces.Count;
            for (; i < flowEndIndex; i++)
                EmitItem(sequence[i], pieces, ref run, shiftX, shiftY, ref runIndex, e.UniqueId, bounds);
            FlushRun(pieces, ref run, e.UniqueId, ref runIndex, bounds);
            flowEndPieces = pieces.Count;
            for (; i < sequence.Count; i++)
                EmitItem(sequence[i], pieces, ref run, shiftX, shiftY, ref runIndex, e.UniqueId, bounds);
        }
        else
        {
            for (int i = 0; i < sequence.Count; i++)
                EmitItem(sequence[i], pieces, ref run, shiftX, shiftY, ref runIndex, e.UniqueId, bounds);
            negativeEnd = pieces.Count;
            flowEndPieces = pieces.Count;
        }
        ReturnOrderScratch(sequence);
    }

    /// <summary>
    /// 层叠上下文内部的绘制序列（层树构建与 <c>clip-path</c> 内联录制共用，唯一的分组实现）：
    /// 负 z（按 z、再按编号）→ 常规流直接子节点（文档 / flex order，层叠项跳过）→ z 0 / auto → 正 z（按 z、再按编号）。
    /// 层叠项穿过普通容器收集到最近的上下文（与整帧 <see cref="CollectLayered"/> 一致）。
    /// </summary>
    /// <param name="scrollIsLayerBoundary">
    /// 滚动容器是否是层边界：层树里它是 ScrollLayer（其内部由该层自己的上下文处理）；<c>clip-path</c> 内联录制时它是普通容器
    /// （内联绘制），层叠项要穿过它收集。
    /// </param>
    /// <param name="negativeCount">输出序列中负 z 项的个数（序列最前面的若干项）。</param>
    /// <param name="flowEnd">输出常规流项结束的位置（负 z + 常规流项的总数）。</param>
    int BuildContextPaintSequence(Element ctx, List<Element> output, bool scrollIsLayerBoundary,
        out int negativeCount, out int flowEnd)
    {
        output.Clear();
        if (ctx.Render?.Kind != BoxKind.Container)
        {
            negativeCount = 0;
            flowEnd = 0;
            return 0;
        }

        List<(RenderBox Box, int Z, int Order)>? negative = null;
        List<RenderBox>? zero = null;
        List<(RenderBox Box, int Z, int Order)>? positive = null;
        CollectLayeredItems(ctx, ref negative, ref zero, ref positive, scrollIsLayerBoundary);

        if (negative is not null)
        {
            SortByZ(negative);
            for (int i = 0; i < negative.Count; i++) output.Add(negative[i].Box.Element);
        }
        negativeCount = output.Count;
        AppendFlowChildren(ctx, output);
        flowEnd = output.Count;
        if (zero is not null)
            for (int i = 0; i < zero.Count; i++) output.Add(zero[i].Element);
        if (positive is not null)
        {
            SortByZ(positive);
            for (int i = 0; i < positive.Count; i++) output.Add(positive[i].Box.Element);
        }
        return negativeCount;
    }

    /// <summary>常规流直接子节点（文档 / flex order；不可见、display:none 与层叠项跳过），按绘制顺序加入 <paramref name="output"/>。</summary>
    void AppendFlowChildren(Element e, List<Element> output)
    {
        var scratch = RentOrderScratch();
        var order = LayoutMapper.PaintOrder(e, scratch);
        for (int i = 0; i < order.Count; i++)
        {
            var child = order[i];
            var cb = child.Render;
            if (cb is null || !cb.HasBox) continue;
            if (cb.Kind == BoxKind.AnonymousText)
            {
                var parentStyle = child.Parent?.Render?.Style;
                if (parentStyle is not null && parentStyle.Visibility == CssVisibility.Visible) output.Add(child);
                continue;
            }
            if (cb.Style is null || cb.Style.Display == CssDisplay.None) continue;
            if (cb.EffectsInvisible || cb.Style.Opacity <= 0) continue;
            if (IsLayered(cb)) continue;
            output.Add(child);
        }
        ReturnOrderScratch(scratch);
    }

    /// <summary>
    /// 层叠项收集时携带的「非层叠上下文裁剪层」祖先链（最内层在最前）。只有这类裁剪层会「看穿」：
    /// 它不建立层叠上下文，整帧里它的层叠后代属于外层上下文；是否真的被它裁剪要按
    /// <see cref="ClipAncestorClips"/>（与 <c>ApplyClipChain</c> 同步）逐项判定。
    /// </summary>
    sealed class ClipBarrier
    {
        public readonly Element Element;
        public readonly ClipBarrier? Parent;

        public ClipBarrier(Element element, ClipBarrier? parent)
        {
            Element = element;
            Parent = parent;
        }
    }

    readonly struct LayeredCollectFrame
    {
        public readonly Element Element;
        public readonly ClipBarrier? Barrier;

        public LayeredCollectFrame(Element element, ClipBarrier? barrier)
        {
            Element = element;
            Barrier = barrier;
        }
    }

    /// <summary>
    /// 收集属于 <paramref name="ctx"/> 的层叠项：穿过普通容器，与整帧路径的 <see cref="CollectLayered"/> 一致；
    /// 遇到层叠项不再深入（它的内部自成上下文）。收集边界与 <see cref="CreatesLayer"/> 共用同一个判定：
    /// <paramref name="scrollIsLayerBoundary"/> 为 true（层树路径）时，会建层的元素（滚动容器 / 非滚动溢出裁剪层 / 层叠上下文）
    /// 都不深入，其内部由该层自己的上下文处理；内联录制（clip-path 子树）时为 false，滚动容器照旧穿过，
    /// 但非滚动溢出裁剪层仍是边界，由 <see cref="PaintRaw"/> 就地施加裁剪。
    /// <para>
    /// <b>逃逸后代</b>（与整帧 <c>ApplyClipChain</c> 对齐）：非层叠上下文的非滚动 overflow 裁剪容器并不建立层叠上下文，
    /// 整帧里 fixed 后代不受任何祖先裁剪、absolute 后代的包含块在容器之上时也会跳过它。这类后代仍属于外层上下文：
    /// 收集时「看穿」裁剪边界继续向下，只把「不被该裁剪层裁剪」的层叠项留给外层；该裁剪层自己的收集
    /// （<paramref name="ctx"/> 自身是裁剪层时）跳过这些逃逸项，避免同一个后代被两层各收集一次。
    /// </para>
    /// </summary>
    void CollectLayeredItems(Element ctx, ref List<(RenderBox Box, int Z, int Order)>? negative,
        ref List<RenderBox>? zero, ref List<(RenderBox Box, int Z, int Order)>? positive, bool scrollIsLayerBoundary)
    {
        if (ctx.Render?.Kind != BoxKind.Container) return;
        // ctx 自身若是一个「非层叠上下文的非滚动裁剪层」，它就是内层收集的裁剪范围：任何逃逸它的层叠项都归外层。
        Element? ownClip = scrollIsLayerBoundary && ctx.Render is { } ctxBox && CreatesClipLayer(ctx, ctxBox)
                           && !IsStackingContext(ctxBox)
            ? ctx
            : null;
        var scratch = RentOrderScratch();
        var stack = new Stack<LayeredCollectFrame>();
        var roots = LayoutMapper.PaintOrder(ctx, scratch);
        for (int i = roots.Count - 1; i >= 0; i--) stack.Push(new LayeredCollectFrame(roots[i], null));
        int ordinal = 0;
        while (stack.Count > 0)
        {
            var frame = stack.Pop();
            var child = frame.Element;
            var cb = child.Render;
            if (cb is null || !cb.HasBox || cb.Style is null) continue;
            if (cb.Kind is BoxKind.Inline or BoxKind.AnonymousText) continue;
            if (cb.Style.Display == CssDisplay.None) continue;
            if (cb.EffectsInvisible || cb.Style.Opacity <= 0) continue;
            if (IsLayered(cb))
            {
                // 逃逸的层叠项及整棵子树归外层上下文收集；这里不再深入，否则会和外层重复绘制。
                if (!CollectedByContext(frame.Barrier, ownClip, child)) continue;
                int z = ZIndexOf(cb) ?? 0;
                if (z < 0) (negative ??= new()).Add((cb, z, ordinal++));
                else if (z > 0) (positive ??= new()).Add((cb, z, ordinal++));
                else (zero ??= new()).Add(cb);
                // 层叠上下文自成范围；z 为 auto 的定位元素不是上下文，它的定位后代仍属于本上下文。
                if (IsStackingContext(cb)) continue;
            }
            if (cb.Kind != BoxKind.Container) continue;

            // 非层叠上下文的非滚动裁剪层：看穿它，把逃逸它的层叠后代留给外层上下文。
            bool seeThrough = scrollIsLayerBoundary && CreatesClipLayer(child, cb) && !IsStackingContext(cb);
            var childBarrier = seeThrough ? new ClipBarrier(child, frame.Barrier) : frame.Barrier;

            // 其余收集边界（滚动层 / 层叠上下文）自成范围，不深入：它们的层叠后代由该层自己的上下文收集。
            if (IsCollectionBoundary(child, cb, scrollIsLayerBoundary) && !seeThrough) continue;
            var children = LayoutMapper.PaintOrder(child, scratch);
            for (int i = children.Count - 1; i >= 0; i--) stack.Push(new LayeredCollectFrame(children[i], childBarrier));
        }
        ReturnOrderScratch(scratch);
    }

    /// <summary>
    /// 层叠项是否应由当前上下文收集：它必须逃逸所有已穿过的非层叠上下文裁剪层（这些层都不裁剪它），
    /// 且当前上下文自身是裁剪层时必须确实裁剪它（逃逸当前上下文的项归外层）。
    /// </summary>
    static bool CollectedByContext(ClipBarrier? barrier, Element? ownClip, Element item)
    {
        // 被任何一个穿过的裁剪层裁剪：由那个（最内层的）裁剪层收集，外层不再收集，否则会双重绘制。
        for (var link = barrier; link is not null; link = link.Parent)
            if (ClipAncestorClips(link.Element, item)) return false;
        // 当前上下文自身是裁剪层：只收集它确实裁剪的层叠项；逃逸它的项归外层上下文。
        if (ownClip is not null && !ClipAncestorClips(ownClip, item)) return false;
        return true;
    }

    /// <summary>
    /// <paramref name="ancestor"/> 的溢出裁剪是否真的作用于 <paramref name="descendant"/>。
    /// <para>
    /// 该判定是整帧 <c>RenderPipeline.Paint.cs</c> 中 <c>ApplyClipChain</c> 的只读复刻（**必须在语义上保持同步**）：
    /// fixed 后代不受任何祖先裁剪（遇到 fixed 立即停止）；absolute 后代跳过 static 祖先直到包含块；其余沿父链逐层。
    /// 沿链遇到的每个祖先只要 <c>ClipsOverflow</c> 且不是 <c>display:contents</c> 就会裁剪该后代。
    /// 这里不处理 <c>_clipScope</c>（那是「外层裁剪链已经施加」的优化，不改变单个祖先是否裁剪后代）。
    /// </para>
    /// </summary>
    static bool ClipAncestorClips(Element ancestor, Element descendant)
    {
        if (ReferenceEquals(ancestor, descendant)) return false;
        var cur = descendant;
        while (true)
        {
            var cs = cur.Render?.Style;
            if (cs is null || cs.Position == CssPosition.Fixed) return false;
            var next = cur.Parent;
            if (cs.Position == CssPosition.Absolute)
            {
                while (next is not null && (next.Render?.Style is not { } ns || ns.Position == CssPosition.Static))
                {
                    // 包含块之前的 static 祖先被跳过：它不参与裁剪这个 absolute 后代。
                    if (ReferenceEquals(next, ancestor)) return false;
                    next = next.Parent;
                }
            }
            if (next is null) return false;
            if (ReferenceEquals(next, ancestor))
                return next.Render is { HasBox: true, Style: { } s } && ClipsOverflow(s) && s.Display != CssDisplay.Contents;
            cur = next;
        }
    }

    /// <summary>
    /// 上下文绘制序列中的一项：滚动容器 / 非滚动溢出裁剪层 / 层叠上下文提升为子层，<c>clip-path</c> 子树内联录制，
    /// 其余内联进当前内容段。常规流与负 / 0 / 正 z 项共用这条路径（<see cref="BuildContextPaintSequence"/> 已决定顺序）。
    /// </summary>
    void EmitItem(Element e, List<LayerDescription> pieces, ref DrawingContext run,
        float shiftX, float shiftY, ref int runIndex, long ownerId, Rect ownerBounds)
    {
        var b = e.Render;
        if (b is null || !b.HasBox) return;
        if (b.Kind == BoxKind.AnonymousText)
        {
            var parentStyle = e.Parent?.Render?.Style;
            if (parentStyle is not null && parentStyle.Visibility == CssVisibility.Visible)
                RecordParagraph(b, run, shiftX, shiftY);
            return;
        }
        if (b.Style is null || b.Style.Display == CssDisplay.None) return;
        if (b.EffectsInvisible || b.Style.Opacity <= 0) return;
        if (CreatesLayer(e))
        {
            FlushRun(pieces, ref run, ownerId, ref runIndex, ownerBounds);
            pieces.Add(BuildLayer(e, shiftX, shiftY, isRoot: false));
            return;
        }
        if (b.ClipPath is not null)
        {
            // clip-path：整棵子树内联录制，裁剪命令随内容进入内容段。
            RecordClipSubtree(e, run, shiftX, shiftY);
            return;
        }
        RecordInlineElement(e, pieces, ref run, shiftX, shiftY, ref runIndex, ownerId, ownerBounds);
    }

    /// <summary>
    /// 不提升为层的元素（普通容器 / 非上下文的定位元素）：自身装饰、文本 / 替换内容、按文档顺序的子元素、轮廓依次录进当前内容段。
    /// 子元素中需要提升的仍会收尾内容段并作为子层进入 <paramref name="pieces"/>。
    /// </summary>
    void RecordInlineElement(Element e, List<LayerDescription> pieces, ref DrawingContext run,
        float shiftX, float shiftY, ref int runIndex, long ownerId, Rect ownerBounds)
    {
        var b = e.Render!;
        var s = b.Style!;
        if (!b.HasBox || s.Display == CssDisplay.None || b.EffectsInvisible || s.Opacity <= 0) return;

        bool visible = s.Visibility == CssVisibility.Visible;
        if (visible) BoxPainterPaintBox(b, s, run, shiftX, shiftY);
        if (visible)
        {
            if (b.Kind == BoxKind.Paragraph) RecordParagraph(b, run, shiftX, shiftY);
            else if (b.Kind == BoxKind.Replaced) RecordReplaced(b, s, run, shiftX, shiftY);
        }

        if (b.Kind is not (BoxKind.Paragraph or BoxKind.Replaced))
            RecordInlineChildren(e, pieces, ref run, shiftX, shiftY, ref runIndex, ownerId, ownerBounds);

        if (visible) RecordOutline(b, run, shiftX, shiftY);
    }

    void RecordInlineChildren(Element e, List<LayerDescription> pieces, ref DrawingContext run,
        float shiftX, float shiftY, ref int runIndex, long ownerId, Rect ownerBounds)
    {
        // 层叠项由所属层叠上下文统一绘制（CollectLayeredItems），常规流里不重复绘制。
        var sequence = RentOrderScratch();
        AppendFlowChildren(e, sequence);
        for (int i = 0; i < sequence.Count; i++)
            EmitItem(sequence[i], pieces, ref run, shiftX, shiftY, ref runIndex, ownerId, ownerBounds);
        ReturnOrderScratch(sequence);
    }

    /// <summary>
    /// <c>clip-path</c> 子树：整棵子树内联录制（不切分内容段）。按整帧路径的语义逐个元素录制：
    /// 变换 → clip-path → 组 → 装饰 → 溢出裁剪 → 层叠序列（负 z → 常规流 / 自身内容 → z 0 / auto → 正 z）→ 轮廓。
    /// 坐标按未滚动的绝对布局坐标录制（<see cref="RenderBox.Border"/> 加上祖先滚动平移
    /// <paramref name="shiftX"/>/<paramref name="shiftY"/>），由外层 ScrollLayer 平移回滚动后的位置；
    /// 带变换的元素把祖先滚动平移补偿进自己的变换（与提升为层的元素相同），内容改按滚动后的绝对坐标录制。
    /// </summary>
    void RecordClipSubtree(Element e, DrawingContext dc, float shiftX, float shiftY) =>
        PaintRaw(e, dc, shiftX, shiftY);

    void PaintRaw(Element e, DrawingContext dc, float shiftX, float shiftY)
    {
        var b = e.Render;
        if (b is null || !b.HasBox) return;
        if (b.Kind == BoxKind.AnonymousText)
        {
            RecordParagraphRaw(b, dc, shiftX, shiftY);
            return;
        }
        if (b.Style is not { } s) return;
        if (s.Display == CssDisplay.None || b.EffectsInvisible || s.Opacity <= 0) return;

        // 变换与祖先滚动平移不可交换：把平移补偿进变换的右侧，内容改按滚动后的绝对坐标录制；
        // 不带变换时内容按未滚动的绝对坐标录制，由外层 ScrollLayer 平移回来（与 BuildLayer 一致）。
        bool corrected = b.HasTransform && (shiftX != 0 || shiftY != 0);
        var transform = b.HasTransform ? b.Transform : Matrix3x2.Identity;
        if (corrected) transform *= Matrix3x2.CreateTranslation(shiftX, shiftY);
        float ix = corrected ? 0 : shiftX;
        float iy = corrected ? 0 : shiftY;

        var blend = ToBlendMode(s.MixBlendMode);
        bool group = s.Opacity < 1f || b.Filter is not null || blend != BlendMode.SrcOver || s.Isolation == CssIsolation.Isolate;
        bool clips = ClipsOverflow(s) && s.Display != CssDisplay.Contents;
        bool local = b.HasTransform || b.ClipPath is not null || group || clips;

        if (local) dc.Save();
        if (b.HasTransform) dc.Transform(transform);
        if (b.ClipPath is { } clip) dc.ClipPath(corrected ? clip : OffsetPath(clip, shiftX, shiftY));
        if (group)
            dc.PushLayer(new LayerOptions(ClampOpacity(s.Opacity), blend,
                b.Filter is not null ? b.ContentInk.Offset(ix, iy) : null, b.Filter));

        bool visible = s.Visibility == CssVisibility.Visible;
        if (visible) BoxPainterPaintBoxRaw(b, s, dc, ix, iy);

        // 自身溢出裁剪（滚动容器的视口 / overflow: clip）：只作用于内容与子层，不含自身装饰与轮廓。
        if (clips)
        {
            dc.Save();
            var pad = PaddingBox(e, ix, iy);
            if (pad.IsRect) dc.ClipRect(pad.Rect);
            else dc.ClipRoundRect(pad);
        }

        if (b.Kind is BoxKind.Paragraph or BoxKind.Replaced)
        {
            // 段落 / 替换元素没有按元素绘制的子节点（与 PaintContent 一致）。
            if (visible)
            {
                if (b.Kind == BoxKind.Paragraph) RecordParagraphRaw(b, dc, ix, iy);
                else RecordReplacedRaw(b, s, dc, ix, iy);
            }
        }
        else
        {
            var sequence = RentOrderScratch();
            // 内联录制：滚动容器不是层边界；但非滚动的溢出裁剪层是边界，它的层叠后代必须就地收进它自己的
            // 裁剪范围（否则会被外层上下文收集、绕过它的裁剪，与整帧 ApplyClipChain 的结果不一致）。
            if (IsStackingContext(b) || CreatesClipLayer(e, b))
                BuildContextPaintSequence(e, sequence, scrollIsLayerBoundary: false, out _, out _);
            else AppendFlowChildren(e, sequence);
            for (int i = 0; i < sequence.Count; i++) PaintRaw(sequence[i], dc, ix, iy);
            ReturnOrderScratch(sequence);
        }

        if (clips) dc.Restore();

        if (visible && s.OutlineStyle is not (CssLineStyle.None or CssLineStyle.Hidden))
            BoxPainter.PaintOutline(dc, s, b.Border.Offset(ix, iy), _scale);

        if (group) dc.PopLayer();
        if (local) dc.Restore();
    }

    /// <summary>把路径平移（层内容按绝对布局坐标录制，clip-path 的路径位于滚动后的绝对坐标）。</summary>
    static VectorPath OffsetPath(VectorPath path, float dx, float dy)
    {
        if (dx == 0 && dy == 0) return path;
        var builder = new PathBuilder { FillRule = path.FillRule };
        foreach (var (verb, pts) in path.Segments())
        {
            switch (verb)
            {
                case PathVerb.Move: builder.MoveTo(pts[0].X + dx, pts[0].Y + dy); break;
                case PathVerb.Line: builder.LineTo(pts[0].X + dx, pts[0].Y + dy); break;
                case PathVerb.Quad: builder.QuadTo(new Point(pts[0].X + dx, pts[0].Y + dy), new Point(pts[1].X + dx, pts[1].Y + dy)); break;
                case PathVerb.Cubic:
                    builder.CubicTo(new Point(pts[0].X + dx, pts[0].Y + dy), new Point(pts[1].X + dx, pts[1].Y + dy),
                        new Point(pts[2].X + dx, pts[2].Y + dy));
                    break;
                case PathVerb.Close: builder.Close(); break;
            }
        }
        return builder.ToPath();
    }

    /// <summary>元素是否提升为独立层（滚动容器，非滚动溢出裁剪层，或建立层叠上下文且能用层描述表达其效果）。</summary>
    bool CreatesLayer(Element e)
    {
        var b = e.Render;
        if (b is null || b.Style is not { } s || e.Parent is null) return false;
        // 层描述模型没有 clip-path 字段；clip-path 元素（含滚动容器）一律内联录制（见 RecordClipSubtree），
        // 才能与整帧一致。滚动容器自身的内边距盒裁剪由内联路径施加。
        if (b.ClipPath is not null) return false;
        if (ScrollAxes(e) != 0) return true;
        // 非滚动的溢出裁剪（两轴都在 { visible, clip }，如 overflow: clip）：产出带 Clip 的内容层。
        // 不按盒类型限制：段落（含输入框）与替换元素同样需要裁剪（整帧 PaintContent 也不按 Kind 限制）。
        if (CreatesClipLayer(e, b)) return true;
        return IsStackingContext(b);
    }

    /// <summary>
    /// 非滚动的溢出裁剪（<c>overflow: clip</c> 等，两轴都在 { visible, clip }）：产出带 <see cref="LayerDescription.Clip"/>
    /// 的内容层。任意盒类型（容器 / 段落 / 替换元素）都适用；滚动容器另有 ScrollLayer（或内联视口）语义，不在此列。
    /// </summary>
    bool CreatesClipLayer(Element e, RenderBox b)
    {
        var s = b.Style;
        if (s is null || b.Kind is BoxKind.Inline or BoxKind.AnonymousText) return false;
        if (s.Display == CssDisplay.Contents || !ClipsOverflow(s)) return false;
        return ScrollAxes(e) == 0;
    }

    /// <summary>
    /// 层叠项的收集边界：与 <see cref="CreatesLayer"/> 共用一个判定。非内联录制时任何会建层的元素都是边界；
    /// 内联录制（clip-path 子树）里滚动容器保持「穿过」语义，非滚动溢出裁剪层同样是边界。
    /// </summary>
    bool IsCollectionBoundary(Element e, RenderBox b, bool scrollIsLayerBoundary) =>
        scrollIsLayerBoundary ? CreatesLayer(e) : CreatesClipLayer(e, b);

    /// <summary>把一段内容收尾成 <see cref="LayerKind.Content"/> 段；空段不产生节点（段索引照常推进以保持跨帧稳定）。</summary>
    static void FlushRun(List<LayerDescription> pieces, ref DrawingContext run, long elementId, ref int runIndex, Rect bounds)
    {
        var list = run.Finish();
        run = new DrawingContext();
        if (list.IsEmpty) return;
        pieces.Add(LayerDescription.CreateContent(SyntheticId(elementId, SyntheticRun, ++runIndex), bounds, list,
            CompositorProps.Identity));
    }

    /// <summary>把 <paramref name="pieces"/> 的一段包进带 Clip 的内容层（非滚动 overflow 裁剪的收集段）。</summary>
    static LayerDescription CreateClipSegment(long elementId, int index, Rect bounds, RoundRect clip,
        LayerReasons reasons, List<LayerDescription> pieces, int start, int count) =>
        LayerDescription.CreateContent(SyntheticId(elementId, SyntheticClip, index), bounds, content: null,
            CompositorProps.Identity, clip, reasons, pieces.GetRange(start, count));

    /// <summary>
    /// 合成层的稳定标识（内容段 / ScrollLayer 等非元素层）。用负值与元素层（正的元素 ID）区分；
    /// 位编码：低 20 位段索引（可容纳 1,048,575 段）、接着 4 位种类、其余为元素 ID。
    /// 段索引不再侵入种类位（旧编码在索引 ≥ 1024 时会与别的合成层 ID 冲突）。
    /// </summary>
    static LayerId SyntheticId(long elementId, int kind, int index) =>
        new(-(((elementId & 0x3FFFFFFFFFL) << 24) | ((long)(kind & 0xF) << 20) | (uint)(index & 0xFFFFF)));

    // ---------------------------------------------------------------- 内容录制

    /// <summary>记录一个元素自身的装饰（背景 / 边框 / 阴影 / 边框图片），不含内容与子元素。</summary>
    void RecordDecorations(RenderBox b, DrawingContext dc, float shiftX, float shiftY, bool isRoot)
    {
        var s = b.Style;
        if (s is null || s.Display == CssDisplay.Contents) return;
        if (isRoot)
        {
            // 根元素的背景铺满画布（与 PaintPass 一致：CSS 的画布背景传播）。
            var bg = s.ResolveColor(s.BackgroundColor);
            if (!bg.IsTransparent) dc.FillRect(new Rect(0, 0, _viewport.Width, _viewport.Height), bg);
        }
        if (s.Visibility == CssVisibility.Visible)
            BoxPainter.PaintBox(dc, s, b.Border.Offset(shiftX, shiftY), _scale, skipBackgroundColor: isRoot, LayerBackground(b, s, isRoot, shiftX, shiftY));
    }

    /// <summary>记录一个元素的轮廓（在内容与子元素之后）。</summary>
    void RecordOutline(RenderBox b, DrawingContext dc, float shiftX, float shiftY)
    {
        var s = b.Style;
        if (s is null || s.Display == CssDisplay.Contents) return;
        if (s.Visibility != CssVisibility.Visible) return;
        if (s.OutlineStyle is CssLineStyle.None or CssLineStyle.Hidden) return;
        BoxPainter.PaintOutline(dc, s, b.Border.Offset(shiftX, shiftY), _scale);
    }

    void BoxPainterPaintBox(RenderBox b, ComputedStyle s, DrawingContext dc, float shiftX, float shiftY) =>
        BoxPainter.PaintBox(dc, s, b.Border.Offset(shiftX, shiftY), _scale, skipBackgroundColor: false, LayerBackground(b, s, false, shiftX, shiftY));

    void BoxPainterPaintBoxRaw(RenderBox b, ComputedStyle s, DrawingContext dc, float shiftX, float shiftY) =>
        BoxPainter.PaintBox(dc, s, b.Border.Offset(shiftX, shiftY), _scale, skipBackgroundColor: false, LayerBackground(b, s, false, shiftX, shiftY));

    /// <summary>层描述录制的背景输入：与整帧路径相同的内容盒、图片与画布，但不按视口剔除图块（层内容按未滚动的坐标录制）。</summary>
    BackgroundContext LayerBackground(RenderBox b, ComputedStyle s, bool isRoot, float shiftX, float shiftY)
    {
        // 画布与根背景色的铺满矩形相同（RecordDecorations 按视口原点填充）
        var canvas = isRoot ? new Rect(0, 0, _viewport.Width, _viewport.Height) : (Rect?)null;
        var bg = new BackgroundContext(LocalContentRect(b), BackgroundImagesFor(b, s), new Rect(-1e7f, -1e7f, 2e7f, 2e7f), canvas);
        // background-clip: text：遮罩的字形与段落一样按祖先滚动平移录制
        return BoxPainter.HasTextClip(s) ? bg.WithTextMask(this, b, shiftX, shiftY) : bg;
    }

    void RecordParagraph(RenderBox b, DrawingContext dc, float shiftX, float shiftY) =>
        RecordParagraphRaw(b, dc, shiftX, shiftY);

    void RecordParagraphRaw(RenderBox b, DrawingContext dc, float shiftX, float shiftY)
    {
        var para = b.Paragraph;
        if (para is null) return;
        // 输入框复用整帧路径的输入绘制（选区 / 插入点 / 输入法组合下划线），不另写一份。
        if (b.Element is InputElement input && b.Style is { } style)
        {
            PaintInputCore(dc, b, style, para, input, shiftX, shiftY);
            return;
        }
        if (para.IsEmpty) return;
        var tl = para.Layout;
        var o = ContentOrigin(b);
        var origin = new Point(o.X + shiftX, o.Y + shiftY);
        tl.Layout(b.ContentWidth + TextParagraph.WidthSlack);
        tl.Paint(dc, origin);
    }

    void RecordReplaced(RenderBox b, ComputedStyle style, DrawingContext dc, float shiftX, float shiftY) =>
        RecordReplacedRaw(b, style, dc, shiftX, shiftY);

    void RecordReplacedRaw(RenderBox b, ComputedStyle style, DrawingContext dc, float shiftX, float shiftY)
    {
        var content = b.Replaced;
        if (content is null) return;
        PaintReplacedLocal(dc, content, b, style, shiftX, shiftY);
    }

    // ---------------------------------------------------------------- 小工具

    /// <summary>滚动容器的视口裁剪（内边距盒圆角），位于层局部坐标（绝对布局坐标 + 祖先滚动平移）。</summary>
    RoundRect PaddingBox(Element e, float shiftX, float shiftY)
    {
        var b = e.Render!;
        var s = b.Style!;
        var outer = BoxPainter.OuterShape(s, b.Border);
        var inner = BoxPainter.InnerShape(outer, BoxPainter.GetBorderWidths(s, _scale));
        if (shiftX == 0 && shiftY == 0) return inner;
        return new RoundRect(inner.Rect.Offset(shiftX, shiftY), inner.TopLeft, inner.TopRight, inner.BottomRight, inner.BottomLeft);
    }

    static float ClampOpacity(float value)
    {
        if (float.IsNaN(value)) return 1f;
        if (value <= 0f) return 0f;
        return value >= 1f ? 1f : value;
    }
}
