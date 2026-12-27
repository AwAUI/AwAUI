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
    readonly Stack<LayerFrame> _layerFramePool = new();
    readonly Stack<List<LayerDescription>> _layerChildrenPool = new();
    readonly List<LayerItemSnapshot> _snapshotScratch = new();
    const int MaxPooledLayerFrames = 64;
    int _suppressLayerPush;

    LayerDescription? _layerTree;
    SceneFrame? _sceneFrame;
    SceneDiffResult? _lastSceneDiff;
    LayerTreeResult? _lastLayerTreeResult;
    bool _buildLayerTree = true;

    /// <summary>
    /// 是否在绘制阶段同步构建 <see cref="LayerDescriptionTree"/> / <see cref="SceneFrame"/> / <see cref="LastSceneDiff"/>（默认 true）。
    /// 直接渲染 <see cref="Frame"/>（<see cref="DisplayList"/>）而不使用场景合成器的宿主（如 <see cref="UIHost"/>）可将其关闭，
    /// 省去每帧的层边界记录、命令流切片复制、层树构建与差异计算以及常驻的上一帧 <see cref="SceneFrame"/> 内存。
    /// </summary>
    public bool BuildLayerTree
    {
        get => _buildLayerTree;
        set
        {
            if (_buildLayerTree == value) return;
            _buildLayerTree = value;
            if (!value)
            {
                _layerTree = null;
                _sceneFrame = null;
                _lastSceneDiff = null;
                _lastLayerTreeResult = null;
            }
        }
    }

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
    /// 合成出来的内容段（负 ID 的 <see cref="ContentLayerDescription"/>，见 <see cref="SyntheticId"/>）不计为层。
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
        if (layer is ScrollLayerDescription || layer.Id.Value > 0) count++;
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

    internal union LayerItemSnapshot(DisplayList, LayerDescription);

    // ---------------------------------------------------------------- 活动层栈

    enum LayerFrameKind : byte
    {
        Content,
        Scroll,
        Effect,
    }

    readonly record struct RawSliceItem(DrawingContext Dc, int StartByte, int EndByte, bool IsLocalUnit, Point UnitOrigin);

    [System.Runtime.CompilerServices.Union]
    readonly struct LayerItem : System.Runtime.CompilerServices.IUnion
    {
        const byte TagRaw = 1;
        const byte TagList = 2;
        const byte TagFrame = 3;
        const byte TagLayer = 4;

        readonly object? _obj;
        readonly Point _unitOrigin;
        readonly int _startByte;
        readonly int _endByte;
        readonly byte _tag;
        readonly bool _isLocalUnit;

        public LayerItem(RawSliceItem raw)
        {
            _tag = TagRaw;
            _obj = raw.Dc;
            _startByte = raw.StartByte;
            _endByte = raw.EndByte;
            _isLocalUnit = raw.IsLocalUnit;
            _unitOrigin = raw.UnitOrigin;
        }

        public LayerItem(DisplayList list)
        {
            _tag = TagList;
            _obj = list;
            _startByte = 0;
            _endByte = 0;
            _isLocalUnit = false;
            _unitOrigin = default;
        }

        public LayerItem(LayerFrame frame)
        {
            _tag = TagFrame;
            _obj = frame;
            _startByte = 0;
            _endByte = 0;
            _isLocalUnit = false;
            _unitOrigin = default;
        }

        public LayerItem(LayerDescription layer)
        {
            _tag = TagLayer;
            _obj = layer;
            _startByte = 0;
            _endByte = 0;
            _isLocalUnit = false;
            _unitOrigin = default;
        }

        public static implicit operator LayerItem(RawSliceItem v) => new(v);
        public static implicit operator LayerItem(DisplayList v) => new(v);
        public static implicit operator LayerItem(LayerFrame v) => new(v);
        public static implicit operator LayerItem(LayerDescription v) => new(v);

        public bool HasValue => _tag != 0;

        public object? Value => _tag switch
        {
            TagRaw => new RawSliceItem((DrawingContext)_obj!, _startByte, _endByte, _isLocalUnit, _unitOrigin),
            _ => _obj,
        };

        public bool TryGetValue(out RawSliceItem value)
        {
            if (_tag == TagRaw)
            {
                value = new RawSliceItem((DrawingContext)_obj!, _startByte, _endByte, _isLocalUnit, _unitOrigin);
                return true;
            }
            value = default;
            return false;
        }

        public bool TryGetValue(out DisplayList value)
        {
            if (_tag == TagList) { value = (DisplayList)_obj!; return true; }
            value = null!;
            return false;
        }

        public bool TryGetValue(out LayerFrame value)
        {
            if (_tag == TagFrame) { value = (LayerFrame)_obj!; return true; }
            value = null!;
            return false;
        }

        public bool TryGetValue(out LayerDescription value)
        {
            if (_tag == TagLayer) { value = (LayerDescription)_obj!; return true; }
            value = null!;
            return false;
        }
    }

    sealed class LayerFrame
    {
        public long ElementId;
        public LayerId Id;
        public LayerFrameKind Kind;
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
        public readonly List<(RoundRect? Clip, Matrix3x2 Transform)> WrapperClips = new();

        public readonly List<LayerItem> Items = new();
        public int RunIndex;

        public DrawingContext? ActiveDc;
        public int SegmentStartByte = -1;
        public bool IsLocalUnit;
        public Point UnitOrigin;
    }

    LayerFrame? CurrentLayer => _layerStack.Count > 0 ? _layerStack.Peek() : null;

    LayerFrame RentLayerFrame() => _layerFramePool.Count > 0 ? _layerFramePool.Pop() : new LayerFrame();

    void ReturnLayerFrame(LayerFrame frame)
    {
        frame.Items.Clear();
        frame.WrapperClips.Clear();
        frame.Filter = null;
        frame.PrefixDc = null;
        frame.PrefixList = null;
        frame.ActiveDc = null;
        frame.RunIndex = 0;
        frame.PrefixStartByte = -1;
        frame.PrefixEndByte = -1;
        frame.SegmentStartByte = -1;
        frame.IsClipWrapper = false;
        if (_layerFramePool.Count < MaxPooledLayerFrames)
            _layerFramePool.Push(frame);
    }

    List<LayerDescription> RentLayerChildren() => _layerChildrenPool.Count > 0 ? _layerChildrenPool.Pop() : new List<LayerDescription>();

    void ReturnLayerChildren(List<LayerDescription> list)
    {
        list.Clear();
        _layerChildrenPool.Push(list);
    }

    LayerFrame PushLayerFrame(
        long elementId,
        LayerId id,
        LayerFrameKind kind,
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
        var frame = RentLayerFrame();
        frame.ElementId = elementId;
        frame.Id = id;
        frame.Kind = kind;
        frame.Bounds = bounds;
        frame.Props = props;
        frame.Clip = clip;
        frame.Reasons = reasons;
        frame.Filter = filter;
        frame.BlendMode = blendMode;
        frame.ContentSize = contentSize;
        frame.PrefixDc = prefixDc;
        frame.PrefixStartByte = prefixStartByte;
        frame.PrefixEndByte = prefixEndByte;
        frame.PrefixList = null;
        frame.IsClipWrapper = isClipWrapper;
        frame.RunIndex = 0;
        frame.ActiveDc = dc;
        frame.SegmentStartByte = dc is not null ? startByte : -1;
        frame.IsLocalUnit = isLocalUnit;
        frame.UnitOrigin = unitOrigin;

        if (attachToParent && _layerStack.Count > 0)
        {
            var parent = _layerStack.Peek();
            FlushLayerSegment(parent);
            parent.Items.Add(frame);
        }
        _layerStack.Push(frame);
        return frame;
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
            frame.Items.Add(new RawSliceItem(dc, frame.SegmentStartByte, endByte, frame.IsLocalUnit, frame.UnitOrigin));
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
        frame.Items.Add(new RawSliceItem(dc, startByte, endByte, frame.IsLocalUnit, frame.UnitOrigin));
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
            if (items[i] is LayerFrame child)
            {
                MaterializeDrawingContextSlices(child, 0, dc, list);
                continue;
            }
            if (items[i] is not RawSliceItem raw || !ReferenceEquals(raw.Dc, dc)) continue;

            // 合并同一 DrawingContext 且同局部原点状态的相邻区间
            int j = i + 1;
            while (j < items.Count && items[j] is RawSliceItem next &&
                   ReferenceEquals(next.Dc, dc) &&
                   next.IsLocalUnit == raw.IsLocalUnit &&
                   next.UnitOrigin.Equals(raw.UnitOrigin))
            {
                j++;
            }

            DisplayList sliced = j == i + 1
                ? DisplayListSlicing.Slice(list, raw.StartByte, raw.EndByte)
                : SliceMergedIntervals(list, items, i, j);

            items[i] = sliced;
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
        {
            items[startIndex + k].TryGetValue(out RawSliceItem raw);
            intervals[k] = new CommandInterval(raw.StartByte, raw.EndByte);
        }
        return DisplayListSlicing.Slice(list, intervals);
    }

    LayerDescription BuildLayerDescription(LayerFrame frame)
    {
        try
        {
            bool hasChildLayers = false;
            int nonEmptyLists = 0;
            DisplayList? singleList = null;

            for (int i = 0; i < frame.Items.Count; i++)
            {
                switch (frame.Items[i])
                {
                    case LayerFrame or LayerDescription:
                        hasChildLayers = true;
                        break;
                    case DisplayList { IsEmpty: false } list:
                        nonEmptyLists++;
                        singleList = list;
                        break;
                }
            }

            DisplayList? ownContent = frame.PrefixList;
            if (frame.IsClipWrapper && frame.WrapperClips.Count > 0)
            {
                var childrenList = RentLayerChildren();
                try
                {
                    for (int i = 0; i < frame.Items.Count; i++)
                    {
                        switch (frame.Items[i])
                        {
                            case DisplayList { IsEmpty: false } l:
                                childrenList.Add(LayerDescription.CreateContent(
                                    SyntheticId(frame.ElementId, SyntheticRun, ++frame.RunIndex),
                                    frame.Bounds, l, CompositorProps.Identity));
                                break;
                            case LayerFrame childFrame:
                                childrenList.Add(BuildLayerDescription(childFrame));
                                break;
                            case LayerDescription builtLayer:
                                childrenList.Add(builtLayer);
                                break;
                        }
                    }

                    LayerDescription wrapped = null!;
                    for (int i = frame.WrapperClips.Count - 1; i >= 0; i--)
                    {
                        var (clip, transform) = frame.WrapperClips[i];
                        var id = i == 0 ? frame.Id : SyntheticId(frame.ElementId, SyntheticClip, i);
                        var reasons = clip is { IsRect: false } ? LayerReasons.ClipWithRadius : LayerReasons.None;
                        wrapped = LayerDescription.CreateContent(id, frame.Bounds, content: null,
                            CompositorProps.Identity.WithTransform(transform), clip, reasons, childrenList);
                        if (i > 0)
                        {
                            childrenList.Clear();
                            childrenList.Add(wrapped);
                        }
                    }
                    return wrapped;
                }
                finally
                {
                    ReturnLayerChildren(childrenList);
                }
            }
            if (frame.Kind == LayerFrameKind.Content && !hasChildLayers && nonEmptyLists == 0)
            {
                return LayerDescription.CreateContent(frame.Id, frame.Bounds, ownContent ?? DisplayList.Empty,
                    frame.Props, frame.Clip, frame.Reasons);
            }
            else if (frame.Kind == LayerFrameKind.Content && !hasChildLayers && nonEmptyLists == 1 && ownContent is null)
            {
                return LayerDescription.CreateContent(frame.Id, frame.Bounds, singleList ?? DisplayList.Empty,
                    frame.Props, frame.Clip, frame.Reasons);
            }

            var children = RentLayerChildren();
            try
            {
                for (int i = 0; i < frame.Items.Count; i++)
                {
                    switch (frame.Items[i])
                    {
                        case DisplayList { IsEmpty: false } list:
                            children.Add(LayerDescription.CreateContent(
                                SyntheticId(frame.ElementId, SyntheticRun, ++frame.RunIndex),
                                frame.Bounds, list, CompositorProps.Identity));
                            break;
                        case LayerFrame childFrame:
                            children.Add(BuildLayerDescription(childFrame));
                            break;
                        case LayerDescription builtLayer:
                            children.Add(builtLayer);
                            break;
                    }
                }

                return frame.Kind switch
                {
                    LayerFrameKind.Scroll => LayerDescription.CreateScroll(
                        frame.Id, frame.Bounds, frame.ContentSize, frame.Props, frame.Clip, frame.Reasons, children),
                    LayerFrameKind.Effect => LayerDescription.CreateEffect(
                        frame.Id, frame.Bounds, frame.Props, frame.Clip, frame.Reasons, children, frame.Filter, frame.BlendMode),
                    _ => LayerDescription.CreateContent(
                        frame.Id, frame.Bounds, ownContent, frame.Props, frame.Clip, frame.Reasons, children),
                };
            }
            finally
            {
                ReturnLayerChildren(children);
            }
        }
        finally
        {
            ReturnLayerFrame(frame);
        }
    }

    static bool HasChildLayerItems(List<LayerItem> items, int startIndex)
    {
        for (int i = startIndex; i < items.Count; i++)
        {
            if (items[i] is LayerFrame or LayerDescription)
                return true;
        }
        return false;
    }

    LayerItemSnapshot[] SnapshotUnitItems(LayerFrame frame, int startIndex)
    {
        var result = _snapshotScratch;
        result.Clear();
        try
        {
            for (int i = startIndex; i < frame.Items.Count; i++)
            {
                switch (frame.Items[i])
                {
                    case DisplayList { IsEmpty: false } list:
                        result.Add(list);
                        break;
                    case LayerFrame childFrame:
                    {
                        var built = BuildLayerDescription(childFrame);
                        frame.Items[i] = built;
                        result.Add(built);
                        break;
                    }
                    case LayerDescription builtLayer:
                        result.Add(builtLayer);
                        break;
                }
            }
            return result.Count == 0 ? Array.Empty<LayerItemSnapshot>() : result.ToArray();
        }
        finally
        {
            result.Clear();
        }
    }

    void ReplayUnitLayerCache(LayerFrame target, UnitLayerCache cache, RenderBox b)
    {
        float dx = b.CacheLocalOrigin ? b.Border.X - cache.Origin.X : 0;
        float dy = b.CacheLocalOrigin ? b.Border.Y - cache.Origin.Y : 0;
        bool offset = dx != 0 || dy != 0;

        for (int i = 0; i < cache.Items.Length; i++)
        {
            switch (cache.Items[i])
            {
                case DisplayList list:
                    if (offset)
                    {
                        var tmp = RentDrawingContext(64);
                        tmp.Translate(dx, dy);
                        tmp.DrawDisplayList(list);
                        list = tmp.Finish();
                        ReturnDrawingContext(tmp, 64);
                    }
                    target.Items.Add(list);
                    break;
                case LayerDescription layer:
                    if (offset) layer = OffsetLayerDescription(layer, dx, dy);
                    target.Items.Add(layer);
                    break;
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

        List<LayerDescription>? children = null;
        if (layer.Children.Count > 0)
        {
            children = RentLayerChildren();
            for (int i = 0; i < layer.Children.Count; i++)
                children.Add(OffsetLayerDescription(layer.Children[i], dx, dy));
        }

        try
        {
            return layer switch
            {
                ContentLayerDescription contentLayer => LayerDescription.CreateContent(
                    contentLayer.Id, bounds, OffsetDisplayList(contentLayer.Content, dx, dy), props, clip, contentLayer.Reasons, children),
                ScrollLayerDescription scrollLayer => LayerDescription.CreateScroll(
                    scrollLayer.Id, bounds, scrollLayer.ContentSize, props, clip, scrollLayer.Reasons, children, scrollLayer.SnapPoints),
                EffectLayerDescription effectLayer => LayerDescription.CreateEffect(
                    effectLayer.Id, bounds, props, clip, effectLayer.Reasons, children, effectLayer.Filter, effectLayer.BlendMode, effectLayer.Mask),
                BackdropLayerDescription backdropLayer => LayerDescription.CreateBackdrop(
                    backdropLayer.Id, bounds,
                    new RoundRect(backdropLayer.Shape.Rect.Offset(dx, dy), backdropLayer.Shape.TopLeft, backdropLayer.Shape.TopRight, backdropLayer.Shape.BottomRight, backdropLayer.Shape.BottomLeft),
                    backdropLayer.Filter, props, clip, backdropLayer.Reasons, children),
                SurfaceLayerDescription surfaceLayer => LayerDescription.CreateSurface(
                    surfaceLayer.Id, bounds, surfaceLayer.Surface,
                    surfaceLayer.Fallback is { } fb ? OffsetDisplayList(fb, dx, dy) : null,
                    props, clip, surfaceLayer.Reasons, children),
            };
        }
        finally
        {
            if (children is not null) ReturnLayerChildren(children);
        }
    }

    DisplayList OffsetDisplayList(DisplayList list, float dx, float dy)
    {
        if (list.IsEmpty) return list;
        var tmp = RentDrawingContext(64);
        tmp.Translate(dx, dy);
        tmp.DrawDisplayList(list);
        var shifted = tmp.Finish();
        ReturnDrawingContext(tmp, 64);
        return shifted;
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

    static void ExtractClipsFromSlice(DisplayList slice, List<(RoundRect? Clip, Matrix3x2 Transform)> output)
    {
        float tx = 0, ty = 0;
        var r = slice.GetReader();
        while (r.MoveNext())
        {
            switch (r.Op)
            {
                case DrawOp.Translate:
                    var translation = r.Read<Graphics.Commands.TranslateCmd>();
                    tx += translation.Dx;
                    ty += translation.Dy;
                    break;
                case DrawOp.Transform:
                    // 在本层裁剪后施加拉伸。后代裁剪继续使用累加平移后的坐标。
                    var transform = r.Read<Graphics.Commands.TransformCmd>().Matrix;
                    output.Add((null, Matrix3x2.CreateTranslation(-tx, -ty) * transform * Matrix3x2.CreateTranslation(tx, ty)));
                    break;
                case DrawOp.ClipRect:
                    var rect = r.Read<Graphics.Commands.ClipRectCmd>().Rect;
                    output.Add((new RoundRect(rect.Offset(tx, ty), 0), Matrix3x2.Identity));
                    break;
                case DrawOp.ClipRoundRect:
                    var rr = r.Read<Graphics.Commands.ClipRoundRectCmd>().Shape;
                    var clip = new RoundRect(rr.Rect.Offset(tx, ty), rr.TopLeft, rr.TopRight, rr.BottomRight, rr.BottomLeft);
                    output.Add((clip, Matrix3x2.Identity));
                    break;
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
