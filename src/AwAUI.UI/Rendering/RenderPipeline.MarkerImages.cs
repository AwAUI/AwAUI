using System;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Text;

namespace AwAUI.UI;

// list-style-image（CSS Lists 3 §3.1）：content: normal 的 ::marker 用图像代替 list-style-type 的文字。图像是标记段落里的一个占位
// （替换元素的默认对齐：底边在基线上），行内结束方向留 7px 间距（Chromium 的 kCMarkerPaddingPx，outside 与 inside 相同）；
// 图像不可用（加载中、失败、没有可用的 image-set 候选）时回退到 list-style-type 的文字（规范）。
// url() 经 ImageCache 登记（MarkerImageSlot，元素卸载或标记移除时释放）；加载完成后标记重新排版（标记盒的尺寸取决于图像）。
// 渐变没有固有尺寸：按 Chromium 的默认尺寸（字体上伸部的一半见方，这里近似为 0.45em）。
//
// 开启行内格式化（UseInlineFormatting）时并入匿名段落的 inside 图像标记同样是占位：它在段落开头（第 0 个占位，尺寸固定），
// 原子行内盒的占位排在它之后（TextParagraph 的前导占位，见 SetLayout）。
//
// 与 Chromium 的出入：SVG 图像的 currentColor 取黑色（与作为图片的 SVG 相同）。
internal sealed class MarkerImageSlot : IImageUser
{
    readonly RenderPipeline _pipeline;
    readonly Element _item;
    readonly GeneratedContentElement _marker;

    public MarkerImageSlot(RenderPipeline pipeline, Element item, GeneratedContentElement marker, string url)
    {
        _pipeline = pipeline;
        _item = item;
        _marker = marker;
        Url = url;
    }

    public string Url { get; }

    /// <summary>缓存项（构造之后立即登记；同步解码在登记时就完成，但不回调使用者）。</summary>
    public ImageEntry Entry { get; set; } = null!;

    /// <summary>SVG 按显示尺寸录制的列表（只缓存最近一个尺寸）。</summary>
    public DisplayList? SvgList;
    public float SvgW, SvgH;

    public void Release()
    {
        if (!Entry.Released) Entry.Cache.Release(Entry, this);
    }

    /// <summary>加载完成、换帧或重新加载：标记的尺寸可能改变，重新排版（动画换帧只重绘）。</summary>
    void IImageUser.OnContentChanged(bool layout) => _pipeline.OnMarkerImageChanged(_item, _marker, layout);
}

/// <summary>标记段落构建时实际使用的图像：内容（位图 / SVG）或渐变，以及显示尺寸（CSS px）与方向。</summary>
internal sealed class MarkerImageUse
{
    public MarkerImageUse(ImageContent? content, Gradient? gradient, ComputedStyle style, float width, float height, bool rtl)
    {
        Content = content;
        Gradient = gradient;
        Style = style;
        Width = width;
        Height = height;
        Rtl = rtl;
    }

    public ImageContent? Content { get; }
    public Gradient? Gradient { get; }

    /// <summary>列表项的样式（渐变的颜色与 image-rendering）。</summary>
    public ComputedStyle Style { get; }

    public float Width { get; }
    public float Height { get; }
    public bool Rtl { get; }

    public bool SameAs(MarkerImageUse? o) => o is not null && ReferenceEquals(Content, o.Content) && Equals(Gradient, o.Gradient)
        && Width == o.Width && Height == o.Height && Rtl == o.Rtl;
}

public sealed partial class RenderPipeline
{
    /// <summary>图像标记与其后内容之间的间距（px，Chromium 的 kCMarkerPaddingPx）。</summary>
    internal const float MarkerImagePadding = 7;

    /// <summary>
    /// 按列表项的 <c>list-style-image</c> 对账标记的图像登记：url（或 image-set 选中的 url）变化时释放旧的、登记新的。
    /// 没有图像且原本没有登记时不分配。
    /// </summary>
    void ReconcileMarkerImage(Element item, GeneratedContentElement m, ComputedStyle style)
    {
        var url = MarkerImageUrl(style);
        var slot = m.ListImage;
        if (slot is not null && (url is null || slot.Url != url || slot.Entry.Released || !ReferenceEquals(slot.Entry.Cache, _root?.Images)))
        {
            slot.Release();
            m.ListImage = slot = null;
        }
        if (url is null || slot is not null || _root?.Images is not { } cache) return;
        ImageSource source;
        try
        {
            source = ImageSource.FromUri(url);
        }
        catch (ArgumentException)
        {
            return;
        }
        var created = new MarkerImageSlot(this, item, m, url);
        created.Entry = cache.Acquire(source, created);
        m.ListImage = created;
    }

    /// <summary><c>list-style-image</c> 的 url（image-set 取选中的候选）；不是 url 时为 null。</summary>
    static string? MarkerImageUrl(ComputedStyle style)
    {
        var layers = style.ListStyleImage.Layers;
        return layers.Count > 0 ? BackgroundImageSet.UrlOf(layers[0])?.Url : null;
    }

    /// <summary>列表项是否设置了 <c>list-style-image</c>（不论是否可用）。</summary>
    static bool HasListImage(ComputedStyle style)
    {
        var layers = style.ListStyleImage.Layers;
        return layers.Count > 0 && layers[0] is not null;
    }

    /// <summary>图像加载完成 / 换帧：标记的段落按新的尺寸重建（换帧只重绘标记）。</summary>
    internal void OnMarkerImageChanged(Element item, GeneratedContentElement m, bool layout)
    {
        if (m.Render is null || !_markers.Contains(m)) return;
        if (layout) m.LayoutDirty = true;
        else m.PaintDirty = true;
        MarkerChanged(item, m);
    }

    /// <summary>
    /// 标记当前可用的图像（content: normal 的 ::marker 且列表项的 <c>list-style-image</c> 可显示）；不可用时为 null（按文字绘制）。
    /// </summary>
    MarkerImageUse? MarkerImageFor(GeneratedContentElement m)
    {
        if (m.Kind != Css.Selectors.PseudoElementKind.Marker || m.Render?.Style is not { } ms || ms.Content.Kind == CssContentKind.List) return null;
        if (m.Originating.Render?.Style is not { } item || !HasListImage(item)) return null;
        var image = item.ListStyleImage.Layers[0];
        double resolution = 1;
        if (image is ImageSet set)
        {
            if (set.Selected is not { } selected || selected is ImageSet) return null;
            image = selected;
            if (set.SelectedResolution > 0 && !double.IsInfinity(set.SelectedResolution)) resolution = set.SelectedResolution;
        }
        bool rtl = item.Direction == CssDirection.Rtl;
        if (image is Gradient g)
        {
            float d = Math.Max(1f / _scale, ms.FontSize * 0.45f);
            d = (float)Math.Round(d * _scale) / _scale;
            return SameUse(m, null, g, ms, d, d, rtl);
        }
        if (image is not UrlImage || m.ListImage is not { Entry: { Released: false, Content: { } content } }) return null;
        if (content.Vector is null && content.Bitmap is not { IsDisposed: false }) return null;
        var natural = content.NaturalSize;
        float w = (float)(natural.Width / resolution), h = (float)(natural.Height / resolution);
        if (!(w > 0) || !(h > 0) || w > 1e5f || h > 1e5f) return null;
        return SameUse(m, content, null, ms, w, h, rtl);
    }

    /// <summary>与上次构建时相同就复用对象（段落重建不必分配）。</summary>
    static MarkerImageUse SameUse(GeneratedContentElement m, ImageContent? content, Gradient? gradient, ComputedStyle style, float w, float h, bool rtl)
    {
        var use = new MarkerImageUse(content, gradient, style, w, h, rtl);
        return use.SameAs(m.ImageUse) && ReferenceEquals(m.ImageUse!.Style, style) ? m.ImageUse! : use;
    }

    /// <summary>段落构建：可用时以占位代替标记文字（并记下所用的图像），否则清掉记录、返回 false 由调用方加文字。</summary>
    bool TryAddMarkerImage(GeneratedContentElement m, ParagraphBuilder builder)
    {
        if (m.Kind != Css.Selectors.PseudoElementKind.Marker) return false;
        var use = MarkerImageFor(m);
        m.ImageUse = use;
        if (use is null) return false;
        builder.AddPlaceholder(new PlaceholderStyle(use.Width + MarkerImagePadding, use.Height));
        return true;
    }

    /// <summary>图像标记的占位尺寸（与 <see cref="TryAddMarkerImage"/> 的占位样式相同：底边在基线上）。</summary>
    static PlaceholderSize MarkerImageSize(MarkerImageUse use) => new(use.Width + MarkerImagePadding, use.Height);

    /// <summary>
    /// 复用整形结果重建的匿名段落：上次布局的第 0 个占位与图像标记的尺寸是否相同（图像加载完成等使尺寸变化时文本不变，
    /// 要据此判断度量变了）。
    /// </summary>
    static bool SameMarkerImageSlot(TextLayout previous, MarkerImageUse use)
    {
        if (previous.PlaceholderCount == 0) return false;
        var a = previous.GetPlaceholderStyle(0);
        var b = new PlaceholderStyle(use.Width + MarkerImagePadding, use.Height);
        return a.Width.Equals(b.Width) && a.Height.Equals(b.Height) && a.Baseline.Equals(b.Baseline) && a.Alignment == b.Alignment;
    }

    /// <summary>段落 <paramref name="b"/> 开头的图像标记（标记自己的段落，或承载 inside 标记的段落）；没有时为 null。</summary>
    GeneratedContentElement? ParagraphMarkerImage(RenderBox b)
    {
        var e = b.Element;
        if (e is GeneratedContentElement { Kind: Css.Selectors.PseudoElementKind.Marker } self) return self.ImageUse is not null ? self : null;
        if (_markers.Count == 0) return null;
        var m = InlineMarkerFor(e.Parent, e)
                ?? (GetMarker(e) is { Outside: false } own && ReferenceEquals(own.Host, e) ? own : null)
                ?? (e is GeneratedContentElement { Kind: Css.Selectors.PseudoElementKind.Before } before ? InlineMarkerFor(before.Originating, before) : null);
        return m?.ImageUse is not null ? m : null;
    }

    /// <summary>
    /// 在段落的第 0 个占位处画标记图像（段落局部坐标，与文字相同的原点；图像在行内起始一侧，另一侧是间距）。
    /// 动画图像上报可见性（含它的录制单元因此不做命中表缓存）。
    /// </summary>
    void PaintMarkerImage(DrawingContext dc, TextLayout tl, Point origin, GeneratedContentElement m)
    {
        var use = m.ImageUse!;
        if (tl.PlaceholderCount == 0) return;
        var slot = tl.GetPlaceholderRect(0);
        float x = use.Rtl ? slot.Right - use.Width : slot.X;
        var dst = new Rect(x, slot.Y, use.Width, use.Height);
        if (m.ListImage is { Entry: { Released: false } entry })
        {
            entry.Cache.NotePainted(entry);
            if (entry.Content?.Animation is not null) _paintSideEffectSerial++;
        }
        dc.Save();
        dc.Translate(origin.X, origin.Y);
        if (use.Gradient is { } g)
        {
            var brush = BoxPainter.CreateGradientBrush(use.Style, g, dst);
            if (brush is not null) dc.FillRect(dst, new Paint(brush));
        }
        else if (use.Content is { } content)
        {
            if (ImageContent.IsSvgEnabled && content.Vector is { } doc)
            {
                var slotRef = m.ListImage;
                DisplayList list;
                if (slotRef is not null && slotRef.SvgList is { } cached && slotRef.SvgW == use.Width && slotRef.SvgH == use.Height) list = cached;
                else
                {
                    list = doc.ToDisplayList(new Rect(0, 0, use.Width, use.Height), new AwAUI.Svg.SvgRenderOptions { CurrentColor = Color.Black });
                    if (slotRef is not null)
                    {
                        slotRef.SvgList = list;
                        slotRef.SvgW = use.Width;
                        slotRef.SvgH = use.Height;
                    }
                }
                dc.Translate(dst.X, dst.Y);
                dc.DrawDisplayList(list);
            }
            else if (content.Bitmap is { IsDisposed: false } bitmap)
            {
                ImagePainter.DrawBitmap(dc, bitmap, new Rect(0, 0, bitmap.Width, bitmap.Height), ObjectFitting.SnapToDevice(dst, _scale), use.Style.ImageRendering);
            }
        }
        dc.Restore();
    }
}
