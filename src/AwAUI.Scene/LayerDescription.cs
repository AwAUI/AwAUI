using System;
using System.Collections.Generic;
using AwAUI.Graphics;

namespace AwAUI.Scene;

/// <summary>
/// 通用层描述基类（design/18，C# 15 封闭继承层次）：构建层树之前的原始数据——bounds、合成器属性、内容或子层、提升原因。
/// 由 UI 层的 Paint 阶段产生；<see cref="LayerTreeBuilder"/> 把它转换成不可变的 <see cref="LayerNode"/> 树。
/// 直接子类固定为 <see cref="ContentLayerDescription"/>、<see cref="ScrollLayerDescription"/>、
/// <see cref="EffectLayerDescription"/>、<see cref="BackdropLayerDescription"/> 与 <see cref="SurfaceLayerDescription"/>。
/// </summary>
public closed class LayerDescription
{
    readonly LayerDescription[] _children;

    protected LayerDescription(
        LayerId id,
        Rect bounds,
        CompositorProps? props,
        RoundRect? clip,
        LayerReasons reasons,
        IReadOnlyList<LayerDescription>? children)
    {
        Id = id;
        Bounds = bounds;
        Props = props ?? CompositorProps.Identity;
        Clip = clip;
        Reasons = reasons;

        if (children is null || children.Count == 0)
        {
            _children = Array.Empty<LayerDescription>();
        }
        else
        {
            _children = new LayerDescription[children.Count];
            for (int i = 0; i < children.Count; i++) _children[i] = children[i];
        }
    }

    public LayerId Id { get; }
    public Rect Bounds { get; }
    public CompositorProps Props { get; }
    public RoundRect? Clip { get; }
    public LayerReasons Reasons { get; }
    public IReadOnlyList<LayerDescription> Children => _children;

    /// <summary>内容层描述。</summary>
    public static ContentLayerDescription CreateContent(
        LayerId id,
        Rect bounds,
        DisplayList? content = null,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        IReadOnlyList<LayerDescription>? children = null) =>
        new(id, bounds, content, props, clip, reasons, children);

    /// <summary>滚动层描述；内容由子层提供。</summary>
    public static ScrollLayerDescription CreateScroll(
        LayerId id,
        Rect bounds,
        Size contentSize,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.Scroll,
        IReadOnlyList<LayerDescription>? children = null,
        IReadOnlyList<Point>? snapPoints = null) =>
        new(id, bounds, contentSize, props, clip, reasons, children, snapPoints);

    /// <summary>效果层描述（组透明度 / 滤镜 / 混合模式 / 遮罩）。</summary>
    public static EffectLayerDescription CreateEffect(
        LayerId id,
        Rect bounds,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        IReadOnlyList<LayerDescription>? children = null,
        Filter? filter = null,
        BlendMode blendMode = BlendMode.SrcOver,
        RoundRect? mask = null) =>
        new(id, bounds, props, clip, reasons, children, filter, blendMode, mask);

    /// <summary>背景滤镜层描述。</summary>
    public static BackdropLayerDescription CreateBackdrop(
        LayerId id,
        Rect bounds,
        RoundRect shape,
        Filter? filter = null,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.Backdrop,
        IReadOnlyList<LayerDescription>? children = null) =>
        new(id, bounds, shape, filter, props, clip, reasons, children);

    /// <summary>外部内容层描述。</summary>
    public static SurfaceLayerDescription CreateSurface(
        LayerId id,
        Rect bounds,
        object? surface = null,
        DisplayList? fallback = null,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        IReadOnlyList<LayerDescription>? children = null) =>
        new(id, bounds, surface, fallback, props, clip, reasons, children);
}

/// <summary>内容层描述。</summary>
public sealed class ContentLayerDescription : LayerDescription
{
    public ContentLayerDescription(
        LayerId id,
        Rect bounds,
        DisplayList? content = null,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        IReadOnlyList<LayerDescription>? children = null)
        : base(id, bounds, props, clip, reasons, children)
    {
        Content = content ?? DisplayList.Empty;
    }

    public DisplayList Content { get; }
}

/// <summary>滚动层描述。</summary>
public sealed class ScrollLayerDescription : LayerDescription
{
    readonly Point[] _snapPoints;

    public ScrollLayerDescription(
        LayerId id,
        Rect bounds,
        Size contentSize,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.Scroll,
        IReadOnlyList<LayerDescription>? children = null,
        IReadOnlyList<Point>? snapPoints = null)
        : base(id, bounds, props, clip, reasons, children)
    {
        ContentSize = contentSize;
        if (snapPoints is null || snapPoints.Count == 0)
        {
            _snapPoints = Array.Empty<Point>();
        }
        else
        {
            _snapPoints = new Point[snapPoints.Count];
            for (int i = 0; i < snapPoints.Count; i++) _snapPoints[i] = snapPoints[i];
        }
    }

    public Size ContentSize { get; }
    public IReadOnlyList<Point> SnapPoints => _snapPoints;
}

/// <summary>效果层描述（组透明度 / 滤镜 / 混合模式 / 遮罩）。</summary>
public sealed class EffectLayerDescription : LayerDescription
{
    public EffectLayerDescription(
        LayerId id,
        Rect bounds,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        IReadOnlyList<LayerDescription>? children = null,
        Filter? filter = null,
        BlendMode blendMode = BlendMode.SrcOver,
        RoundRect? mask = null)
        : base(id, bounds, props, clip, reasons, children)
    {
        Filter = filter;
        BlendMode = blendMode;
        Mask = mask;
    }

    public Filter? Filter { get; }
    public BlendMode BlendMode { get; }
    public RoundRect? Mask { get; }
}

/// <summary>背景滤镜层描述。</summary>
public sealed class BackdropLayerDescription : LayerDescription
{
    public BackdropLayerDescription(
        LayerId id,
        Rect bounds,
        RoundRect shape,
        Filter? filter = null,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.Backdrop,
        IReadOnlyList<LayerDescription>? children = null)
        : base(id, bounds, props, clip, reasons, children)
    {
        Shape = shape;
        Filter = filter;
    }

    public RoundRect Shape { get; }
    public Filter? Filter { get; }
}

/// <summary>外部内容层描述。</summary>
public sealed class SurfaceLayerDescription : LayerDescription
{
    public SurfaceLayerDescription(
        LayerId id,
        Rect bounds,
        object? surface = null,
        DisplayList? fallback = null,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        IReadOnlyList<LayerDescription>? children = null)
        : base(id, bounds, props, clip, reasons, children)
    {
        Surface = surface;
        Fallback = fallback;
    }

    public object? Surface { get; }
    public DisplayList? Fallback { get; }
}
