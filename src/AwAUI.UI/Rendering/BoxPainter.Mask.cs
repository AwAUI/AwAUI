using System;
using System.Runtime.CompilerServices;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;

namespace AwAUI.UI;

internal static partial class BoxPainter
{
    static readonly ConditionalWeakTable<ComputedStyle, MaskGeometry> s_maskGeometry = new();

    /// <summary>元素是否有需要绘制的 CSS mask 层。</summary>
    public static bool HasCssMask(ComputedStyle s) => !s.MaskImage.IsNone;

    static MaskGeometry GeometryFor(ComputedStyle s) => s_maskGeometry.GetValue(s, static st => MaskGeometry.Parse(st));

    /// <summary>
    /// 在当前效果组内容的末尾写入 mask 合成命令（css-masking-1 §7）：
    /// 先在一个以 DstIn 合成的隔离组内生成组合遮罩；弹出该组时，组外已绘制的元素内容按遮罩 alpha 相乘。
    /// 遮罩层按 CSS 顺序（第一层在最上）从底向上合成；组合运算本身的中间结果与元素内容隔离。
    /// </summary>
    public static void PaintCssMask(DrawingContext dc, ComputedStyle s, in RoundRect outer, in BorderWidths widths,
        float scale, in BackgroundContext ctx, Rect effectBounds, in LengthContext lengthContext)
    {
        var layers = s.MaskImage.Layers;
        if (layers.Count == 0) return;
        var geometry = GeometryFor(s);
        dc.PushLayer(new LayerOptions(1f, BlendMode.DstIn, effectBounds));
        PaintCombinedMask(dc, s, geometry, layers, 0, outer, widths, scale, ctx, effectBounds, lengthContext);
        dc.PopLayer();
    }

    static void PaintCombinedMask(DrawingContext dc, ComputedStyle s, MaskGeometry geometry, System.Collections.Generic.IReadOnlyList<CssImage?> layers,
        int index, in RoundRect outer, in BorderWidths widths, float scale, in BackgroundContext ctx, Rect effectBounds, in LengthContext lengthContext)
    {
        int last = layers.Count - 1;
        if (index == last)
        {
            PaintMaskLayer(dc, s, geometry, layers[index], index, outer, widths, scale, ctx, effectBounds, lengthContext);
            return;
        }

        var composite = s.MaskComposite.GetRepeated(index);
        if (composite == CssMaskComposite.Subtract)
        {
            // subtract: 当前层 source-out 下面的组合。DstOut 的方向相反，所以先画当前层，
            // 再在隔离组中生成下面的组合、以 DstOut 弹回：result = current × (1 - below)。
            PaintMaskLayer(dc, s, geometry, layers[index], index, outer, widths, scale, ctx, effectBounds, lengthContext);
            dc.PushLayer(new LayerOptions(1f, BlendMode.DstOut, effectBounds));
            PaintCombinedMask(dc, s, geometry, layers, index + 1, outer, widths, scale, ctx, effectBounds, lengthContext);
            dc.PopLayer();
            return;
        }

        if (composite == CssMaskComposite.Exclude)
        {
            // exclude（xor）= (source-out destination) ∪ (destination-out source)。两个部分互不重叠，
            // 第二个部分在隔离组中生成后以 SrcOver 并入。遮罩生成是纯录制，下面的组合可以按命令再发射一次。
            PaintMaskLayer(dc, s, geometry, layers[index], index, outer, widths, scale, ctx, effectBounds, lengthContext);
            dc.PushLayer(new LayerOptions(1f, BlendMode.DstOut, effectBounds));
            PaintCombinedMask(dc, s, geometry, layers, index + 1, outer, widths, scale, ctx, effectBounds, lengthContext);
            dc.PopLayer();

            dc.PushLayer(new LayerOptions(1f, BlendMode.SrcOver, effectBounds));
            PaintCombinedMask(dc, s, geometry, layers, index + 1, outer, widths, scale, ctx, effectBounds, lengthContext);
            dc.PushLayer(new LayerOptions(1f, BlendMode.DstOut, effectBounds));
            PaintMaskLayer(dc, s, geometry, layers[index], index, outer, widths, scale, ctx, effectBounds, lengthContext);
            dc.PopLayer();
            dc.PopLayer();
            return;
        }

        // add 是 source-over 的 alpha 并集；intersect 的 alpha 乘积可交换（遮罩的颜色不影响结果）。
        PaintCombinedMask(dc, s, geometry, layers, index + 1, outer, widths, scale, ctx, effectBounds, lengthContext);
        var mode = composite == CssMaskComposite.Intersect ? BlendMode.DstIn : BlendMode.SrcOver;
        dc.PushLayer(new LayerOptions(1f, mode, effectBounds));
        PaintMaskLayer(dc, s, geometry, layers[index], index, outer, widths, scale, ctx, effectBounds, lengthContext);
        dc.PopLayer();
    }

    // ------------------------------------------------------------ 单个遮罩层

    static void PaintMaskLayer(DrawingContext dc, ComputedStyle s, MaskGeometry geometry, CssImage? image, int index,
        in RoundRect outer, in BorderWidths widths, float scale, in BackgroundContext ctx, Rect effectBounds, in LengthContext lengthContext)
    {
        if (image is null) return;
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
            if (content is null || content.Vector is null && content.Bitmap is not { IsDisposed: false }) return;
            var natural = content.NaturalSize;
            nw = (float)(natural.Width / resolution);
            nh = (float)(natural.Height / resolution);
            if (!(nw > 0) || !(nh > 0) || float.IsInfinity(nw) || float.IsInfinity(nh)) return;
        }
        else if (gradient is null) return;

        var border = outer.Rect;
        var originBox = MaskOriginBox(s.MaskOrigin.GetRepeated(index), outer, widths, ctx);
        var clipShape = MaskClipBox(s.MaskClip.GetRepeated(index), outer, widths, ctx, effectBounds);
        var area = originBox.Rect;
        var repeat = geometry.Repeat(index);
        if (!MaskTileSize(geometry.Size(index), repeat, area, nw, nh, lengthContext, out float tw, out float th)) return;
        var position = geometry.Position(index);
        var ax = MaskAxis(repeat.X, position.X, area.X, area.Width, tw, lengthContext);
        var ay = MaskAxis(repeat.Y, position.Y, area.Y, area.Height, th, lengthContext);

        var clipRect = clipShape.Rect;
        var visible = ctx.HasCull ? clipRect.Intersect(ctx.Cull) : clipRect;
        if (!(visible.Width > 0) || !(visible.Height > 0)) return;
        bool luminance = s.MaskMode.GetRepeated(index) == CssMaskMode.Luminance;

        if (content?.Bitmap is { } bitmap && content.Vector is null)
        {
            if (luminance) bitmap = LuminanceMask(bitmap);
            PaintBitmapLayer(dc, s, bitmap, clipShape, visible, ax, ay, tw, th, scale);
            return;
        }
        if (content?.Vector is { } doc)
        {
            // SVG 的 luminance 遮罩需要对矢量绘制结果做逐像素亮度转换；DisplayList 录制阶段没有光栅读回机制。
            // 这里先按 alpha 绘制（match-source 对普通图像也是 alpha），位图 luminance 走上面的精确路径。
            ax.Range(visible.Left, visible.Right, out long fx, out long lx);
            ay.Range(visible.Top, visible.Bottom, out long fy, out long ly);
            if (fx > lx || fy > ly) return;
            var list = ctx.Images!.GetSvgList(doc, tw, th);
            if (list.IsEmpty) return;
            dc.Save();
            if (clipShape.IsRect) dc.ClipRect(clipRect);
            else dc.ClipRoundRect(clipShape);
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
        PaintGradientLayer(dc, s, gradient!, clipShape, visible, ax, ay, scale, luminance);
    }

    /// <summary>mask-origin 的参考盒。HTML 盒没有 fill/stroke/view-box 的对象盒概念，按规范分别退化为 content/border。</summary>
    static RoundRect MaskOriginBox(CssMaskOrigin box, in RoundRect outer, in BorderWidths widths, in BackgroundContext ctx)
    {
        switch (box)
        {
            case CssMaskOrigin.ContentBox:
            case CssMaskOrigin.FillBox:
                return ContentBox(outer, ctx);
            case CssMaskOrigin.PaddingBox:
                return InnerShape(outer, widths);
            default:
                // border-box 与 HTML 上的 margin-box / stroke-box / view-box（这里没有外边距或 SVG 对象盒）按边框盒处理。
                return outer;
        }
    }

    /// <summary>mask-clip 的裁剪区域；no-clip 用内容墨迹作为有限绘制范围（之外的遮罩不影响任何内容）。</summary>
    static RoundRect MaskClipBox(CssMaskClip box, in RoundRect outer, in BorderWidths widths, in BackgroundContext ctx, Rect noClipBounds)
    {
        switch (box)
        {
            case CssMaskClip.ContentBox:
            case CssMaskClip.FillBox:
                return ContentBox(outer, ctx);
            case CssMaskClip.PaddingBox:
                return InnerShape(outer, widths);
            case CssMaskClip.NoClip:
                return new RoundRect(noClipBounds.Width <= 0 && noClipBounds.Height <= 0 ? outer.Rect : noClipBounds, 0);
            default:
                return outer;
        }
    }

    static RoundRect ContentBox(in RoundRect outer, in BackgroundContext ctx)
    {
        var border = outer.Rect;
        return new RoundRect(Rect.FromLTRB(
            border.X + ctx.Content.Left, border.Y + ctx.Content.Top,
            border.X + ctx.Content.Right, border.Y + ctx.Content.Bottom), 0);
    }

    // ------------------------------------------------------------ 几何（与 background 的 §3.9/§3.10 相同）

    static bool MaskTileSize(MaskSize size, CssBackgroundRepeat repeat, Rect area, float nw, float nh,
        in LengthContext context, out float w, out float h)
    {
        float aw = Math.Max(0, area.Width), ah = Math.Max(0, area.Height);
        bool natural = nw > 0 && nh > 0;
        switch (size.Kind)
        {
            case MaskSizeKind.Cover:
            case MaskSizeKind.Contain:
                if (natural)
                {
                    float sx = aw / nw, sy = ah / nh;
                    float k = size.Kind == MaskSizeKind.Cover ? Math.Max(sx, sy) : Math.Min(sx, sy);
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
                float? ew = size.Width is null ? null : Math.Max(0, size.Width.Resolve(aw, context));
                float? eh = size.Height is null ? null : Math.Max(0, size.Height.Resolve(ah, context));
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
            if (size.Kind == MaskSizeKind.Explicit && w0 > 0 && h0 > 0)
            {
                if (roundX && !roundY && size.Height is null) h = h0 * w / w0;
                else if (roundY && !roundX && size.Width is null) w = w0 * h / h0;
            }
        }
        return w > 0 && h > 0 && w < 1e7f && h < 1e7f;
    }

    static AxisTiling MaskAxis(CssBackgroundRepeatStyle style, LengthExpression position, float start, float length, float tile, in LengthContext context)
    {
        double offset = Finite(position.Resolve(length - tile, context));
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

    // ------------------------------------------------------------ luminance

    sealed class LuminanceMaskCache
    {
        public long Version = -1;
        public Bitmap? Bitmap;
    }

    static readonly ConditionalWeakTable<Bitmap, LuminanceMaskCache> s_luminanceMasks = new();

    /// <summary>位图的 luminance 遮罩：白色、alpha = 非预乘颜色亮度 × 原 alpha。按源位图版本缓存。</summary>
    static Bitmap LuminanceMask(Bitmap source)
    {
        var cache = s_luminanceMasks.GetOrCreateValue(source);
        lock (cache)
        {
            if (cache.Bitmap is { IsDisposed: false } cached && cache.Version == source.Version) return cached;
            var result = new Bitmap(source.Size, source.Format);
            for (int y = 0; y < source.Height; y++)
            {
                var src = source.GetRow(y);
                var dst = result.GetRow(y);
                for (int x = 0; x < src.Length; x += 4)
                {
                    int r = src[x], g = src[x + 1], b = src[x + 2], a = src[x + 3];
                    if (source.Format == PixelFormat.Bgra8888) (r, b) = (b, r);
                    byte v = 0;
                    if (a != 0)
                    {
                        // 源位图是预乘 alpha；先还原非预乘通道，再乘回 alpha。
                        double ur = Math.Min(255, r * 255.0 / a);
                        double ug = Math.Min(255, g * 255.0 / a);
                        double ub = Math.Min(255, b * 255.0 / a);
                        double lum = (0.2126 * Linear(ur / 255.0) + 0.7152 * Linear(ug / 255.0) + 0.0722 * Linear(ub / 255.0));
                        v = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(lum * a)));
                    }
                    dst[x] = v;
                    dst[x + 1] = v;
                    dst[x + 2] = v;
                    dst[x + 3] = v;
                }
            }
            result.Invalidate();
            GC.KeepAlive(source);
            cache.Bitmap = result;
            cache.Version = source.Version;
            return result;
        }
    }

    /// <summary>sRGB 通道到线性光（css-masking-1 的 luminance 是 linear-light luminance）。</summary>
    static float Linear(float c)
    {
        c = Math.Max(0, Math.Min(1, c));
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    static double Linear(double c)
    {
        c = Math.Max(0, Math.Min(1, c));
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    /// <summary>渐变遮罩的 luminance 形式：把每个色标替换为白色、alpha 取原颜色亮度 × alpha。</summary>
    internal static Brush? LuminanceBrush(Brush? brush)
    {
        if (brush is not GradientBrush g) return brush;
        var stops = new GradientStop[g.Stops.Count];
        for (int i = 0; i < stops.Length; i++)
        {
            var c = g.Stops[i].Color;
            float a = Math.Max(0, Math.Min(1, (0.2126f * Linear(c.R) + 0.7152f * Linear(c.G) + 0.0722f * Linear(c.B)) * c.A));
            stops[i] = new GradientStop(g.Stops[i].Offset, new Color(1, 1, 1, a));
        }
        switch (g)
        {
            case LinearGradientBrush l:
                return new LinearGradientBrush(l.Start, l.End, stops, l.Spread, l.Transform);
            case RadialGradientBrush r:
                return new RadialGradientBrush(r.Center, r.Radius, r.FocalPoint, r.FocalRadius, stops, r.Spread, r.Transform);
            case ConicGradientBrush c:
                return new ConicGradientBrush(c.Center, c.StartAngle, stops, c.Spread, c.SweepStart, c.SweepEnd, c.Transform);
            default:
                return brush;
        }
    }
}
