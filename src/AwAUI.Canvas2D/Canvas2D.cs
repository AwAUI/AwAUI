using System;
using AwAUI.UI;

namespace AwAUI.Canvas2D;

/// <summary>
/// Declarative HTML5 Canvas 2D component built on <see cref="DrawingSurface"/> (design/34 Tier 2, D67).
/// Supports versioned/imperative repainting, DPR-aware sizing, and full pointer/wheel/keyboard event forwarding.
/// </summary>
public sealed partial class Canvas2D : Component
{
    readonly Ref<Element> _surfaceRef = new();
    readonly Action<DrawingSurfacePaintContext> _drawCallback;
    Canvas2DContext? _reusableContext;

    public Canvas2D()
    {
        _drawCallback = OnPaintSurface;
    }

    public Canvas2D(Action<Canvas2DContext>? draw) : this()
    {
        Draw = draw;
    }

    /// <summary>Canvas 2D drawing callback invoked on the UI thread during paint recording.</summary>
    public Action<Canvas2DContext>? Draw { get; set; }

    /// <summary>Optional intrinsic width in logical pixels.</summary>
    public float? Width { get; set; }

    /// <summary>Optional intrinsic height in logical pixels.</summary>
    public float? Height { get; set; }

    /// <summary>CSS class list forwarded to the underlying <see cref="DrawingSurface"/>.</summary>
    public string? Class { get; set; }

    /// <summary>Inline CSS style forwarded to the underlying <see cref="DrawingSurface"/>.</summary>
    public StyleValue Style { get; set; }

    /// <summary>Paint version token; increment to re-record when <see cref="AlwaysRepaint"/> is false.</summary>
    public int PaintVersion { get; set; }

    /// <summary>When <c>true</c>, re-records on every parent reconciliation pass.</summary>
    public bool AlwaysRepaint { get; set; }

    /// <summary>Whether drawing is automatically clipped to the content box (default <c>true</c>).</summary>
    public bool ClipToBounds { get; set; } = true;

    /// <summary>Invoked after layout/paint whenever the content box size or DPI scale changes.</summary>
    public Action<Rect, float>? OnContentBoxChanged { get; set; }

    public Action<PointerEvent>? OnPointerDown { get; set; }
    public Action<PointerEvent>? OnPointerMove { get; set; }
    public Action<PointerEvent>? OnPointerUp { get; set; }
    public Action<PointerEvent>? OnPointerLeave { get; set; }
    public Action<WheelEvent>? OnWheel { get; set; }
    public Action<KeyEvent>? OnKeyDown { get; set; }

    /// <summary>Most recently painted content box in local logical pixels.</summary>
    public Rect LastContentBox => (_surfaceRef.Current as DrawingSurfaceElement)?.LastContentBox ?? Rect.Empty;

    /// <summary>Imperatively invalidates the canvas surface without rebuilding the parent component.</summary>
    public void InvalidateCanvas() => (_surfaceRef.Current as DrawingSurfaceElement)?.InvalidatePaint();

    protected override Node Build()
    {
        return new DrawingSurface
        {
            Ref = _surfaceRef,
            Class = Class,
            Style = Style,
            Width = Width,
            Height = Height,
            PaintVersion = PaintVersion,
            AlwaysRepaint = AlwaysRepaint,
            ClipToBounds = ClipToBounds,
            OnContentBoxChanged = OnContentBoxChanged,
            Draw = _drawCallback,
            OnPointerDown = OnPointerDown,
            OnPointerMove = OnPointerMove,
            OnPointerUp = OnPointerUp,
            OnPointerLeave = OnPointerLeave,
            OnWheel = OnWheel,
            OnKeyDown = OnKeyDown,
        };
    }

    void OnPaintSurface(DrawingSurfacePaintContext ctx)
    {
        var draw = Draw;
        if (draw is null) return;
        var dc = ctx.DrawingContext;
        bool translated = ctx.ContentBox.X != 0f || ctx.ContentBox.Y != 0f;
        if (translated)
        {
            dc.Save();
            dc.Translate(ctx.ContentBox.X, ctx.ContentBox.Y);
        }
        try
        {
            if (_reusableContext is null)
                _reusableContext = new Canvas2DContext(dc, ctx.TextEngine, ctx.ContentBox.Size, ctx.Scale);
            else
                _reusableContext.Rebind(dc, ctx.TextEngine, ctx.ContentBox.Size, ctx.Scale);
            draw(_reusableContext);
        }
        finally
        {
            if (translated) dc.Restore();
        }
    }
}
