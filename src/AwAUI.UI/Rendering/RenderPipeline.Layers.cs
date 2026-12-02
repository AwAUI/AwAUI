using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Scene;

namespace AwAUI.UI;

/// <summary>
/// 绘制期层边界记录与 Scene 合成器集成（design/18，P0-1 第二期）。
/// <para>
/// 在 <see cref="PaintPass"/> 真实绘制时维护活动层栈（根层、层叠上下文、滚动容器、非滚动溢出裁剪层、
/// 效果组与外部裁剪链），直接从与 <see cref="Frame"/> 同源的命令流记录 <c>[startByte, endByte)</c> 区间并切片物化
/// <see cref="LayerDescription"/> 树，经 <see cref="LayerTreeBuilder"/> 跨帧结构共享并产出 <see cref="SceneFrame"/>
/// 与 <see cref="SceneDiffResult"/>。
/// </para>
/// </summary>
public sealed partial class RenderPipeline
{
    readonly LayerTreeBuilder _layerTreeBuilder = new();
    readonly Stack<LayerFrame> _layerStack = new();
    int _suppressLayerPush;

    LayerDescription? _layerTree;
    SceneFrame? _sceneFrame;
    SceneDiffResult? _lastSceneDiff;
    LayerTreeResult? _lastLayerTreeResult;

    // 合成层的种类（见 SyntheticId）。
    const int SyntheticRun = 1;
    const int SyntheticScroll = 2;
    const int SyntheticGroupContent = 3;
    const int SyntheticClip = 5;

    /// <summary>
    /// 最近一帧的层描述树（design/18）。还没有执行过帧时为 null。
    /// 在 <see cref="PaintPass"/> 中由绘制期层边界记录直接产出，与 <see cref="Frame"/> 同源。
    /// </summary>
    public LayerDescription? LayerDescriptionTree => _layerTree;

    /// <summary>最近一帧经 <see cref="LayerTreeBuilder"/> 构建的不可变场景帧（含跨帧结构共享与损伤）。</summary>
    public SceneFrame? SceneFrame => _sceneFrame;

    /// <summary>最近一帧与上一帧的 <see cref="SceneDiff.Compare"/> 差异结果。</summary>
    public SceneDiffResult? LastSceneDiff => _lastSceneDiff;

    /// <summary>最近一帧 <see cref="LayerTreeBuilder.Build"/> 的结果（含降级诊断与纹理内存估算）。</summary>
    public LayerTreeResult? LastLayerTreeResult => _lastLayerTreeResult;

    /// <summary>
    /// 层树中的层数（含根层；诊断用）。没有层树时为 0。
    /// 合成出来的内容段（负 ID 的 <see cref="LayerKind.Content"/>，见 <see cref="SyntheticId"/>）不计为层。
    /// </summary>
    public int LayerDescriptionCount
    {
        get
        {
            int count = 0;
            if (_layerTree is { } root) CountLayers(root, ref count);
            return count;
        }
    }

    static void CountLayers(LayerDescription layer, ref int count)
    {
        if (layer.Kind == LayerKind.Scroll || layer.Id.Value > 0) count++;
        var children = layer.Children;
        for (int i = 0; i < children.Count; i++) CountLayers(children[i], ref count);
    }

    // ---------------------------------------------------------------- 录制单元的层缓存

    internal sealed class UnitLayerCache
    {
        public UnitLayerCache(DisplayList forList, Point origin, LayerItemSnapshot[] items)
        {
            ForList = forList;
            Origin = origin;
            Items = items;
        }

        public DisplayList ForList { get; }
        public Point Origin { get; }
        public LayerItemSnapshot[] Items { get; }
    }

    internal readonly struct LayerItemSnapshot
    {
        public LayerItemSnapshot(DisplayList? content, LayerDescription? layer)
        {
            Content = content;
            Layer = layer;
        }

        public DisplayList? Content { get; }
        public LayerDescription? Layer { get; }
    }

    // ---------------------------------------------------------------- 活动层栈

    enum LayerItemKind : byte
    {
        RawSlice,
        MaterializedList,
        ChildFrame,
        BuiltLayer,
    }

    struct LayerItem
    {
        public LayerItemKind Kind;
        public DrawingContext? Dc;
        public int StartByte;
        public int EndByte;
        public bool IsLocalUnit;
        public Point UnitOrigin;
        public DisplayList? List;
        public LayerFrame? Frame;
        public LayerDescription? Layer;
    }

    sealed class LayerFrame
    {
        public long ElementId;
        public LayerId Id;
        public LayerKind Kind;
        public Rect Bounds;
        public CompositorProps Props;
        public RoundRect? Clip;
        public LayerReasons Reasons;
        public Filter? Filter;
        public BlendMode BlendMode;
        public Size ContentSize;
        public DrawingContext? PrefixDc;
        public int PrefixStartByte = -1;
        public int PrefixEndByte = -1;
        public DisplayList? PrefixList;
        public bool IsClipWrapper;
        public readonly List<RoundRect> WrapperClips = new();

        public readonly List<LayerItem> Items = new();
        public int RunIndex;

        public DrawingContext? ActiveDc;
        public int SegmentStartByte = -1;
        public bool IsLocalUnit;
        public Point UnitOrigin;
    }

    LayerFrame? CurrentLayer => _layerStack.Count > 0 ? _layerStack.Peek() : null;

    LayerFrame PushLayerFrame(
        long elementId,
        LayerId id,
        LayerKind kind,
        Rect bounds,
        CompositorProps props,
        RoundRect? clip,
        LayerReasons reasons,
        DrawingContext? dc,
        int startByte,
        Filter? filter = null,
        BlendMode blendMode = BlendMode.SrcOver,
        Size contentSize = default,
        bool attachToParent = true,
        bool isLocalUnit = false,
        Point unitOrigin = default,
        DrawingContext? prefixDc = null,
        int prefixStartByte = -1,
        int prefixEndByte = -1,
        bool isClipWrapper = false)
    {
        if (attachToParent && _layerStack.Count > 0)
        {
            var parent = _layerStack.Peek();
            FlushLayerSegment(parent);
            var child = new LayerFrame
            {
                ElementId = elementId,
                Id = id,
                Kind = kind,
                Bounds = bounds,
                Props = props,
                Clip = clip,
                Reasons = reasons,
                Filter = filter,
                BlendMode = blendMode,
                ContentSize = contentSize,
                PrefixDc = prefixDc,
                PrefixStartByte = prefixStartByte,
                PrefixEndByte = prefixEndByte,
                IsClipWrapper = isClipWrapper,
                ActiveDc = dc,
                SegmentStartByte = dc is not null ? startByte : -1,
                IsLocalUnit = isLocalUnit,
                UnitOrigin = unitOrigin,
            };
            parent.Items.Add(new LayerItem { Kind = LayerItemKind.ChildFrame, Frame = child });
            _layerStack.Push(child);
            return child;
        }

        var root = new LayerFrame
        {
            ElementId = elementId,
            Id = id,
            Kind = kind,
            Bounds = bounds,
            Props = props,
            Clip = clip,
            Reasons = reasons,
            Filter = filter,
            BlendMode = blendMode,
            ContentSize = contentSize,
            PrefixDc = prefixDc,
            PrefixStartByte = prefixStartByte,
            PrefixEndByte = prefixEndByte,
            IsClipWrapper = isClipWrapper,
            ActiveDc = dc,
            SegmentStartByte = dc is not null ? startByte : -1,
            IsLocalUnit = isLocalUnit,
            UnitOrigin = unitOrigin,
        };
        _layerStack.Push(root);
        return root;
    }

    LayerFrame PopLayerFrame(bool resumeParent = true)
    {
        var frame = _layerStack.Pop();
        FlushLayerSegment(frame);
        if (resumeParent && _layerStack.Count > 0)
        {
            var parent = _layerStack.Peek();
            if (parent.ActiveDc is { } dc)
                parent.SegmentStartByte = dc.CommandByteLength;
        }
        return frame;
    }

    static void FlushLayerSegment(LayerFrame frame)
    {
        if (frame.ActiveDc is not { } dc || frame.SegmentStartByte < 0) return;
        int endByte = dc.CommandByteLength;
        if (endByte > frame.SegmentStartByte)
        {
            frame.Items.Add(new LayerItem
            {
                Kind = LayerItemKind.RawSlice,
                Dc = dc,
                StartByte = frame.SegmentStartByte,
                EndByte = endByte,
                IsLocalUnit = frame.IsLocalUnit,
                UnitOrigin = frame.UnitOrigin,
            });
        }
        frame.SegmentStartByte = -1;
    }

    static void PauseLayerSegment(LayerFrame? frame)
    {
        if (frame is null) return;
        FlushLayerSegment(frame);
    }

    static void ResumeLayerSegment(LayerFrame? frame, DrawingContext? dc, bool isLocalUnit = false, Point unitOrigin = default)
    {
        if (frame is null) return;
        frame.ActiveDc = dc;
        frame.IsLocalUnit = isLocalUnit;
        frame.UnitOrigin = unitOrigin;
        frame.SegmentStartByte = dc is not null ? dc.CommandByteLength : -1;
    }

    void AppendRawSliceToCurrentLayer(DrawingContext dc, int startByte, int endByte)
    {
        if (endByte <= startByte || _layerStack.Count == 0) return;
        var frame = _layerStack.Peek();
        frame.Items.Add(new LayerItem
        {
            Kind = LayerItemKind.RawSlice,
            Dc = dc,
            StartByte = startByte,
            EndByte = endByte,
            IsLocalUnit = frame.IsLocalUnit,
            UnitOrigin = frame.UnitOrigin,
        });
    }

    // ---------------------------------------------------------------- 物化与构建

    void MaterializeDrawingContextSlices(LayerFrame frame, int itemStartIndex, DrawingContext dc, DisplayList list)
    {
        if (ReferenceEquals(frame.PrefixDc, dc) && frame.PrefixEndByte > frame.PrefixStartByte && frame.PrefixStartByte >= 0)
        {
            var slice = DisplayListSlicing.Slice(list, frame.PrefixStartByte, frame.PrefixEndByte);
            if (frame.IsClipWrapper)
            {
                ExtractClipsFromSlice(slice, frame.WrapperClips);
            }
            else
            {
                frame.PrefixList = slice;
            }
            frame.PrefixDc = null;
        }
        var items = frame.Items;
        for (int i = itemStartIndex; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Kind == LayerItemKind.ChildFrame && item.Frame is { } child)
            {
                MaterializeDrawingContextSlices(child, 0, dc, list);
                continue;
            }
            if (item.Kind != LayerItemKind.RawSlice || !ReferenceEquals(item.Dc, dc)) continue;

            // 合并同一 DrawingContext 且同局部原点状态的相邻区间
            int j = i + 1;
            while (j < items.Count && items[j].Kind == LayerItemKind.RawSlice &&
                   ReferenceEquals(items[j].Dc, dc) &&
                   items[j].IsLocalUnit == item.IsLocalUnit &&
                   items[j].UnitOrigin.Equals(item.UnitOrigin))
            {
                j++;
            }

            DisplayList sliced;
            if (j == i + 1)
            {
                sliced = DisplayListSlicing.Slice(list, item.StartByte, item.EndByte);
            }
            else
            {
                sliced = SliceMergedIntervals(list, items, i, j);
            }

            items[i] = new LayerItem { Kind = LayerItemKind.MaterializedList, List = sliced };
            if (j > i + 1)
            {
                items.RemoveRange(i + 1, j - i - 1);
            }
        }
    }

    static DisplayList SliceMergedIntervals(DisplayList list, List<LayerItem> items, int startIndex, int endIndex)
    {
        int count = endIndex - startIndex;
        var intervals = count <= 16 ? stackalloc CommandInterval[count] : new CommandInterval[count];
        for (int k = 0; k < count; k++)
            intervals[k] = new CommandInterval(items[startIndex + k].StartByte, items[startIndex + k].EndByte);
        return DisplayListSlicing.Slice(list, intervals);
    }

    LayerDescription BuildLayerDescription(LayerFrame frame)
    {
        bool hasChildLayers = false;
        int nonEmptyLists = 0;
        DisplayList? singleList = null;

        for (int i = 0; i < frame.Items.Count; i++)
        {
            var item = frame.Items[i];
            if (item.Kind is LayerItemKind.ChildFrame or LayerItemKind.BuiltLayer)
            {
                hasChildLayers = true;
            }
            else if (item.Kind == LayerItemKind.MaterializedList && item.List is { IsEmpty: false } list)
            {
                nonEmptyLists++;
                singleList = list;
            }
        }

        DisplayList? ownContent = frame.PrefixList;
        if (frame.IsClipWrapper && frame.WrapperClips.Count > 0)
        {
            var childrenList = new List<LayerDescription>(frame.Items.Count);
            for (int i = 0; i < frame.Items.Count; i++)
            {
                var item = frame.Items[i];
                switch (item.Kind)
                {
                    case LayerItemKind.MaterializedList:
                        if (item.List is { IsEmpty: false } l)
                            childrenList.Add(LayerDescription.CreateContent(
                                SyntheticId(frame.ElementId, SyntheticRun, ++frame.RunIndex),
                                frame.Bounds, l, CompositorProps.Identity));
                        break;
                    case LayerItemKind.ChildFrame:
                        childrenList.Add(BuildLayerDescription(item.Frame!));
                        break;
                    case LayerItemKind.BuiltLayer:
                        childrenList.Add(item.Layer!);
                        break;
                }
            }

            IReadOnlyList<LayerDescription> cur = childrenList;
            for (int i = frame.WrapperClips.Count - 1; i >= 0; i--)
            {
                var c = frame.WrapperClips[i];
                var id = i == 0 ? frame.Id : SyntheticId(frame.ElementId, SyntheticClip, i);
                var reasons = !c.IsRect ? LayerReasons.ClipWithRadius : LayerReasons.None;
                cur = new[] { LayerDescription.CreateContent(id, frame.Bounds, content: null, CompositorProps.Identity, c, reasons, cur) };
            }
            return cur[0];
        }
        if (frame.Kind == LayerKind.Content && !hasChildLayers && nonEmptyLists == 0)
        {
            return LayerDescription.CreateContent(frame.Id, frame.Bounds, ownContent ?? DisplayList.Empty,
                frame.Props, frame.Clip, frame.Reasons);
        }
        else if (frame.Kind == LayerKind.Content && !hasChildLayers && nonEmptyLists == 1 && ownContent is null)
        {
            return LayerDescription.CreateContent(frame.Id, frame.Bounds, singleList ?? DisplayList.Empty,
                frame.Props, frame.Clip, frame.Reasons);
        }

        var children = new List<LayerDescription>(frame.Items.Count);
        for (int i = 0; i < frame.Items.Count; i++)
        {
            var item = frame.Items[i];
            switch (item.Kind)
            {
                case LayerItemKind.MaterializedList:
                    if (item.List is { IsEmpty: false } list)
                    {
                        children.Add(LayerDescription.CreateContent(
                            SyntheticId(frame.ElementId, SyntheticRun, ++frame.RunIndex),
                            frame.Bounds, list, CompositorProps.Identity));
                    }
                    break;
                case LayerItemKind.ChildFrame:
                    children.Add(BuildLayerDescription(item.Frame!));
                    break;
                case LayerItemKind.BuiltLayer:
                    children.Add(item.Layer!);
                    break;
            }
        }

        return frame.Kind switch
        {
            LayerKind.Scroll => LayerDescription.CreateScroll(
                frame.Id, frame.Bounds, frame.ContentSize, frame.Props, frame.Clip, frame.Reasons, children),
            LayerKind.Effect => LayerDescription.CreateEffect(
                frame.Id, frame.Bounds, frame.Props, frame.Clip, frame.Reasons, children, frame.Filter, frame.BlendMode),
            _ => LayerDescription.CreateContent(
                frame.Id, frame.Bounds, ownContent, frame.Props, frame.Clip, frame.Reasons, children),
        };
    }

    static bool HasChildLayerItems(List<LayerItem> items, int startIndex)
    {
        for (int i = startIndex; i < items.Count; i++)
        {
            if (items[i].Kind is LayerItemKind.ChildFrame or LayerItemKind.BuiltLayer)
                return true;
        }
        return false;
    }

    LayerItemSnapshot[] SnapshotUnitItems(LayerFrame frame, int startIndex)
    {
        int count = frame.Items.Count - startIndex;
        var result = new List<LayerItemSnapshot>(count);
        for (int i = startIndex; i < frame.Items.Count; i++)
        {
            var item = frame.Items[i];
            switch (item.Kind)
            {
                case LayerItemKind.MaterializedList:
                    if (item.List is { IsEmpty: false } list)
                        result.Add(new LayerItemSnapshot(list, null));
                    break;
                case LayerItemKind.ChildFrame:
                {
                    var built = BuildLayerDescription(item.Frame!);
                    frame.Items[i] = new LayerItem { Kind = LayerItemKind.BuiltLayer, Layer = built };
                    result.Add(new LayerItemSnapshot(null, built));
                    break;
                }
                case LayerItemKind.BuiltLayer:
                    result.Add(new LayerItemSnapshot(null, item.Layer));
                    break;
            }
        }
        return result.ToArray();
    }

    void ReplayUnitLayerCache(LayerFrame target, UnitLayerCache cache, RenderBox b)
    {
        float dx = b.CacheLocalOrigin ? b.Border.X - cache.Origin.X : 0;
        float dy = b.CacheLocalOrigin ? b.Border.Y - cache.Origin.Y : 0;
        bool offset = dx != 0 || dy != 0;

        for (int i = 0; i < cache.Items.Length; i++)
        {
            var snap = cache.Items[i];
            if (snap.Content is { } list)
            {
                if (offset)
                {
                    var tmp = RentDrawingContext(64);
                    tmp.Translate(dx, dy);
                    tmp.DrawDisplayList(list);
                    list = tmp.Finish();
                    ReturnDrawingContext(tmp, 64);
                }
                target.Items.Add(new LayerItem { Kind = LayerItemKind.MaterializedList, List = list });
            }
            else if (snap.Layer is { } layer)
            {
                if (offset) layer = OffsetLayerDescription(layer, dx, dy);
                target.Items.Add(new LayerItem { Kind = LayerItemKind.BuiltLayer, Layer = layer });
            }
        }
    }

    LayerDescription OffsetLayerDescription(LayerDescription layer, float dx, float dy)
    {
        var bounds = layer.Bounds.Offset(dx, dy);
        RoundRect? clip = layer.Clip is { } c
            ? new RoundRect(c.Rect.Offset(dx, dy), c.TopLeft, c.TopRight, c.BottomRight, c.BottomLeft)
            : null;
        var props = layer.Props;
        if (!props.Transform.IsIdentity)
        {
            var t = Matrix3x2.CreateTranslation(-dx, -dy) * props.Transform * Matrix3x2.CreateTranslation(dx, dy);
            props = props.WithTransform(t);
        }

        DisplayList? content = layer.Content;
        if (content is { IsEmpty: false })
        {
            var tmp = RentDrawingContext(64);
            tmp.Translate(dx, dy);
            tmp.DrawDisplayList(content);
            content = tmp.Finish();
            ReturnDrawingContext(tmp, 64);
        }

        LayerDescription[]? children = null;
        if (layer.Children.Count > 0)
        {
            children = new LayerDescription[layer.Children.Count];
            for (int i = 0; i < children.Length; i++)
                children[i] = OffsetLayerDescription(layer.Children[i], dx, dy);
        }

        return layer.Kind switch
        {
            LayerKind.Scroll => LayerDescription.CreateScroll(
                layer.Id, bounds, layer.ContentSize, props, clip, layer.Reasons, children, layer.SnapPoints),
            LayerKind.Effect => LayerDescription.CreateEffect(
                layer.Id, bounds, props, clip, layer.Reasons, children, layer.Filter, layer.BlendMode, layer.Mask),
            _ => LayerDescription.CreateContent(
                layer.Id, bounds, content, props, clip, layer.Reasons, children),
        };
    }

    // ---------------------------------------------------------------- 判定与属性映射

    static LayerReasons ComputeContextReasons(RenderBox b, bool isRoot)
    {
        if (isRoot) return LayerReasons.Root;
        var s = b.Style!;
        var reasons = LayerReasons.None;
        if (s.Opacity < 1f) reasons |= LayerReasons.Opacity;
        if (b.Filter is not null) reasons |= LayerReasons.Filter;
        if (b.BackdropFilter is not null) reasons |= LayerReasons.Backdrop;
        if (!s.MaskImage.IsNone) reasons |= LayerReasons.Mask;
        if (WillChangeCreatesContext(s.WillChange)) reasons |= LayerReasons.WillChange;
        if (s.Position == CssPosition.Fixed) reasons |= LayerReasons.Fixed;
        else if (s.Position == CssPosition.Sticky) reasons |= LayerReasons.Sticky;
        return reasons;
    }

    /// <summary>
    /// 非滚动的溢出裁剪（<c>overflow: clip</c> 等，两轴都在 { visible, clip }）：产出带 <see cref="LayerDescription.Clip"/>
    /// 的内容层。任意盒类型（容器 / 段落 / 替换元素）都适用；滚动容器另有 ScrollLayer 语义，不在此列。
    /// </summary>
    static bool CreatesClipLayer(Element e, RenderBox b)
    {
        var s = b.Style;
        if (s is null || b.Kind is BoxKind.Inline or BoxKind.AnonymousText) return false;
        if (s.Display == CssDisplay.Contents || !ClipsOverflow(s)) return false;
        return ScrollAxes(e) == 0;
    }

    /// <summary>滚动容器或溢出裁剪的视口裁剪（内边距盒圆角），位于层局部坐标。</summary>
    RoundRect PaddingBox(Element e, float shiftX, float shiftY)
    {
        var b = e.Render!;
        var s = b.Style!;
        var outer = BoxPainter.OuterShape(s, b.Border);
        var inner = BoxPainter.InnerShape(outer, BoxPainter.GetBorderWidths(s, _scale));
        if (shiftX == 0 && shiftY == 0) return inner;
        return new RoundRect(inner.Rect.Offset(shiftX, shiftY), inner.TopLeft, inner.TopRight, inner.BottomRight, inner.BottomLeft);
    }

    static void ExtractClipsFromSlice(DisplayList slice, List<RoundRect> output)
    {
        float tx = 0, ty = 0;
        var r = slice.GetReader();
        while (r.MoveNext())
        {
            switch (r.Op)
            {
                case DrawOp.Translate:
                {
                    var t = r.Read<Graphics.Commands.TranslateCmd>();
                    tx += t.Dx;
                    ty += t.Dy;
                    break;
                }
                case DrawOp.ClipRect:
                {
                    var c = r.Read<Graphics.Commands.ClipRectCmd>();
                    output.Add(new RoundRect(c.Rect.Offset(tx, ty), 0));
                    break;
                }
                case DrawOp.ClipRoundRect:
                {
                    var c = r.Read<Graphics.Commands.ClipRoundRectCmd>();
                    var rr = c.Shape;
                    output.Add(new RoundRect(rr.Rect.Offset(tx, ty), rr.TopLeft, rr.TopRight, rr.BottomRight, rr.BottomLeft));
                    break;
                }
            }
        }
    }

    static LayerId SyntheticId(long elementId, int kind, int index) =>
        new(-(((elementId & 0x3FFFFFFFFFL) << 24) | ((long)(kind & 0xF) << 20) | (uint)(index & 0xFFFFF)));

    static float ClampOpacity(float value)
    {
        if (float.IsNaN(value)) return 1f;
        if (value <= 0f) return 0f;
        return value >= 1f ? 1f : value;
    }

    void FinalizeSceneFrame()
    {
        if (_layerTree is null)
        {
            _sceneFrame = null;
            _lastSceneDiff = null;
            _lastLayerTreeResult = null;
            return;
        }

        var treeResult = _layerTreeBuilder.Build(_layerTree, _scale);
        _lastLayerTreeResult = treeResult;

        var pixelViewport = PixelSize.FromSize(_viewport, _scale);
        var prevFrame = _sceneFrame;
        var currFrame = new SceneFrame(_frameVersion, pixelViewport, _scale, treeResult.Root);
        if (prevFrame is not null)
        {
            var diff = SceneDiff.Compare(prevFrame, currFrame);
            _lastSceneDiff = diff;
            currFrame = new SceneFrame(_frameVersion, pixelViewport, _scale, treeResult.Root, diff.Damage);
        }
        else
        {
            _lastSceneDiff = null;
        }
        _sceneFrame = currFrame;
    }
}
