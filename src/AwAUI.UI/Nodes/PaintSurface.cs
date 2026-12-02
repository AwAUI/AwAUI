using System;
using AwAUI.Css;
using AwAUI.Graphics;

namespace AwAUI.UI;

/// <summary>
/// Custom vector painting surface (tag <c>paint</c>): a replaced element whose content is supplied by
/// <see cref="Draw"/> instead of child nodes. The callback runs on the UI thread during paint recording and
/// receives the element's content box in local coordinates. It must only record drawing commands and must not
/// mutate the element tree or component state.
/// </summary>
public sealed class PaintSurface : ElementNode
{
    public PaintSurface() { }

    public PaintSurface(Action<DrawingContext, Rect>? draw) => Draw = draw;

    /// <summary>
    /// Records the element's vector content. Null paints nothing. Because a delegate does not describe immutable content,
    /// diffing this node invalidates the paint even when the same delegate instance is reused.
    /// </summary>
    public Action<DrawingContext, Rect>? Draw { get; set; }

    /// <summary>Optional intrinsic width in logical pixels when CSS does not specify a width.</summary>
    public float? Width { get; set; }

    /// <summary>Optional intrinsic height in logical pixels when CSS does not specify a height.</summary>
    public float? Height { get; set; }

    protected internal override Element CreateElement() => new PaintElement();

    protected internal override void Diff(ElementNode? oldNode, Element element)
    {
        base.Diff(oldNode, element);
        var old = (PaintSurface?)oldNode;
        var e = (PaintElement)element;
        e.SetDraw(Draw);
        if (old is null || old.Width != Width || old.Height != Height) e.SetNaturalSize(Width ?? 0, Height ?? 0);
    }
}

/// <summary>Element behind <see cref="PaintSurface"/>; implemented as a replaced element like <c>img</c> and <c>svg</c>.</summary>
internal sealed class PaintElement : ReplacedElement
{
    readonly PaintContent _content = new();

    public PaintElement() : base("paint") => _content.Owner = this;

    internal void SetDraw(Action<DrawingContext, Rect>? draw)
    {
        _content.Draw = draw;
        PropertyChanged("paint", ElementDirtyFlags.Paint);
    }

    internal void SetNaturalSize(float width, float height)
    {
        var size = new Size(Clean(width), Clean(height));
        if (_content.Size.Equals(size)) return;
        _content.Size = size;
        PropertyChanged("size", ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    static float Clean(float value) =>
        value > 0 && !float.IsNaN(value) && !float.IsInfinity(value) ? Math.Min(value, 1e7f) : 0;

    internal override ReplacedContent? GetContent(RenderPipeline pipeline) => _content;

    sealed class PaintContent : ReplacedContent
    {
        public PaintElement? Owner;
        public Action<DrawingContext, Rect>? Draw;
        public Size Size;

        public override Size NaturalSize => Size;

        public override void Paint(DrawingContext dc, Rect contentBox, ComputedStyle style, float scale)
        {
            var draw = Draw;
            if (draw is null || contentBox.Width <= 0 || contentBox.Height <= 0) return;
            bool clipped = BeginContentClip(dc, contentBox, style, Owner, needRect: true);
            try
            {
                draw(dc, contentBox);
            }
            finally
            {
                if (clipped) dc.Restore();
            }
        }
    }
}
