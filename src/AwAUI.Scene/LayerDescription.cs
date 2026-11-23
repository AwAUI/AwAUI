using System;
using System.Collections.Generic;
using AwAUI.Graphics;

namespace AwAUI.Scene;

/// <summary>
/// 通用层描述（design/18）：构建层树之前的原始数据——bounds、合成器属性、DisplayList 内容或子层、提升原因。
/// 由 UI 层的 Paint 阶段产生；<see cref="LayerTreeBuilder"/> 把它转换成不可变的 <see cref="LayerNode"/> 树。
/// </summary>
public sealed class LayerDescription
{
    readonly LayerDescription[] _children;
    readonly Point[] _snapPoints;

    /// <summary>
    /// 创建层描述。除 <paramref name="id"/>、<paramref name="kind"/> 与 <paramref name="bounds"/> 外的参数按层类型使用：
    /// <list type="bullet">
    /// <item><see cref="LayerKind.Content"/>：<paramref name="content"/>。</item>
    /// <item><see cref="LayerKind.Scroll"/>：<paramref name="contentSize"/>、<paramref name="snapPoints"/> 与子层。</item>
    /// <item><see cref="LayerKind.Effect"/>：<paramref name="filter"/>、<paramref name="blendMode"/>、<paramref name="mask"/> 与子层。</item>
    /// <item><see cref="LayerKind.Backdrop"/>：<paramref name="shape"/> 与 <paramref name="filter"/>。</item>
    /// <item><see cref="LayerKind.Surface"/>：<paramref name="surface"/>、<paramref name="fallback"/>。</item>
    /// </list>
    /// </summary>
    public LayerDescription(
        LayerId id,
        LayerKind kind,
        Rect bounds,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        DisplayList? content = null,
        IReadOnlyList<LayerDescription>? children = null,
        Filter? filter = null,
        BlendMode blendMode = BlendMode.SrcOver,
        RoundRect? mask = null,
        RoundRect? shape = null,
        Size? contentSize = null,
        IReadOnlyList<Point>? snapPoints = null,
        object? surface = null,
        DisplayList? fallback = null)
    {
        Id = id;
        Kind = kind;
        Bounds = bounds;
        Props = props ?? CompositorProps.Identity;
        Clip = clip;
        Reasons = reasons;
        Content = kind == LayerKind.Content ? content ?? DisplayList.Empty : content;
        Filter = filter;
        BlendMode = blendMode;
        Mask = mask;
        Shape = shape;
        ContentSize = contentSize ?? bounds.Size;
        Surface = surface;
        Fallback = fallback;

        if (children is null || children.Count == 0)
        {
            _children = System.Array.Empty<LayerDescription>();
        }
        else
        {
            _children = new LayerDescription[children.Count];
            for (int i = 0; i < children.Count; i++) _children[i] = children[i];
        }

        if (snapPoints is null || snapPoints.Count == 0)
        {
            _snapPoints = System.Array.Empty<Point>();
        }
        else
        {
            _snapPoints = new Point[snapPoints.Count];
            for (int i = 0; i < snapPoints.Count; i++) _snapPoints[i] = snapPoints[i];
        }
    }

    public LayerId Id { get; }
    public LayerKind Kind { get; }
    public Rect Bounds { get; }
    public CompositorProps Props { get; }
    public RoundRect? Clip { get; }
    public LayerReasons Reasons { get; }
    public DisplayList? Content { get; }
    public IReadOnlyList<LayerDescription> Children => _children;
    public Filter? Filter { get; }
    public BlendMode BlendMode { get; }
    public RoundRect? Mask { get; }
    public RoundRect? Shape { get; }
    public Size ContentSize { get; }
    public IReadOnlyList<Point> SnapPoints => _snapPoints;
    public object? Surface { get; }
    public DisplayList? Fallback { get; }

    /// <summary>内容层描述。</summary>
    public static LayerDescription CreateContent(
        LayerId id,
        Rect bounds,
        DisplayList? content = null,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        IReadOnlyList<LayerDescription>? children = null) =>
        new(id, LayerKind.Content, bounds, props, clip, reasons, content, children);

    /// <summary>滚动层描述；内容由子层提供。</summary>
    public static LayerDescription CreateScroll(
        LayerId id,
        Rect bounds,
        Size contentSize,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.Scroll,
        IReadOnlyList<LayerDescription>? children = null,
        IReadOnlyList<Point>? snapPoints = null) =>
        new(id, LayerKind.Scroll, bounds, props, clip, reasons, null, children,
            contentSize: contentSize, snapPoints: snapPoints);

    /// <summary>效果层描述（组透明度 / 滤镜 / 混合模式 / 遮罩）。</summary>
    public static LayerDescription CreateEffect(
        LayerId id,
        Rect bounds,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        IReadOnlyList<LayerDescription>? children = null,
        Filter? filter = null,
        BlendMode blendMode = BlendMode.SrcOver,
        RoundRect? mask = null) =>
        new(id, LayerKind.Effect, bounds, props, clip, reasons, null, children,
            filter: filter, blendMode: blendMode, mask: mask);

    /// <summary>背景滤镜层描述。</summary>
    public static LayerDescription CreateBackdrop(
        LayerId id,
        Rect bounds,
        RoundRect shape,
        Filter? filter = null,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.Backdrop,
        IReadOnlyList<LayerDescription>? children = null) =>
        new(id, LayerKind.Backdrop, bounds, props, clip, reasons, null, children,
            filter: filter, shape: shape);

    /// <summary>外部内容层描述。</summary>
    public static LayerDescription CreateSurface(
        LayerId id,
        Rect bounds,
        object? surface = null,
        DisplayList? fallback = null,
        CompositorProps? props = null,
        RoundRect? clip = null,
        LayerReasons reasons = LayerReasons.None,
        IReadOnlyList<LayerDescription>? children = null) =>
        new(id, LayerKind.Surface, bounds, props, clip, reasons, null, children,
            surface: surface, fallback: fallback);
}
