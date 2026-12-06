using System;
using System.Runtime.CompilerServices;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;

namespace AwAUI.UI;

/// <summary>
/// 背景绘制的附加输入（盒绘制器只拿到边框盒，其余由绘制管线给出）。<see cref="Content"/> 相对边框盒原点（与位置无关，
/// 盒在局部坐标中绘制时原样使用）；<see cref="Cull"/> 与 <see cref="Canvas"/> 与传给盒绘制器的边框盒同一坐标空间。
/// </summary>
internal readonly struct BackgroundContext
{
    public BackgroundContext(Rect content, BackgroundImageSet? images, Rect cull, Rect? canvas = null,
        Rect? viewport = null, Point scrollOffset = default, bool isScrollContainer = false)
    {
        Content = content;
        HasContent = true;
        Images = images;
        Cull = cull;
        HasCull = true;
        Canvas = canvas ?? default;
        HasCanvas = canvas is not null;
        Viewport = viewport ?? default;
        HasViewport = viewport is not null;
        ScrollOffset = scrollOffset;
        IsScrollContainer = isScrollContainer;
        TextMask = null;
        TextMaskBox = null;
        TextMaskDx = TextMaskDy = 0;
    }

    BackgroundContext(in BackgroundContext o, Rect content, Rect cull, Rect canvas, Rect viewport, ITextMaskPainter? mask, RenderBox? maskBox, float maskDx, float maskDy)
    {
        Content = content;
        HasContent = o.HasContent;
        Images = o.Images;
        Cull = cull;
        HasCull = o.HasCull;
        Canvas = canvas;
        HasCanvas = o.HasCanvas;
        Viewport = viewport;
        HasViewport = o.HasViewport;
        ScrollOffset = o.ScrollOffset;
        IsScrollContainer = o.IsScrollContainer;
        TextMask = mask;
        TextMaskBox = maskBox;
        TextMaskDx = maskDx;
        TextMaskDy = maskDy;
    }

    /// <summary>内容盒（相对边框盒原点，通常已对齐设备像素）；<see cref="HasContent"/> 为 false 时按内边距盒处理。</summary>
    public Rect Content { get; }

    public bool HasContent { get; }

    /// <summary><c>url()</c> 图层（与 url() 边框图像）的已解码内容；null 时 url 图层不画。</summary>
    public BackgroundImageSet? Images { get; }

    /// <summary>
    /// 剔除矩形（绘制管线的视口剔除）：重复铺放时整块落在它之外的图块不录制。只按整块剔除、从不按它裁小图块，
    /// 所以录制结果在它覆盖的范围内与不剔除时逐像素相同。
    /// </summary>
    public Rect Cull { get; }

    public bool HasCull { get; }

    /// <summary>根元素：背景图层铺满画布（CSS 的画布背景传播），不受 <c>background-clip</c> 限制。</summary>
    public Rect Canvas { get; }

    public bool HasCanvas { get; }

    /// <summary>视口矩形（与边框盒同一坐标空间），供 <c>background-attachment: fixed</c> 作为定位区。</summary>
    public Rect Viewport { get; }

    public bool HasViewport { get; }

    /// <summary>元素自身已施加的滚动偏移（逻辑像素），供 <c>background-attachment: local</c> 偏移定位原点。</summary>
    public Point ScrollOffset { get; }

    /// <summary>元素是否为非根滚动容器：<c>background-attachment: local</c> 的绘制裁剪在滚动裁剪区（内边距盒）内。</summary>
    public bool IsScrollContainer { get; }

    /// <summary>
    /// <c>background-clip: text</c> 的文字遮罩：录制 <see cref="TextMaskBox"/> 及其在流后代的字形（不透明）。为 null 时 text 图层不画
    /// （行内盒的片段、层描述以外的调用方）。字形按绝对坐标录制，先平移 (<see cref="TextMaskDx"/>, <see cref="TextMaskDy"/>) 换到当前坐标空间。
    /// </summary>
    public ITextMaskPainter? TextMask { get; }

    public RenderBox? TextMaskBox { get; }

    /// <summary>绝对坐标 → 当前绘制坐标的平移（盒局部坐标时为负的边框盒原点，层描述录制时另加祖先滚动平移）。</summary>
    public float TextMaskDx { get; }

    public float TextMaskDy { get; }

    /// <summary>附上文字遮罩（只有 <c>background-clip</c> 含 text 的元素才需要；平移为绝对坐标到传给盒绘制器的坐标空间）。</summary>
    public BackgroundContext WithTextMask(ITextMaskPainter painter, RenderBox box, float dx = 0, float dy = 0) =>
        new(this, Content, Cull, Canvas, Viewport, painter, box, dx, dy);

    /// <summary>按边框盒原点在 (<paramref name="x"/>, <paramref name="y"/>) 处绘制：内容盒换到边框盒所在的坐标空间（剔除矩形、画布与视口本来就在其中）。</summary>
    public BackgroundContext At(float x, float y) =>
        x == 0 && y == 0 ? this : new(this, Content.Offset(x, y), Cull, Canvas, Viewport, TextMask, TextMaskBox, TextMaskDx, TextMaskDy);

    /// <summary>换到以 (<paramref name="x"/>, <paramref name="y"/>) 为原点的盒局部坐标：剔除矩形、画布、视口与文字遮罩的平移随之改变，内容盒本来就相对边框盒原点。</summary>
    public BackgroundContext LocalTo(float x, float y) =>
        new(this, Content, Cull.Offset(-x, -y), Canvas.Offset(-x, -y), Viewport.Offset(-x, -y), TextMask, TextMaskBox, TextMaskDx - x, TextMaskDy - y);
}

/// <summary><c>background-clip: text</c> 的遮罩录制者（<see cref="RenderPipeline"/>）。</summary>
internal interface ITextMaskPainter
{
    /// <summary>以不透明的颜色录制 <paramref name="box"/> 及其在流后代的字形；字形的绝对坐标先平移 (<paramref name="dx"/>, <paramref name="dy"/>)。</summary>
    void PaintTextMask(DrawingContext dc, RenderBox box, float dx, float dy);
}

internal static partial class BoxPainter
{
    /// <summary>一个图层（剔除之后）最多录制的图块数；超出的图块不画（病态的极小图块铺满巨大区域）。</summary>
    internal const int MaxTilesPerLayer = 16384;

    /// <summary>位图图块小于这个设备像素尺寸且连续重复时，拼成 k×k 的拼贴位图按块绘制，限制命令数。</summary>
    const float MinBlockDevicePixels = 64;

    /// <summary>拼贴位图每边的最大像素数。</summary>
    const int MaxMosaicSide = 1024;

    /// <summary>
    /// 背景色与背景图层（CSS Backgrounds 3 §3）：背景色按最底层图层的 <c>background-clip</c> 裁剪，图层自底向上绘制。
    /// <c>background-clip: text</c> 的图层（与按它裁剪的背景色）只画在文字字形内：连续的一段 text 图层画进一个离屏组，
    /// 再以 DstIn 合成文字遮罩（元素及其在流后代的字形）作为第二个组，组的范围是边框盒（规范：与边框盒求交）。
    /// 没有遮罩录制者（<see cref="BackgroundContext.TextMask"/> 为 null）时 text 图层不画。
    /// </summary>
    static void PaintBackground(DrawingContext dc, ComputedStyle s, in RoundRect outer, in BorderWidths widths, float scale,
        bool skipBackgroundColor, in BackgroundContext ctx)
    {
        var images = s.BackgroundImage;
        var clips = s.BackgroundClip;
        int n = Math.Max(1, images.Layers.Count);
        bool masked = ctx.TextMask is not null;
        bool isolateBlend = HasBackgroundBlendMode(s);
        if (isolateBlend)
        {
            // CSS Compositing 1 §5：背景层只在元素自身的背景隔离组内与下层背景混合，不与元素背后的外部画布混合
            var bounds = ctx.HasCanvas ? ctx.Canvas : outer.Rect;
            dc.PushLayer(new LayerOptions(1f, BlendMode.SrcOver, bounds));
        }
        bool group = false;
        if (!skipBackgroundColor)
        {
            var bg = s.ResolveColor(s.BackgroundColor);
            if (!bg.IsTransparent)
            {
                if (ctx.HasCanvas)
                {
                    dc.FillRect(ctx.Canvas, bg);
                }
                else
                {
                    var clip = clips.GetRepeated(n - 1);
                    if (clip == CssBackgroundClip.BorderBox) dc.FillRoundRect(outer, bg);
                    else if (clip == CssBackgroundClip.Text)
                    {
                        if (masked)
                        {
                            BeginTextClip(dc, outer, ref group);
                            dc.FillRoundRect(outer, bg);
                        }
                    }
                    else if (ClipShape(clip, outer, widths, ctx) is { } shape) dc.FillRoundRect(shape, bg);
                }
            }
        }
        if (images.IsNone)
        {
            EndTextClip(dc, outer, ctx, ref group);
            if (isolateBlend) dc.PopLayer();
            return;
        }
        var attachments = s.BackgroundAttachment;
        var blendModes = s.BackgroundBlendMode;
        for (int i = images.Layers.Count - 1; i >= 0; i--)
        {
            var image = images.Layers[i];
            if (image is null) continue;
            var attachment = attachments.Count > 0 ? attachments.GetRepeated(i) : CssBackgroundAttachment.Scroll;
            var blend = isolateBlend && blendModes.Count > 0
                ? RenderPipeline.ToBlendMode(blendModes.GetRepeated(i))
                : BlendMode.SrcOver;
            var clipKind = clips.GetRepeated(i);
            // CSS Backgrounds 3 §3.5：可滚动容器上的 local 背景绘制在滚动裁剪范围（内边距盒）内，不越界画到边框区
            if (attachment == CssBackgroundAttachment.Local && ctx.IsScrollContainer && clipKind == CssBackgroundClip.BorderBox)
                clipKind = CssBackgroundClip.PaddingBox;
            RoundRect clipShape;
            bool blendTextLayer = false;
            if (clipKind == CssBackgroundClip.Text)
            {
                if (!masked) continue;
                if (blend != BlendMode.SrcOver)
                {
                    EndTextClip(dc, outer, ctx, ref group);
                    blendTextLayer = true;
                }
                else
                {
                    BeginTextClip(dc, outer, ref group);
                }
                clipShape = ctx.HasCanvas ? new RoundRect(ctx.Canvas, 0) : outer;
            }
            else
            {
                EndTextClip(dc, outer, ctx, ref group);
                if (ctx.HasCanvas) clipShape = new RoundRect(ctx.Canvas, 0);
                else if (ClipShape(clipKind, outer, widths, ctx) is { } cs) clipShape = cs;
                else continue;
            }
            Rect area;
            if (attachment == CssBackgroundAttachment.Fixed)
            {
                // CSS Backgrounds 3 §3.6：fixed 时定位区为视口（初始包含块），忽略 background-origin
                area = ctx.HasViewport ? ctx.Viewport : (ctx.HasCanvas ? ctx.Canvas : outer.Rect);
            }
            else
            {
                area = BoxRect((CssBackgroundClip)s.BackgroundOrigin.GetRepeated(i), outer, widths, ctx);
                if (attachment == CssBackgroundAttachment.Local && (ctx.ScrollOffset.X != 0 || ctx.ScrollOffset.Y != 0))
                    area = area.Offset(-ctx.ScrollOffset.X, -ctx.ScrollOffset.Y);
            }
            if (blend != BlendMode.SrcOver)
            {
                var layerBounds = blendTextLayer ? outer.Rect : clipShape.Rect;
                dc.PushLayer(new LayerOptions(1f, blend, layerBounds));
                PaintLayer(dc, s, image, i, clipShape, area, scale, ctx);
                if (blendTextLayer)
                {
                    dc.PushLayer(new LayerOptions(1f, BlendMode.DstIn, outer.Rect));
                    ctx.TextMask!.PaintTextMask(dc, ctx.TextMaskBox!, ctx.TextMaskDx, ctx.TextMaskDy);
                    dc.PopLayer();
                }
                dc.PopLayer();
            }
            else
            {
                PaintLayer(dc, s, image, i, clipShape, area, scale, ctx);
            }
        }
        EndTextClip(dc, outer, ctx, ref group);
        if (isolateBlend) dc.PopLayer();
    }

    /// <summary>是否有任意非空背景图像层设置了非 <c>normal</c> 的 <c>background-blend-mode</c>。</summary>
    internal static bool HasBackgroundBlendMode(ComputedStyle s)
    {
        var images = s.BackgroundImage;
        if (images.IsNone) return false;
        var modes = s.BackgroundBlendMode;
        if (modes.Count == 0) return false;
        var layers = images.Layers;
        for (int i = 0; i < layers.Count; i++)
            if (layers[i] is not null && RenderPipeline.ToBlendMode(modes.GetRepeated(i)) != BlendMode.SrcOver) return true;
        return false;
    }

    /// <summary>是否有任意非空背景图像层设置了 <c>background-attachment: fixed</c>。</summary>
    internal static bool HasFixedAttachment(ComputedStyle s)
    {
        var images = s.BackgroundImage;
        if (images.IsNone) return false;
        var attachments = s.BackgroundAttachment;
        if (attachments.Count == 0) return false;
        var layers = images.Layers;
        for (int i = 0; i < layers.Count; i++)
            if (layers[i] is not null && attachments.GetRepeated(i) == CssBackgroundAttachment.Fixed) return true;
        return false;
    }

    /// <summary>是否有任意非空背景图像层设置了 <c>background-attachment: local</c>。</summary>
    internal static bool HasLocalAttachment(ComputedStyle s)
    {
        var images = s.BackgroundImage;
        if (images.IsNone) return false;
        var attachments = s.BackgroundAttachment;
        if (attachments.Count == 0) return false;
        var layers = images.Layers;
        for (int i = 0; i < layers.Count; i++)
            if (layers[i] is not null && attachments.GetRepeated(i) == CssBackgroundAttachment.Local) return true;
        return false;
    }

    /// <summary>是否有任何背景图层（或背景色所依据的最底层）按 <c>background-clip: text</c> 裁剪。</summary>
    internal static bool HasTextClip(ComputedStyle s)
    {
        var clips = s.BackgroundClip;
        for (int i = 0; i < clips.Count; i++)
            if (clips[i] == CssBackgroundClip.Text) return true;
        return false;
    }

    /// <summary>开始一段 text 图层：离屏组（范围为边框盒）。已在组内时什么也不做。</summary>
    static void BeginTextClip(DrawingContext dc, in RoundRect outer, ref bool group)
    {
        if (group) return;
        dc.PushLayer(new LayerOptions(1, BlendMode.SrcOver, outer.Rect));
        group = true;
    }

    /// <summary>结束一段 text 图层：以 DstIn 合成文字遮罩（组内只保留字形覆盖处），再合成整个组。</summary>
    static void EndTextClip(DrawingContext dc, in RoundRect outer, in BackgroundContext ctx, ref bool group)
    {
        if (!group) return;
        group = false;
        dc.PushLayer(new LayerOptions(1, BlendMode.DstIn, outer.Rect));
        ctx.TextMask!.PaintTextMask(dc, ctx.TextMaskBox!, ctx.TextMaskDx, ctx.TextMaskDy);
        dc.PopLayer();
        dc.PopLayer();
    }

    /// <summary>边框盒 / 内边距盒 / 内容盒的矩形（定位区）。</summary>
    static Rect BoxRect(CssBackgroundClip box, in RoundRect outer, in BorderWidths widths, in BackgroundContext ctx) => box switch
    {
        CssBackgroundClip.PaddingBox => InnerShape(outer, widths).Rect,
        CssBackgroundClip.ContentBox => ContentRect(outer, widths, ctx),
        _ => outer.Rect,
    };

    static Rect ContentRect(in RoundRect outer, in BorderWidths widths, in BackgroundContext ctx)
    {
        var padding = InnerShape(outer, widths).Rect;
        if (!ctx.HasContent) return padding;
        // 内容盒限制在内边距盒内（负尺寸按空处理）
        var c = ctx.Content;
        float l = Math.Max(padding.Left, Math.Min(padding.Right, c.Left)), t = Math.Max(padding.Top, Math.Min(padding.Bottom, c.Top));
        float r = Math.Max(l, Math.Min(padding.Right, c.Right)), b = Math.Max(t, Math.Min(padding.Bottom, c.Bottom));
        return Rect.FromLTRB(l, t, r, b);
    }

    /// <summary>
    /// 绘制区（<c>background-clip</c>）的形状：边框盒为外圆角矩形，内边距盒取内缘半径，内容盒的半径再减去内边距（不小于 0）。
    /// 区域为空时返回 null。
    /// </summary>
    static RoundRect? ClipShape(CssBackgroundClip clip, in RoundRect outer, in BorderWidths widths, in BackgroundContext ctx)
    {
        RoundRect shape;
        switch (clip)
        {
            case CssBackgroundClip.PaddingBox:
                shape = InnerShape(outer, widths);
                break;
            case CssBackgroundClip.ContentBox:
            {
                var c = ContentRect(outer, widths, ctx);
                if (outer.IsRect)
                {
                    shape = new RoundRect(c, 0);
                    break;
                }
                var o = outer.Rect;
                float l = c.Left - o.Left, t = c.Top - o.Top, r = o.Right - c.Right, b = o.Bottom - c.Bottom;
                static Size Shrink(Size s, float w, float h) => new(Math.Max(0, s.Width - w), Math.Max(0, s.Height - h));
                shape = new RoundRect(c, Shrink(outer.TopLeft, l, t), Shrink(outer.TopRight, r, t),
                    Shrink(outer.BottomRight, r, b), Shrink(outer.BottomLeft, l, b));
                break;
            }
            default:
                shape = outer;
                break;
        }
        return shape.Rect.Width > 0 && shape.Rect.Height > 0 ? shape : null;
    }

    // ------------------------------------------------------------ 图层

    /// <summary>一个轴上的铺放：第 k 个图块位于 <c>Origin + k × Step</c>，长 <c>Size</c>；不重复时只有 k = 0。</summary>
    readonly struct AxisTiling
    {
        public AxisTiling(double origin, double step, double size, bool repeats)
        {
            Origin = origin;
            Step = step;
            Size = size;
            Repeats = repeats;
        }

        public double Origin { get; }
        public double Step { get; }
        public double Size { get; }
        public bool Repeats { get; }

        /// <summary>相邻图块首尾相接（repeat / round）：右边缘取下一块的左边缘，对齐后不留缝也不重叠。</summary>
        public bool Contiguous => Repeats && Step == Size;

        /// <summary>与 [<paramref name="start"/>, <paramref name="end"/>) 相交的图块下标范围（first &gt; last 表示没有）。</summary>
        public void Range(double start, double end, out long first, out long last)
        {
            if (!Repeats)
            {
                bool hit = Origin < end && Origin + Size > start;
                first = 0;
                last = hit ? 0 : -1;
                return;
            }
            double f = Math.Floor((start - Size - Origin) / Step) + 1, l = Math.Ceiling((end - Origin) / Step) - 1;
            if (double.IsNaN(f) || double.IsNaN(l) || f > l) { first = 0; last = -1; return; }
            first = (long)Math.Max(-1e12, f);
            last = (long)Math.Min(1e12, l);
        }

        public AxisTiling Blocks(int k) => k <= 1 ? this : new AxisTiling(Origin, Step * k, Size * k, Repeats);
    }

    static void PaintLayer(DrawingContext dc, ComputedStyle s, CssImage image, int index, in RoundRect clip, Rect area, float scale, in BackgroundContext ctx)
    {
        // image-set()：画按设备像素比选中的候选，固有尺寸按其分辨率换算（2x 的图按一半尺寸铺放）
        double resolution = 1;
        if (image is ImageSet set)
        {
            if (set.Selected is not { } selected || selected is ImageSet) return;
            image = selected;
            if (set.SelectedResolution > 0 && !double.IsInfinity(set.SelectedResolution)) resolution = set.SelectedResolution;
        }
        ImageContent? content = null;
        var gradient = image as Gradient;
        float nw = 0, nh = 0;
        if (image is UrlImage url)
        {
            content = ctx.Images?.GetContent(url.Url);
            if (content is null || content.Vector is null && (content.Bitmap is not { IsDisposed: false })) return;
            var natural = content.NaturalSize;
            nw = (float)(natural.Width / resolution);
            nh = (float)(natural.Height / resolution);
            if (!(nw > 0) || !(nh > 0) || float.IsInfinity(nw) || float.IsInfinity(nh)) return;
        }
        else if (gradient is null) return; // 其他图像类型（尚不支持）不画

        var repeat = s.BackgroundRepeat.GetRepeated(index);
        if (!TileSize(s.BackgroundSize.GetRepeated(index), repeat, area, nw, nh, out float tw, out float th)) return;
        var ax = Axis(repeat.X, s.BackgroundPositionX.GetRepeated(index), area.X, area.Width, tw);
        var ay = Axis(repeat.Y, s.BackgroundPositionY.GetRepeated(index), area.Y, area.Height, th);

        var clipRect = clip.Rect;
        var visible = ctx.HasCull ? clipRect.Intersect(ctx.Cull) : clipRect;
        if (!(visible.Width > 0) || !(visible.Height > 0)) return;

        if (content?.Bitmap is { } bitmap && content.Vector is null)
        {
            PaintBitmapLayer(dc, s, bitmap, clip, visible, ax, ay, tw, th, scale);
            return;
        }
        if (content?.Vector is { } doc)
        {
            ax.Range(visible.Left, visible.Right, out long fx, out long lx);
            ay.Range(visible.Top, visible.Bottom, out long fy, out long ly);
            if (fx > lx || fy > ly) return;
            var list = ctx.Images!.GetSvgList(doc, tw, th);
            if (list.IsEmpty) return;
            dc.Save();
            if (clip.IsRect) dc.ClipRect(clipRect);
            else dc.ClipRoundRect(clip);
            int drawn = 0;
            for (long y = fy; y <= ly && drawn < MaxTilesPerLayer; y++)
            {
                float top = SnapPos(ay.Origin + y * ay.Step, scale);
                for (long x = fx; x <= lx && drawn < MaxTilesPerLayer; x++, drawn++)
                {
                    dc.Save();
                    dc.Translate(SnapPos(ax.Origin + x * ax.Step, scale), top);
                    dc.DrawDisplayList(list);
                    dc.Restore();
                }
            }
            dc.Restore();
            return;
        }
        PaintGradientLayer(dc, s, gradient!, clip, visible, ax, ay, scale);
    }

    /// <summary>
    /// 图像尺寸（CSS Backgrounds 3 §3.9）：<paramref name="nw"/> × <paramref name="nh"/> 为固有尺寸（渐变没有，传 0），
    /// 没有固有尺寸与宽高比的图像默认铺满定位区。<c>round</c> 再把尺寸调整为整数个图块恰好铺满定位区。
    /// </summary>
    internal static bool TileSize(CssBackgroundSize size, CssBackgroundRepeat repeat, Rect area, float nw, float nh, out float w, out float h)
    {
        float aw = Math.Max(0, area.Width), ah = Math.Max(0, area.Height);
        bool natural = nw > 0 && nh > 0;
        switch (size.Kind)
        {
            case CssBackgroundSizeKind.Cover:
            case CssBackgroundSizeKind.Contain:
                if (natural)
                {
                    float sx = aw / nw, sy = ah / nh;
                    float k = size.Kind == CssBackgroundSizeKind.Cover ? Math.Max(sx, sy) : Math.Min(sx, sy);
                    w = nw * k;
                    h = nh * k;
                }
                else
                {
                    w = aw;
                    h = ah;
                }
                break;
            default:
            {
                float? ew = size.WidthIsAuto ? null : Math.Max(0, size.Width.Resolve(aw));
                float? eh = size.HeightIsAuto ? null : Math.Max(0, size.Height.Resolve(ah));
                if (ew is { } fw && eh is { } fh) { w = fw; h = fh; }
                else if (ew is { } w1) { w = w1; h = natural ? w1 * nh / nw : ah; }
                else if (eh is { } h1) { h = h1; w = natural ? h1 * nw / nh : aw; }
                else if (natural) { w = nw; h = nh; }
                else { w = aw; h = ah; }
                break;
            }
        }
        bool roundX = repeat.X == CssBackgroundRepeatStyle.Round, roundY = repeat.Y == CssBackgroundRepeatStyle.Round;
        if (roundX || roundY)
        {
            float w0 = w, h0 = h;
            if (roundX && w > 0) w = aw / (float)Math.Max(1, Math.Round(aw / w, MidpointRounding.AwayFromZero));
            if (roundY && h > 0) h = ah / (float)Math.Max(1, Math.Round(ah / h, MidpointRounding.AwayFromZero));
            // 只有一个轴是 round、另一个轴的 background-size 是 auto 时，另一个轴按原宽高比随之缩放
            if (size.Kind == CssBackgroundSizeKind.Explicit && w0 > 0 && h0 > 0)
            {
                if (roundX && !roundY && size.HeightIsAuto) h = h0 * w / w0;
                else if (roundY && !roundX && size.WidthIsAuto) w = w0 * h / h0;
            }
        }
        return w > 0 && h > 0 && w < 1e7f && h < 1e7f;
    }

    /// <summary>一个轴的铺放：<c>background-position</c> 的百分比相对「定位区 − 图像尺寸」；<c>space</c> 放得下两块以上时忽略位置。</summary>
    static AxisTiling Axis(CssBackgroundRepeatStyle style, LengthPercentage position, float start, float length, float tile)
    {
        double offset = Finite(position.Resolve(length - tile));
        switch (style)
        {
            case CssBackgroundRepeatStyle.Repeat:
            case CssBackgroundRepeatStyle.Round:
                return new AxisTiling(start + offset, tile, tile, true);
            case CssBackgroundRepeatStyle.Space:
            {
                double count = Math.Floor(length / (double)tile + 1e-6);
                if (count >= 2)
                {
                    double gap = Math.Max(0, (length - count * tile) / (count - 1));
                    return new AxisTiling(start, tile + gap, tile, true);
                }
                return new AxisTiling(start + offset, tile, tile, false);
            }
            default:
                return new AxisTiling(start + offset, tile, tile, false);
        }
    }

    static double Finite(float v) => float.IsNaN(v) ? 0 : Math.Max(-1e7, Math.Min(1e7, v));

    /// <summary>对齐到设备像素（与替换内容的位图一致：四边各自就近取整）。</summary>
    static float SnapPos(double v, float scale)
    {
        if (!(scale > 0) || float.IsInfinity(scale)) return (float)v;
        return (float)(Math.Floor(v * scale + 0.5) / scale);
    }

    /// <summary>第 <paramref name="k"/> 个图块在一个轴上的对齐后区间；对齐后为空（不足半个设备像素）时取未对齐的值。</summary>
    static void TileSpan(in AxisTiling a, long k, float scale, out float lo, out float hi)
    {
        double start = a.Origin + k * a.Step;
        double end = a.Contiguous ? a.Origin + (k + 1) * a.Step : start + a.Size;
        lo = SnapPos(start, scale);
        hi = SnapPos(end, scale);
        if (!(hi > lo))
        {
            lo = (float)start;
            hi = (float)end;
        }
    }

    // ------------------------------------------------------------ 位图

    static void PaintBitmapLayer(DrawingContext dc, ComputedStyle s, Bitmap bitmap, in RoundRect clip, Rect visible,
        AxisTiling ax, AxisTiling ay, float tw, float th, float scale)
    {
        // 连续重复的小图块拼成 kx × ky 的拼贴位图（原始像素复制，不重采样）：块的网格锚定在图块网格上，与剔除范围无关，
        // 所以任何剔除下同一位置的块都相同；块内相邻图块之间按连续纹理采样，没有接缝
        int kx = MosaicFactor(ax, tw, scale, bitmap.Width), ky = MosaicFactor(ay, th, scale, bitmap.Height);
        while ((long)kx * bitmap.Width * ky * bitmap.Height > (long)MaxMosaicSide * MaxMosaicSide)
        {
            if (kx >= ky && kx > 1) kx = (kx + 1) / 2;
            else if (ky > 1) ky = (ky + 1) / 2;
            else break;
        }
        var source = kx > 1 || ky > 1 ? Mosaic(bitmap, kx, ky) : bitmap;
        ax = ax.Blocks(kx);
        ay = ay.Blocks(ky);
        ax.Range(visible.Left, visible.Right, out long fx, out long lx);
        ay.Range(visible.Top, visible.Bottom, out long fy, out long ly);
        if (fx > lx || fy > ly) return;
        var clipRect = clip.Rect;
        bool rounded = !clip.IsRect;
        if (rounded)
        {
            dc.Save();
            dc.ClipRoundRect(clip);
        }
        int drawn = 0;
        for (long y = fy; y <= ly && drawn < MaxTilesPerLayer; y++)
        {
            TileSpan(ay, y, scale, out float top, out float bottom);
            for (long x = fx; x <= lx && drawn < MaxTilesPerLayer; x++, drawn++)
            {
                TileSpan(ax, x, scale, out float left, out float right);
                var dst = Rect.FromLTRB(left, top, right, bottom);
                // 只画落在绘制区内的部分（源矩形随之裁小）：矩形绘制区不需要裁剪命令
                if (!ObjectFitting.Crop(dst, clipRect, source.Width, source.Height, out var src, out var vis)) continue;
                ImagePainter.DrawBitmap(dc, source, src, vis, s.ImageRendering);
            }
        }
        if (rounded) dc.Restore();
    }

    /// <summary>一个轴上拼贴的图块数：只对连续重复、且图块小于 <see cref="MinBlockDevicePixels"/> 个设备像素的轴拼贴。</summary>
    static int MosaicFactor(in AxisTiling a, float tile, float scale, int pixels)
    {
        if (!a.Contiguous || pixels <= 0) return 1;
        float device = tile * Math.Max(scale, 1e-3f);
        if (!(device > 0) || device >= MinBlockDevicePixels) return 1;
        int k = (int)Math.Ceiling(MinBlockDevicePixels / device);
        return Math.Max(1, Math.Min(k, MaxMosaicSide / pixels));
    }

    sealed class MosaicCache
    {
        public long Version = -1;
        public int Kx, Ky;
        public Bitmap? Bitmap;
    }

    static readonly ConditionalWeakTable<Bitmap, MosaicCache> s_mosaics = new();

    /// <summary>
    /// 位图的 kx × ky 拼贴（按源位图与其内容版本缓存，动画换帧后重建）。旧的拼贴不显式释放：已录制的帧可能仍引用它，
    /// 不再被引用后由位图的终结器释放像素。
    /// </summary>
    static Bitmap Mosaic(Bitmap bitmap, int kx, int ky)
    {
        var cache = s_mosaics.GetOrCreateValue(bitmap);
        lock (cache)
        {
            long version = bitmap.Version;
            if (cache.Bitmap is { } m && cache.Version == version && cache.Kx == kx && cache.Ky == ky) return m;
            int w = bitmap.Width, h = bitmap.Height;
            var mosaic = new Bitmap(new PixelSize(w * kx, h * ky), bitmap.Format);
            for (int y = 0; y < h; y++)
            {
                var row = bitmap.GetRow(y);
                for (int j = 0; j < ky; j++)
                {
                    var dst = mosaic.GetRow(j * h + y);
                    for (int i = 0; i < kx; i++) row.CopyTo(dst.Slice(i * row.Length));
                }
            }
            mosaic.Invalidate();
            GC.KeepAlive(bitmap);
            cache.Bitmap = mosaic;
            cache.Version = version;
            cache.Kx = kx;
            cache.Ky = ky;
            return mosaic;
        }
    }

    // ------------------------------------------------------------ 渐变

    static void PaintGradientLayer(DrawingContext dc, ComputedStyle s, Gradient g, in RoundRect clip, Rect visible,
        AxisTiling ax, AxisTiling ay, float scale, bool luminanceMask = false)
    {
        ax.Range(visible.Left, visible.Right, out long fx, out long lx);
        ay.Range(visible.Top, visible.Bottom, out long fy, out long ly);
        if (fx > lx || fy > ly) return;
        var clipRect = clip.Rect;
        if (fx == lx && fy == ly)
        {
            // 单个图块（最常见：渐变铺满定位区）：画刷按图块的绝对位置建立
            TileSpan(ax, fx, scale, out float l, out float r);
            TileSpan(ay, fy, scale, out float t, out float b);
            var tile = Rect.FromLTRB(l, t, r, b);
            var brush = CreateGradientBrush(s, g, tile);
            if (luminanceMask) brush = LuminanceBrush(brush);
            if (brush is null) return;
            var paint = new Paint(brush);
            if (tile.Left <= clipRect.Left && tile.Top <= clipRect.Top && tile.Right >= clipRect.Right && tile.Bottom >= clipRect.Bottom)
            {
                dc.FillRoundRect(clip, paint);
                return;
            }
            var part = tile.Intersect(clipRect);
            if (!(part.Width > 0) || !(part.Height > 0)) return;
            if (clip.IsRect)
            {
                dc.FillRect(part, paint);
                return;
            }
            dc.Save();
            dc.ClipRoundRect(clip);
            dc.FillRect(part, paint);
            dc.Restore();
            return;
        }
        // 多个图块：每种（对齐后的）图块尺寸只建一个以原点为基准的画刷，各图块平移后共用（DisplayList 按引用共享资源）
        bool rounded = !clip.IsRect;
        if (rounded)
        {
            dc.Save();
            dc.ClipRoundRect(clip);
        }
        var sizes = new (float W, float H)[4];
        var brushes = new Brush?[4];
        var made = new bool[4];
        int count = 0, drawn = 0;
        for (long y = fy; y <= ly && drawn < MaxTilesPerLayer; y++)
        {
            TileSpan(ay, y, scale, out float top, out float bottom);
            for (long x = fx; x <= lx && drawn < MaxTilesPerLayer; x++, drawn++)
            {
                TileSpan(ax, x, scale, out float left, out float right);
                var tile = Rect.FromLTRB(left, top, right, bottom);
                var part = tile.Intersect(clipRect);
                if (!(part.Width > 0) || !(part.Height > 0)) continue;
                Brush? brush = null;
                int slot = -1;
                for (int i = 0; i < count; i++)
                    if (sizes[i].W == tile.Width && sizes[i].H == tile.Height) { slot = i; break; }
                if (slot < 0)
                {
                    slot = count < 4 ? count++ : 3;
                    sizes[slot] = (tile.Width, tile.Height);
                    made[slot] = false;
                }
                if (!made[slot])
                {
                    brushes[slot] = CreateGradientBrush(s, g, new Rect(0, 0, tile.Width, tile.Height));
                    if (luminanceMask) brushes[slot] = LuminanceBrush(brushes[slot]);
                    made[slot] = true;
                }
                brush = brushes[slot];
                if (brush is null) continue;
                dc.Save();
                dc.Translate(tile.X, tile.Y);
                dc.FillRect(part.Offset(-tile.X, -tile.Y), new Paint(brush));
                dc.Restore();
            }
        }
        if (rounded) dc.Restore();
    }
}
