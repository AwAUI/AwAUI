using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using AwAUI.Graphics;

namespace AwAUI.Scene;

/// <summary>
/// 不可变的层树节点（design/18）。内容没有变化的子树在相邻两帧之间是同一个对象：合成器用引用相等判断
/// 「这一层要不要重新光栅化」，无需比较内容。
/// <para>
/// 坐标约定：<see cref="Bounds"/> 是本层局部坐标系中的内容范围；<see cref="CompositorProps.Transform"/> 把层局部坐标映射到父层坐标，
/// <see cref="Clip"/> 与 <see cref="CompositorProps.ScrollOffset"/> 都在层局部坐标系中解释。
/// 层的显示内容 = 自身内容（<see cref="ContentLayer.Content"/> 或 <see cref="SurfaceLayer.Fallback"/>）
/// 按 <see cref="CompositorProps.ScrollOffset"/> 平移后，再按子层顺序叠加子层。
/// </para>
/// </summary>
public abstract class LayerNode
{
    static readonly ReadOnlyCollection<LayerNode> s_emptyChildren = new(Array.Empty<LayerNode>());

    readonly ReadOnlyCollection<LayerNode> _children;

    protected LayerNode(
        LayerId id,
        Rect bounds,
        CompositorProps props,
        RoundRect? clip,
        LayerReasons reasons,
        IReadOnlyList<LayerNode>? children)
    {
        Id = id;
        Bounds = bounds;
        Props = props;
        Clip = clip;
        Reasons = reasons;

        if (children is null || children.Count == 0)
        {
            _children = s_emptyChildren;
        }
        else
        {
            var copy = new LayerNode[children.Count];
            for (int i = 0; i < children.Count; i++) copy[i] = children[i];
            _children = new ReadOnlyCollection<LayerNode>(copy);
        }
    }

    /// <summary>跨帧稳定的层标识。</summary>
    public LayerId Id { get; }

    /// <summary>本层局部坐标系下的内容范围。</summary>
    public Rect Bounds { get; }

    /// <summary>可由合成器独立驱动的属性。</summary>
    public CompositorProps Props { get; }

    /// <summary>本层局部坐标系中的裁剪形状；为空表示不裁剪。</summary>
    public RoundRect? Clip { get; }

    /// <summary>为什么成为独立的层（诊断用）。</summary>
    public LayerReasons Reasons { get; }

    /// <summary>子层；永远非空（可能为空数组）。</summary>
    public IReadOnlyList<LayerNode> Children => _children;

    /// <summary>层类型。</summary>
    public abstract LayerKind Kind { get; }

    /// <summary>深度优先查找具有指定标识的层；找不到时返回 null。</summary>
    public LayerNode? Find(LayerId id)
    {
        if (Id == id) return this;
        for (int i = 0; i < _children.Count; i++)
        {
            var found = _children[i].Find(id);
            if (found is not null) return found;
        }
        return null;
    }
}

/// <summary>内容层：一份 DisplayList（根层、带合成器动画 / will-change / 显式提升的元素）。可以再挂子层。</summary>
public sealed class ContentLayer : LayerNode
{
    public ContentLayer(
        LayerId id,
        Rect bounds,
        DisplayList? content = null,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        IReadOnlyList<LayerNode>? children = null)
        : base(id, bounds, props ?? CompositorProps.Identity, clip, reasons, children)
    {
        Content = content ?? DisplayList.Empty;
    }

    /// <summary>本层内容（局部坐标）。</summary>
    public DisplayList Content { get; }

    public override LayerKind Kind => LayerKind.Content;
}

/// <summary>滚动层：视口裁剪（<see cref="LayerNode.Clip"/>）+ 可滚动内容子层 + 滚动范围与吸附点。</summary>
public sealed class ScrollLayer : LayerNode
{
    static readonly ReadOnlyCollection<Point> s_emptySnapPoints = new(Array.Empty<Point>());

    readonly ReadOnlyCollection<Point> _snapPoints;

    public ScrollLayer(
        LayerId id,
        Rect bounds,
        Size contentSize,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.Scroll,
        IReadOnlyList<LayerNode>? children = null,
        IReadOnlyList<Point>? snapPoints = null)
        : base(id, bounds, props ?? CompositorProps.Identity, clip, reasons, children)
    {
        ContentSize = contentSize;
        if (snapPoints is null || snapPoints.Count == 0)
        {
            _snapPoints = s_emptySnapPoints;
        }
        else
        {
            var copy = new Point[snapPoints.Count];
            for (int i = 0; i < snapPoints.Count; i++) copy[i] = snapPoints[i];
            _snapPoints = new ReadOnlyCollection<Point>(copy);
        }
    }

    /// <summary>可滚动内容的总尺寸（逻辑像素）。</summary>
    public Size ContentSize { get; }

    /// <summary>吸附点（滚动偏移，逻辑像素）。</summary>
    public IReadOnlyList<Point> SnapPoints => _snapPoints;

    public override LayerKind Kind => LayerKind.Scroll;
}

/// <summary>效果层：组透明度、滤镜、混合模式、遮罩（design/18）。</summary>
public sealed class EffectLayer : LayerNode
{
    public EffectLayer(
        LayerId id,
        Rect bounds,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        IReadOnlyList<LayerNode>? children = null,
        Filter? filter = null,
        BlendMode blendMode = BlendMode.SrcOver,
        RoundRect? mask = null)
        : base(id, bounds, props ?? CompositorProps.Identity, clip, reasons, children)
    {
        Filter = filter;
        BlendMode = blendMode;
        Mask = mask;
    }

    /// <summary>作用于组内容的滤镜；为空表示没有。</summary>
    public Filter? Filter { get; }

    /// <summary>组与父表面的混合模式。</summary>
    public BlendMode BlendMode { get; }

    /// <summary>附加遮罩（局部坐标）；为空表示没有。</summary>
    public RoundRect? Mask { get; }

    public override LayerKind Kind => LayerKind.Effect;
}

/// <summary>背景滤镜层：读取背后的内容并施加滤镜（CSS <c>backdrop-filter</c>）。</summary>
public sealed class BackdropLayer : LayerNode
{
    public BackdropLayer(
        LayerId id,
        Rect bounds,
        RoundRect shape,
        Filter? filter = null,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.Backdrop,
        IReadOnlyList<LayerNode>? children = null)
        : base(id, bounds, props ?? CompositorProps.Identity, clip, reasons, children)
    {
        Shape = shape;
        Filter = filter;
    }

    /// <summary>背景滤镜作用的形状（局部坐标）。</summary>
    public RoundRect Shape { get; }

    /// <summary>滤镜；为空时本层没有视觉效果。</summary>
    public Filter? Filter { get; }

    public override LayerKind Kind => LayerKind.Backdrop;
}

/// <summary>外部内容层：原生表面、视频帧、DrawCustom 等逃生舱。</summary>
public sealed class SurfaceLayer : LayerNode
{
    public SurfaceLayer(
        LayerId id,
        Rect bounds,
        object? surface = null,
        DisplayList? fallback = null,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        IReadOnlyList<LayerNode>? children = null)
        : base(id, bounds, props ?? CompositorProps.Identity, clip, reasons, children)
    {
        Surface = surface;
        Fallback = fallback;
    }

    /// <summary>外部内容句柄（由平台层或自定义绘制方解释）。</summary>
    public object? Surface { get; }

    /// <summary>
    /// 外部内容的后备 DisplayList；为空表示本层什么都不画。
    /// 第一版软件合成器不解释 <see cref="Surface"/>，只绘制这份后备内容（没有后备时回退到压平重放，同样画不出外部表面）。
    /// </summary>
    public DisplayList? Fallback { get; }

    public override LayerKind Kind => LayerKind.Surface;
}
