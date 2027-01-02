using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using AwAUI.Graphics;

namespace AwAUI.Svg.Rendering;

/// <summary>画法来源（零装箱自定义 C# 15 Union）：固定值类型 <see cref="Paint"/>，或依赖 <c>currentColor</c> 的工厂。</summary>
[Union]
internal readonly struct PaintSource : IUnion
{
    const byte TagPaint = 1;
    const byte TagFactory = 2;

    readonly Paint _paint;
    readonly Func<Color, Paint>? _factory;
    readonly byte _tag;

    public PaintSource(Paint paint)
    {
        _paint = paint;
        _factory = null;
        _tag = TagPaint;
    }

    public PaintSource(Func<Color, Paint> factory)
    {
        _paint = default;
        _factory = factory;
        _tag = TagFactory;
    }

    public bool HasValue => _tag != 0;

    public object? Value => _tag switch
    {
        TagPaint => _paint,
        TagFactory => _factory,
        _ => null,
    };

    public bool TryGetValue(out Paint paint)
    {
        if (_tag == TagPaint) { paint = _paint; return true; }
        paint = default;
        return false;
    }

    public bool TryGetValue(out Func<Color, Paint> factory)
    {
        if (_tag == TagFactory) { factory = _factory!; return true; }
        factory = null!;
        return false;
    }
}

/// <summary>
/// 一个已解析的画法：固定的 <see cref="Paint"/>，或依赖调用方 currentColor 的工厂。
/// 工厂结果按颜色缓存最近一次（对象引用的原子替换，多线程绘制安全）。
/// </summary>
internal sealed class RenderPaint
{
    sealed class Cache
    {
        public Cache(Color color, Paint paint) { Color = color; Paint = paint; }
        public readonly Color Color;
        public readonly Paint Paint;
    }

    readonly PaintSource _source;
    Cache? _cache;

    public RenderPaint(Paint paint) => _source = paint;
    public RenderPaint(Func<Color, Paint> factory) => _source = factory;

    public bool DependsOnCurrentColor => _source is Func<Color, Paint>;

    public Paint Resolve(Color currentColor) => _source switch
    {
        Paint p => p,
        Func<Color, Paint> factory => ResolveDynamic(factory, currentColor),
        null => throw new InvalidOperationException("RenderPaint source is uninitialized."),
    };

    Paint ResolveDynamic(Func<Color, Paint> factory, Color currentColor)
    {
        var c = _cache;
        if (c != null && c.Color == currentColor) return c.Paint;
        var p = factory(currentColor);
        _cache = new Cache(currentColor, p);
        return p;
    }
}

/// <summary>渲染树封闭基类。全部在构建时确定，绘制时只发出命令。</summary>
internal closed class RenderNode
{
    /// <summary>节点自身坐标系 → 父坐标系。</summary>
    public Matrix3x2 Transform = Matrix3x2.Identity;

    /// <summary>视口裁剪（嵌套 svg / symbol），在 <see cref="Transform"/> 之后的坐标系中。</summary>
    public Rect? ClipRect;

    /// <summary>clip-path 解析出的裁剪路径，在 <see cref="Transform"/> 之后的坐标系中。</summary>
    public VectorPath? Clip;

    /// <summary>组不透明度；小于 1 时用离屏图层绘制。</summary>
    public float Opacity = 1f;

    /// <summary>滤镜链；非空时用离屏滤镜图层绘制（在 <see cref="Transform"/> 之后的局部坐标系中）。</summary>
    public Filter? Filter;

    /// <summary>依赖调用方 <c>currentColor</c> 的动态滤镜工厂；非空时优先于 <see cref="Filter"/>。</summary>
    public Func<Color, Filter>? DynamicFilter;

    /// <summary>滤镜输入范围（含视口裁剪，不含滤镜外扩与 <see cref="Clip"/>），在自身坐标系中。</summary>
    public Rect FilterInputBounds = Rect.Empty;

    /// <summary>几何包围盒（不含描边），在自身坐标系中。用于 objectBoundingBox。</summary>
    public Rect LocalBBox = Rect.Empty;

    /// <summary>绘制范围的保守估计（含描边与滤镜外扩），在父坐标系中。</summary>
    public Rect Bounds = Rect.Empty;

    public void Emit(DrawingContext dc, Color currentColor, SvgTextRenderer? textRenderer = null,
        EdgeCompensation edges = EdgeCompensation.None)
    {
        var filter = DynamicFilter != null ? DynamicFilter(currentColor) : Filter;
        if (filter is { IsEmpty: false })
        {
            bool outerState = !Transform.IsIdentity || Clip != null;
            if (outerState) dc.Save();
            if (!Transform.IsIdentity) dc.Transform(Transform);
            if (Clip != null) dc.ClipPath(Clip);
            Rect? inputBounds = FilterInputBounds.IsEmpty || !FilterInputBounds.IsFinite ? null : FilterInputBounds;
            dc.PushLayer(new LayerOptions(Opacity, BlendMode.SrcOver, inputBounds, filter));
            if (ClipRect is { } cr) dc.ClipRect(cr);
            EmitContent(dc, currentColor, textRenderer, edges);
            dc.PopLayer();
            if (outerState) dc.Restore();
            return;
        }

        bool layer = Opacity < 1f;
        bool state = !Transform.IsIdentity || ClipRect.HasValue || Clip != null;
        if (layer) dc.PushLayer(new LayerOptions(Opacity, BlendMode.SrcOver, Bounds.IsEmpty || !Bounds.IsFinite ? null : Bounds));
        else if (state) dc.Save();
        if (!Transform.IsIdentity) dc.Transform(Transform);
        if (ClipRect is { } r) dc.ClipRect(r);
        if (Clip != null) dc.ClipPath(Clip);
        EmitContent(dc, currentColor, textRenderer, edges);
        if (layer) dc.PopLayer();
        else if (state) dc.Restore();
    }

    protected abstract void EmitContent(DrawingContext dc, Color currentColor, SvgTextRenderer? textRenderer, EdgeCompensation edges);

    public bool DependsOnCurrentColor => DynamicFilter != null || ContentDependsOnCurrentColor;

    protected abstract bool ContentDependsOnCurrentColor { get; }
}

internal sealed class RenderGroup : RenderNode
{
    public RenderGroup(RenderNode[] children) => Children = children;

    public RenderNode[] Children { get; }

    protected override void EmitContent(DrawingContext dc, Color currentColor, SvgTextRenderer? textRenderer, EdgeCompensation edges)
    {
        foreach (var c in Children) c.Emit(dc, currentColor, textRenderer, edges);
    }

    protected override bool ContentDependsOnCurrentColor
    {
        get
        {
            foreach (var c in Children) if (c.DependsOnCurrentColor) return true;
            return false;
        }
    }
}

internal sealed class RenderShape : RenderNode
{
    public RenderShape(VectorPath path, RenderPaint? fill, RenderPaint? stroke, Stroke? strokeStyle, bool strokeFirst)
    {
        Path = path;
        Fill = fill;
        StrokePaint = stroke;
        StrokeStyle = strokeStyle;
        StrokeFirst = strokeFirst;
    }

    public VectorPath Path { get; }
    public RenderPaint? Fill { get; }
    public RenderPaint? StrokePaint { get; }
    public Stroke? StrokeStyle { get; }
    public bool StrokeFirst { get; }

    protected override void EmitContent(DrawingContext dc, Color currentColor, SvgTextRenderer? textRenderer, EdgeCompensation edges)
    {
        if (StrokeFirst) EmitStroke(dc, currentColor, edges);
        if (Fill != null) dc.FillPath(Path, Fill.Resolve(currentColor), edges);
        if (!StrokeFirst) EmitStroke(dc, currentColor, edges);
    }

    void EmitStroke(DrawingContext dc, Color currentColor, EdgeCompensation edges)
    {
        if (StrokePaint != null && StrokeStyle != null) dc.StrokePath(Path, StrokePaint.Resolve(currentColor), StrokeStyle, edges);
    }

    protected override bool ContentDependsOnCurrentColor =>
        Fill is { DependsOnCurrentColor: true } || StrokePaint is { DependsOnCurrentColor: true };
}

/// <summary>&lt;image&gt;：位图的源矩形画到目标矩形（都在自身坐标系中，preserveAspectRatio 已折算，slice 已裁成源矩形）。</summary>
internal sealed class RenderImage : RenderNode
{
    public RenderImage(Bitmap image, Rect source, Rect destination, ImageSampling sampling, float opacity)
    {
        Image = image;
        Source = source;
        Destination = destination;
        Sampling = sampling;
        ImageOpacity = opacity;
    }

    public Bitmap Image { get; }
    public Rect Source { get; }
    public Rect Destination { get; }
    public ImageSampling Sampling { get; }

    /// <summary>元素的 opacity 直接乘到图像上（单个图像不需要透明度组）。</summary>
    public float ImageOpacity { get; }

    protected override void EmitContent(DrawingContext dc, Color currentColor, SvgTextRenderer? textRenderer, EdgeCompensation edges) =>
        dc.DrawImage(Image, Source, Destination, Sampling, ImageOpacity);

    protected override bool ContentDependsOnCurrentColor => false;
}

internal sealed class RenderTextSpan
{
    public RenderTextSpan(
        string text,
        float? x,
        float? y,
        float dx,
        float dy,
        string fontFamily,
        float fontSize,
        int fontWeight,
        SvgFontStyle fontStyle,
        SvgTextAnchor textAnchor,
        SvgDominantBaseline dominantBaseline,
        float letterSpacing,
        SvgTextDecoration decoration,
        RenderPaint? fill,
        RenderPaint? stroke,
        Stroke? strokeStyle,
        float opacity)
    {
        Text = text;
        X = x;
        Y = y;
        Dx = dx;
        Dy = dy;
        FontFamily = fontFamily;
        FontSize = fontSize;
        FontWeight = fontWeight;
        FontStyle = fontStyle;
        TextAnchor = textAnchor;
        DominantBaseline = dominantBaseline;
        LetterSpacing = letterSpacing;
        Decoration = decoration;
        Fill = fill;
        Stroke = stroke;
        StrokeStyle = strokeStyle;
        Opacity = opacity;
    }

    public string Text { get; }
    public float? X { get; }
    public float? Y { get; }
    public float Dx { get; }
    public float Dy { get; }
    public string FontFamily { get; }
    public float FontSize { get; }
    public int FontWeight { get; }
    public SvgFontStyle FontStyle { get; }
    public SvgTextAnchor TextAnchor { get; }
    public SvgDominantBaseline DominantBaseline { get; }
    public float LetterSpacing { get; }
    public SvgTextDecoration Decoration { get; }
    public RenderPaint? Fill { get; }
    public RenderPaint? Stroke { get; }
    public Stroke? StrokeStyle { get; }
    public float Opacity { get; }

    public bool DependsOnCurrentColor =>
        Fill is { DependsOnCurrentColor: true } || Stroke is { DependsOnCurrentColor: true };
}

internal sealed class RenderText : RenderNode
{
    readonly SvgTextRenderer? _defaultRenderer;

    public RenderText(float x, float y, RenderTextSpan[] spans, SvgTextRenderer? defaultRenderer)
    {
        X = x;
        Y = y;
        Spans = spans;
        _defaultRenderer = defaultRenderer;
    }

    public float X { get; }
    public float Y { get; }
    public RenderTextSpan[] Spans { get; }

    protected override void EmitContent(DrawingContext dc, Color currentColor, SvgTextRenderer? textRenderer, EdgeCompensation edges)
    {
        var renderer = textRenderer ?? _defaultRenderer;
        if (renderer is null || Spans.Length == 0) return;
        var resolved = new SvgTextSpan[Spans.Length];
        for (int i = 0; i < Spans.Length; i++)
        {
            var s = Spans[i];
            resolved[i] = new SvgTextSpan(
                s.Text, s.X, s.Y, s.Dx, s.Dy,
                s.FontFamily, s.FontSize, s.FontWeight, s.FontStyle,
                s.TextAnchor, s.DominantBaseline, s.LetterSpacing, s.Decoration,
                s.Fill?.Resolve(currentColor),
                s.Stroke?.Resolve(currentColor),
                s.StrokeStyle,
                s.Opacity);
        }
        renderer.DrawText(dc, new SvgTextBlock(X, Y, resolved));
    }

    protected override bool ContentDependsOnCurrentColor
    {
        get
        {
            foreach (var s in Spans) if (s.DependsOnCurrentColor) return true;
            return false;
        }
    }
}
