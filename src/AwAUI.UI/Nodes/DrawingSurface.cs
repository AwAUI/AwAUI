using System;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.Text;

namespace AwAUI.UI;

/// <summary>布局测量阶段传给 <see cref="DrawingSurface.Measure"/> 的上下文（宽度约束、文本引擎、DPI 缩放与计算样式）。</summary>
public readonly struct DrawingSurfaceMeasureContext
{
    public DrawingSurfaceMeasureContext(in MeasureConstraints constraints, TextEngine textEngine, float scale, ComputedStyle? style)
    {
        Constraints = constraints;
        TextEngine = textEngine;
        Scale = scale;
        Style = style;
    }

    public MeasureConstraints Constraints { get; }
    public TextEngine TextEngine { get; }
    public float Scale { get; }
    public ComputedStyle? Style { get; }

    /// <summary>可用宽度（确定值返回像素数，min-content 返回 0，max-content 返回 <see cref="float.PositiveInfinity"/>）。</summary>
    public float AvailableWidth => Constraints.Width.Kind switch
    {
        AvailableSpaceKind.Definite => Constraints.Width.Value,
        AvailableSpaceKind.MinContent => 0f,
        _ => float.PositiveInfinity,
    };

    /// <summary>可用高度（确定值返回像素数，min-content 返回 0，max-content 返回 <see cref="float.PositiveInfinity"/>）。</summary>
    public float AvailableHeight => Constraints.Height.Kind switch
    {
        AvailableSpaceKind.Definite => Constraints.Height.Value,
        AvailableSpaceKind.MinContent => 0f,
        _ => float.PositiveInfinity,
    };
}

/// <summary>绘制阶段传给 <see cref="DrawingSurface.Draw"/> 的上下文。</summary>
public readonly struct DrawingSurfacePaintContext
{
    public DrawingSurfacePaintContext(DrawingContext drawingContext, Rect contentBox, TextEngine textEngine, ComputedStyle style, float scale)
    {
        DrawingContext = drawingContext;
        ContentBox = contentBox;
        TextEngine = textEngine;
        Style = style;
        Scale = scale;
    }

    public DrawingContext DrawingContext { get; }
    public Rect ContentBox { get; }
    public TextEngine TextEngine { get; }
    public ComputedStyle Style { get; }
    public float Scale { get; }
}

/// <summary>
/// 支持布局约束测量与按版本/命令式局部重绘的高性能自绘表面（标签 <c>canvas</c>）。
/// <para>
/// 与 <see cref="PaintSurface"/> 相比：
/// 1) <see cref="Measure"/> 在布局阶段直接接收容器的 <see cref="MeasureConstraints"/> 与 <see cref="TextEngine"/>，
///    适合流式折行 Markdown 段落、比例列宽表格与虚拟化视口，消除首帧测量抖动；
/// 2) 当 <see cref="AlwaysRepaint"/> 为 false（默认）且 <see cref="PaintVersion"/> 未变时，父组件重建不会触发重录，
///    便于代码编辑器将背景、文本、装饰、光标拆为独立图层，光标闪烁仅重绘光标层；
/// 3) 可通过 <see cref="DrawingSurfaceElement.InvalidatePaint()"/> / <see cref="DrawingSurfaceElement.InvalidateLayout"/> 跳过组件重建直接标脏。
/// </para>
/// </summary>
public sealed class DrawingSurface : ElementNode
{
    public DrawingSurface() { }

    public DrawingSurface(Action<DrawingSurfacePaintContext>? draw) => Draw = draw;

    /// <summary>自定义布局测量回调。为空时按固定 <see cref="Width"/> / <see cref="Height"/>（或 CSS 尺寸）布局。</summary>
    public Func<DrawingSurfaceMeasureContext, Size>? Measure { get; set; }

    /// <summary>可选基线计算（相对内容盒顶部，NaN 表示使用默认底边基线）。</summary>
    public Func<Size, float>? Baseline { get; set; }

    /// <summary>矢量与文本绘制回调，在 UI 线程绘制录制阶段执行。</summary>
    public Action<DrawingSurfacePaintContext>? Draw { get; set; }

    /// <summary>
    /// 可选分块绘制，设置时优先于 Draw。矩形与 ContentBox 同坐标系，自动裁剪到块内。
    /// 只绘制与区域相交的内容（包括描边和阴影）；移动时同时失效新旧区域。
    /// 依赖跨块背景采样、滤镜或非局部状态的内容应使用 Draw。
    /// </summary>
    public Action<DrawingSurfacePaintContext, Rect>? DrawTile { get; set; }

    /// <summary>分块边长（逻辑像素），默认 256。超大画布自动增大以限制缓存块数。</summary>
    public int TileSize { get; set; } = 256;

    /// <summary>可选固有宽度（仅在未提供 <see cref="Measure"/> 且 CSS 未指定宽度时生效）。</summary>
    public float? Width { get; set; }

    /// <summary>可选固有高度（仅在未提供 <see cref="Measure"/> 且 CSS 未指定高度时生效）。</summary>
    public float? Height { get; set; }

    /// <summary>绘制版本号：变化时（或 <see cref="Draw"/> 委托变更 / <see cref="AlwaysRepaint"/> 为 true）标脏重绘。</summary>
    public int PaintVersion { get; set; }

    /// <summary>布局版本号：变化时（或 <see cref="Measure"/> 委托变更）标脏重新测量与绘制。</summary>
    public int LayoutVersion { get; set; }

    /// <summary>是否在每次协调 Diff 时强制重绘（默认 false，按 <see cref="PaintVersion"/> 缓存以支持多图层独立失效）。</summary>
    public bool AlwaysRepaint { get; set; }

    /// <summary>是否自动裁剪到内容盒（默认 true）。</summary>
    public bool ClipToBounds { get; set; } = true;

    /// <summary>
    /// 声明绘制内容相对内容盒四边的溢出边距（逻辑像素，仅在 <see cref="ClipToBounds"/> 为 false 时生效）。
    /// 用于提前声明向内容盒外绘制的阴影、聚焦环或装饰范围，确保局部光栅化脏区、视口剔除与离屏图层边界准确无延迟；
    /// 即使未显式声明（或声明偏小），管线也会在录制期间自动追踪实际越界绘制范围并同步到墨迹与脏区。
    /// </summary>
    public Thickness PaintOverflow { get; set; }

    /// <summary>可选自定义文本输入客户端（IME），挂载到对应的 <see cref="Element.CustomTextInputClient"/>。</summary>
    public ITextInputClient? TextInputClient { get; set; }

    /// <summary>内容盒尺寸或 DPI 缩放比例变化时，在当前帧管线结束后于 UI 线程触发（去重）。</summary>
    public Action<Rect, float>? OnContentBoxChanged { get; set; }

    protected internal override Element CreateElement() => new DrawingSurfaceElement();

    protected internal override void Diff(ElementNode? oldNode, Element element)
    {
        base.Diff(oldNode, element);
        var old = (DrawingSurface?)oldNode;
        var e = (DrawingSurfaceElement)element;

        bool first = old is null;
        bool measureChanged = first || !ReferenceEquals(old!.Measure, Measure) || !ReferenceEquals(old.Baseline, Baseline)
            || old.LayoutVersion != LayoutVersion || old.Width != Width || old.Height != Height;
        bool drawChanged = first || AlwaysRepaint || !ReferenceEquals(old!.Draw, Draw)
            || old.PaintVersion != PaintVersion || old.ClipToBounds != ClipToBounds
            || old.PaintOverflow != PaintOverflow
            || !ReferenceEquals(old.DrawTile, DrawTile) || old.TileSize != TileSize;

        e.Configure(Measure, Baseline, Draw, DrawTile, TileSize, Width, Height, ClipToBounds, PaintOverflow, OnContentBoxChanged, measureChanged, drawChanged);
        if (first || !ReferenceEquals(old!.TextInputClient, TextInputClient))
            e.CustomTextInputClient = TextInputClient;
    }
}

/// <summary><see cref="DrawingSurface"/> 背后的保留元素，支持命令式局部失效与尺寸查询。</summary>
public sealed partial class DrawingSurfaceElement : ReplacedElement
{
    readonly SurfaceContent _content;
    readonly SurfaceMeasure _customMeasure;
    Func<DrawingSurfaceMeasureContext, Size>? _measureCallback;
    Func<Size, float>? _baselineCallback;
    Action<Rect, float>? _onContentBoxChanged;
    Rect _notifiedContentBox;
    float _notifiedScale;
    bool _hasNotifiedContentBox;
    float? _fixedWidth;
    float? _fixedHeight;
    int _measureVersion;
    int _appliedMeasureVersion = -1;

    public DrawingSurfaceElement() : base("canvas")
    {
        _content = new SurfaceContent(this);
        _customMeasure = new SurfaceMeasure(this);
    }

    /// <summary>最近一次绘制时的内容盒（逻辑像素，局部坐标尺寸）。</summary>
    public Rect LastContentBox => _content.LastContentBox;

    /// <summary>最近一次布局测量返回的尺寸。</summary>
    public Size LastMeasuredSize => _customMeasure.LastMeasuredSize;

    /// <summary>所属根管线的文本引擎（未挂接时为 null）。</summary>
    public TextEngine? TextEngine => Root?.TextEngine;

    /// <summary>声明的绘制溢出边距（逻辑像素）。</summary>
    public Thickness PaintOverflow => _content.DeclaredOverflow;

    /// <summary>直接标脏本图层重绘（不触发布局，不重建组件）。</summary>
    public void InvalidatePaint()
    {
        _content.Tiles?.InvalidateAll();
        MarkDirty(ElementDirtyFlags.Paint);
    }

    /// <summary>使与脏区相交的块失效；坐标系与 LastContentBox 相同。未开启分块时整面重绘。</summary>
    public void InvalidatePaint(Rect damage)
    {
        if (!damage.IsFinite) { InvalidatePaint(); return; }
        if (damage.IsEmpty) return;
        if (_content.Tiles is { } tiles && !tiles.Invalidate(damage)) return;
        MarkDirty(ElementDirtyFlags.Paint);
    }

    /// <summary>直接标脏本元素重新测量布局并重绘（不重建组件）。</summary>
    public void InvalidateLayout()
    {
        _content.Tiles?.InvalidateAll();
        _measureVersion++;
        MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    internal override bool UseReplacedLayout =>
        _measureCallback is null && (_fixedWidth.HasValue || _fixedHeight.HasValue);

    internal override LayoutMeasure GetLayoutMeasure(RenderPipeline pipeline) =>
        _measureCallback is not null ? _customMeasure : Measure;

    internal override bool UpdateMeasure(RenderPipeline pipeline, ReplacedContent? content, ComputedStyle? style)
    {
        _content.TextEngine = pipeline.TextEngine;
        if (_measureCallback is not null)
        {
            _customMeasure.TextEngine = pipeline.TextEngine;
            _customMeasure.Scale = pipeline.Scale;
            _customMeasure.Style = style;
            bool changed = _appliedMeasureVersion != _measureVersion;
            _appliedMeasureVersion = _measureVersion;
            return changed;
        }
        return Measure.Update(content, null, null, style?.AspectRatio ?? default);
    }

    internal void Configure(
        Func<DrawingSurfaceMeasureContext, Size>? measure,
        Func<Size, float>? baseline,
        Action<DrawingSurfacePaintContext>? draw,
        Action<DrawingSurfacePaintContext, Rect>? drawTile,
        int tileSize,
        float? width,
        float? height,
        bool clipToBounds,
        Thickness paintOverflow,
        Action<Rect, float>? onContentBoxChanged,
        bool measureChanged,
        bool drawChanged)
    {
        bool hadMeasure = _measureCallback is not null;
        bool oldUseReplaced = UseReplacedLayout;
        _measureCallback = measure;
        _baselineCallback = baseline;
        _onContentBoxChanged = onContentBoxChanged;
        _fixedWidth = width;
        _fixedHeight = height;
        _content.Draw = draw;
        if (drawTile is null) _content.Tiles = null;
        else
        {
            var tiles = _content.Tiles ??= new TileCache();
            tiles.Draw = drawTile;
            tiles.Size = Math.Max(1, tileSize);
            if (measureChanged || drawChanged) tiles.InvalidateAll();
        }
        _content.ClipToBounds = clipToBounds;
        _content.SetDeclaredOverflow(paintOverflow);
        if (clipToBounds || drawTile is not null) _content.ClearObservedOverflow();
        _content.Natural = new Size(Clean(width ?? 0f), Clean(height ?? 0f));

        if (measureChanged || hadMeasure != (measure is not null) || oldUseReplaced != UseReplacedLayout)
        {
            _measureVersion++;
            PropertyChanged("layout", ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
        }
        else if (drawChanged)
        {
            PropertyChanged("paint", ElementDirtyFlags.Paint);
        }
    }

    static float Clean(float value) =>
        value > 0 && !float.IsNaN(value) && !float.IsInfinity(value) ? Math.Min(value, 1e7f) : 0f;

    static float CleanOverflow(double value) =>
        value > 0 && double.IsFinite(value) ? (float)Math.Min(value, 1e6) : 0f;

    internal override ReplacedContent? GetContent(RenderPipeline pipeline)
    {
        _content.TextEngine = pipeline.TextEngine;
        return _content;
    }

    sealed class SurfaceMeasure : LayoutMeasure
    {
        readonly DrawingSurfaceElement _owner;
        public TextEngine? TextEngine;
        public float Scale = 1f;
        public ComputedStyle? Style;
        public Size LastMeasuredSize;

        public SurfaceMeasure(DrawingSurfaceElement owner) => _owner = owner;

        public override Size Measure(LayoutNode node, in MeasureConstraints constraints)
        {
            var cb = _owner._measureCallback;
            var te = TextEngine;
            if (cb is null || te is null) return default;
            var size = cb(new DrawingSurfaceMeasureContext(constraints, te, Scale, Style));
            size = new Size(Clean(size.Width), Clean(size.Height));
            LastMeasuredSize = size;
            return size;
        }

        public override float GetBaseline(LayoutNode node, Size contentSize) =>
            _owner._baselineCallback is { } cb ? cb(contentSize) : float.NaN;
    }

    sealed class SurfaceContent : ReplacedContent
    {
        readonly DrawingSurfaceElement _owner;
        public TextEngine? TextEngine;
        public Action<DrawingSurfacePaintContext>? Draw;
        public TileCache? Tiles;
        public bool ClipToBounds = true;
        public Thickness DeclaredOverflow;
        float _declaredL, _declaredT, _declaredR, _declaredB;
        float _observedL, _observedT, _observedR, _observedB;
        public Size Natural;
        public Rect LastContentBox;

        public SurfaceContent(DrawingSurfaceElement owner) => _owner = owner;

        public void SetDeclaredOverflow(Thickness value)
        {
            DeclaredOverflow = value;
            _declaredL = CleanOverflow(value.Left);
            _declaredT = CleanOverflow(value.Top);
            _declaredR = CleanOverflow(value.Right);
            _declaredB = CleanOverflow(value.Bottom);
        }

        public void ClearObservedOverflow() => _observedL = _observedT = _observedR = _observedB = 0f;

        internal override bool TracksOverflow => !ClipToBounds && Tiles is null;

        internal override bool TryGetPaintOverflow(out float left, out float top, out float right, out float bottom)
        {
            if (ClipToBounds || Tiles is not null)
            {
                left = top = right = bottom = 0f;
                return false;
            }
            left = MathF.Max(_declaredL, _observedL);
            top = MathF.Max(_declaredT, _observedT);
            right = MathF.Max(_declaredR, _observedR);
            bottom = MathF.Max(_declaredB, _observedB);
            return left > 0f || top > 0f || right > 0f || bottom > 0f;
        }

        internal override bool UpdateObservedOverflow(float left, float top, float right, float bottom)
        {
            float oldL = MathF.Max(_declaredL, _observedL);
            float oldT = MathF.Max(_declaredT, _observedT);
            float oldR = MathF.Max(_declaredR, _observedR);
            float oldB = MathF.Max(_declaredB, _observedB);

            _observedL = CleanOverflow(left);
            _observedT = CleanOverflow(top);
            _observedR = CleanOverflow(right);
            _observedB = CleanOverflow(bottom);

            float newL = MathF.Max(_declaredL, _observedL);
            float newT = MathF.Max(_declaredT, _observedT);
            float newR = MathF.Max(_declaredR, _observedR);
            float newB = MathF.Max(_declaredB, _observedB);

            return newL != oldL || newT != oldT || newR != oldR || newB != oldB;
        }

        public override Size NaturalSize => Natural;

        public override void Paint(DrawingContext dc, Rect contentBox, ComputedStyle style, float scale)
        {
            LastContentBox = contentBox;
            _owner.ScheduleContentBoxNotificationIfChanged(contentBox, scale);
            var draw = Draw;
            var te = TextEngine;
            if ((draw is null && Tiles is null) || te is null || contentBox.IsEmpty || !contentBox.IsFinite) return;
            bool clipped = ClipToBounds && BeginContentClip(dc, contentBox, style, _owner, needRect: true);
            try
            {
                var context = new DrawingSurfacePaintContext(dc, contentBox, te, style, scale);
                if (Tiles is { } tiles) tiles.Paint(in context);
                else draw!(context);
            }
            finally
            {
                if (clipped) dc.Restore();
            }
        }
    }

    internal void ScheduleContentBoxNotificationIfChanged(Rect contentBox, float scale)
    {
        var cb = _onContentBoxChanged;
        if (cb is null) return;
        if (_hasNotifiedContentBox
            && MathF.Abs(_notifiedContentBox.Width - contentBox.Width) < 0.01f
            && MathF.Abs(_notifiedContentBox.Height - contentBox.Height) < 0.01f
            && MathF.Abs(_notifiedScale - scale) < 0.001f)
            return;

        _hasNotifiedContentBox = true;
        _notifiedContentBox = contentBox;
        _notifiedScale = scale;

        EnqueueContentBoxNotification(contentBox, scale);
    }

    // 单独创建闭包，避免未订阅或尺寸未变时也为每次 Paint 分配捕获对象。
    void EnqueueContentBoxNotification(Rect contentBox, float scale) =>
        Root?.EnqueuePostFrame(() => _onContentBoxChanged?.Invoke(contentBox, scale));
}
